using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Launcher;

internal enum LogKind
{
    Output,
    Warning,
    Error,
    Launcher,
}

/// <summary>跑编译命令、起停宿主进程。输出逐行交给 <c>log</c>（可能在后台线程）。</summary>
internal sealed partial class HostRunner(Action<string, LogKind> log) : IDisposable
{
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private Process? host;
    private bool stopping;

    /// <summary>宿主自己退出（不是被停止）时触发，参数是退出码。</summary>
    public event Action<int>? HostExited;

    public bool IsRunning => host is { HasExited: false };

    public int? HostPid => IsRunning ? host!.Id : null;

    /// <summary>跑一个命令直到结束，返回退出码。取消时连同子进程一起结束。</summary>
    public async Task<int> RunAsync(string fileName, string arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        log($"> {fileName} {arguments}", LogKind.Launcher);
        using var process = new Process { StartInfo = CreateStartInfo(fileName, arguments, workingDirectory) };
        AttachOutput(process);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            throw;
        }

        return process.ExitCode;
    }

    /// <summary>用 <c>dotnet run --no-build</c> 起宿主（编译由调用方先做）。</summary>
    public void StartHost(string repoRoot, int port)
    {
        var arguments = $"run --project src/NetPress.Host --no-build --urls http://localhost:{port}";
        log($"> dotnet {arguments}", LogKind.Launcher);
        var process = new Process
        {
            StartInfo = CreateStartInfo("dotnet", arguments, repoRoot),
            EnableRaisingEvents = true,
        };
        AttachOutput(process);
        process.Exited += (_, _) =>
        {
            int code;
            try
            {
                code = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                code = -1;
            }

            if (!stopping && ReferenceEquals(process, host))
            {
                HostExited?.Invoke(code);
            }
        };
        stopping = false;
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        host = process;
    }

    /// <summary>等宿主能应答 HTTP（任何状态码都算）。宿主中途退出或超时返回 false。</summary>
    public async Task<bool> WaitUntilReadyAsync(int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var url = new Uri($"http://localhost:{port}/_np/hello");
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsRunning)
            {
                return false;
            }

            try
            {
                using var response = await http.GetAsync(url, cancellationToken);
                return true;
            }
            catch (HttpRequestException)
            {
                // 还没起来
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 单次请求超时
            }

            await Task.Delay(500, cancellationToken);
        }

        return false;
    }

    /// <summary>停掉自己起的宿主，以及这个仓库里别处（比如终端里）起的 NetPress.Host。</summary>
    public async Task StopAsync(string? repoRoot, int port)
    {
        stopping = true;
        if (host is not null)
        {
            if (!host.HasExited)
            {
                log("正在停止 NetPress…", LogKind.Launcher);
                KillTree(host);
                await WaitForExitAsync(host);
            }

            host.Dispose();
            host = null;
        }

        foreach (var stray in Process.GetProcessesByName("NetPress.Host"))
        {
            using (stray)
            {
                if (repoRoot is not null && !BelongsTo(stray, repoRoot))
                {
                    continue;
                }

                log($"结束已在运行的 NetPress.Host（PID {stray.Id}）", LogKind.Launcher);
                KillTree(stray);
                await WaitForExitAsync(stray);
            }
        }

        // 端口要等系统放掉
        for (var i = 0; i < 20 && IsPortInUse(port); i++)
        {
            await Task.Delay(250);
        }

        if (IsPortInUse(port))
        {
            log($"端口 {port} 仍被其他程序占用，宿主可能起不来", LogKind.Warning);
        }
    }

    public void Dispose()
    {
        http.Dispose();
        host?.Dispose();
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, string arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["DOTNET_CLI_FORCE_UTF8_ENCODING"] = "1";
        info.Environment["NO_COLOR"] = "1";
        return info;
    }

    private void AttachOutput(Process process)
    {
        process.OutputDataReceived += (_, e) => Emit(e.Data);
        process.ErrorDataReceived += (_, e) => Emit(e.Data);
    }

    private void Emit(string? line)
    {
        if (line is null)
        {
            return;
        }

        line = AnsiEscape().Replace(line, string.Empty);
        log(line, Classify(line));
    }

    private static LogKind Classify(string line)
    {
        if (line.Contains(": error ", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("fail:", StringComparison.Ordinal)
            || line.StartsWith("crit:", StringComparison.Ordinal)
            || line.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase))
        {
            return LogKind.Error;
        }

        if (line.Contains(": warning ", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("warn:", StringComparison.Ordinal))
        {
            return LogKind.Warning;
        }

        return LogKind.Output;
    }

    private static bool BelongsTo(Process process, string repoRoot)
    {
        try
        {
            var path = process.MainModule?.FileName;
            return path is null || path.StartsWith(repoRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // 读不到路径（权限不够或已退出）就当作是
            return true;
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 已经退出
        }
    }

    private static async Task WaitForExitAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            // 超时或进程已不在
        }
    }

    private static bool IsPortInUse(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiEscape();
}
