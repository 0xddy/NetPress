using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 集合级夹具：一套临时站点加一个真宿主进程，整个集合共用。
/// 顺序是——临时数据目录 → 用命令行产物 <c>install</c>（站点「E2E」、随机空闲端口、管理员 <c>e2e</c>）→
/// 起宿主进程（<c>dotnet NetPress.Host.dll --contentRoot src/NetPress.Host --urls http://127.0.0.1:{端口}</c>，
/// 数据目录与日志级别走环境变量）→ 轮询 <c>/_np/hello</c> 到 200 → 起 Chromium（无头）。
/// 收尾杀进程（连子进程）、关浏览器、删临时目录。
/// 没设 <c>NETPRESS_E2E=1</c> 时什么都不做：用例自己 <see cref="Xunit.Assert.SkipUnless"/> 跳过。
/// </summary>
public sealed class HostFixture : IAsyncLifetime
{
    /// <summary>门控消息：所有 E2E 用例跳过时显示这一句。</summary>
    public const string GateMessage = "设 NETPRESS_E2E=1 才跑：需要 Chromium 与宿主进程";

    /// <summary>管理员登录名。</summary>
    public const string AdminUser = "e2e";

    /// <summary>管理员邮箱。</summary>
    public const string AdminEmail = "e2e@example.com";

    /// <summary>管理员密码（够强，过 Identity 的默认策略）。</summary>
    public const string AdminPassword = "E2e-Str0ng-Pass!2026";

    private readonly StringBuilder _log = new();

    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private Process? _host;
    private string? _dataDirectory;
    private string? _failure;

    /// <summary>设了 <c>NETPRESS_E2E=1</c> 才跑。</summary>
    public static bool Enabled => Environment.GetEnvironmentVariable("NETPRESS_E2E") == "1";

    /// <summary>站点基址，如 <c>http://127.0.0.1:51234</c>（末尾没有斜杠）。</summary>
    public string BaseUrl { get; private set; } = "";

    /// <summary>临时数据目录（SQLite 库、上传、密钥，以及开发环境下的邮件投递目录 <c>mail/</c>）。</summary>
    public string DataDirectory => _dataDirectory ?? throw new InvalidOperationException("站点还没起。");

    /// <summary>邮件投递目录：宿主在 Development 下没配 SMTP 时每封邮件写成这里的一个 .eml。</summary>
    public string MailDirectory => Path.Combine(DataDirectory, "mail");

    /// <summary>宿主进程写出来的日志（排查用）。</summary>
    public string HostLog
    {
        get
        {
            lock (_log)
            {
                return _log.ToString();
            }
        }
    }

    /// <summary>拼一个站内地址。</summary>
    /// <param name="path">以斜杠开头的路径。</param>
    /// <returns>绝对地址。</returns>
    public string Url(string path) => BaseUrl + path;

    /// <summary>夹具起好了没有；没起好就抛出带办法的错误。</summary>
    public void EnsureReady()
    {
        if (_failure is not null)
        {
            throw new InvalidOperationException(_failure);
        }
    }

    /// <summary>浏览器。</summary>
    public IBrowser Browser
    {
        get
        {
            EnsureReady();
            return _browser ?? throw new InvalidOperationException("浏览器还没起。");
        }
    }

    /// <summary>新开一个干净的浏览器上下文（独立 cookie；前台访客用它）。</summary>
    /// <param name="options">可选设备配置；未指定的站点地址、视口与语言沿用默认值。</param>
    /// <returns>上下文。</returns>
    public Task<IBrowserContext> NewContextAsync(BrowserNewContextOptions? options = null)
    {
        options ??= new BrowserNewContextOptions();
        options.BaseURL ??= BaseUrl;
        options.ViewportSize ??= new ViewportSize { Width = 1440, Height = 900 };
        options.Locale ??= "zh-CN";
        return Browser.NewContextAsync(options);
    }

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            await StartSiteAsync();
            await StartBrowserAsync();
        }
        catch (Exception exception)
        {
            _failure = exception.Message;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.CloseAsync();
        }

        _playwright?.Dispose();
        await StopHostAsync();
        await DeleteDataDirectoryAsync();
    }

    private async Task StartSiteAsync()
    {
        if (!File.Exists(RepoPaths.CliDll) || !File.Exists(RepoPaths.HostDll))
        {
            throw new InvalidOperationException($"缺少宿主或命令行的产物（{RepoPaths.HostDll}、{RepoPaths.CliDll}）。先跑 dotnet build src/NetPress.Host 与 dotnet build src/NetPress.Cli。");
        }

        _dataDirectory = Path.Combine(Path.GetTempPath(), "netpress-e2e", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDirectory);
        var port = FreePort();
        BaseUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);

        await InstallAsync();
        StartHost();
        await WaitForHostAsync();
    }

    /// <summary>命令行装站：建库、写站点设置与描述、建核心角色与管理员。</summary>
    private async Task InstallAsync()
    {
        var start = Prepare(RepoPaths.CliDll);
        start.ArgumentList.Add("--data-directory");
        start.ArgumentList.Add(_dataDirectory!);
        start.ArgumentList.Add("install");
        start.ArgumentList.Add("--name");
        start.ArgumentList.Add("E2E");
        start.ArgumentList.Add("--url");
        start.ArgumentList.Add(BaseUrl);
        start.ArgumentList.Add("--locale");
        start.ArgumentList.Add("zh-CN");
        start.ArgumentList.Add("--time-zone");
        start.ArgumentList.Add("Asia/Shanghai");
        start.ArgumentList.Add("--admin-user");
        start.ArgumentList.Add(AdminUser);
        start.ArgumentList.Add("--admin-email");
        start.ArgumentList.Add(AdminEmail);
        start.ArgumentList.Add("--admin-password");
        start.ArgumentList.Add(AdminPassword);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("起不来命令行进程。");
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Append("[install] " + output + error);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"netpress install 退出码 {process.ExitCode}：{output}{error}");
        }
    }

    private void StartHost()
    {
        var start = Prepare(RepoPaths.HostDll);
        start.ArgumentList.Add("--contentRoot");
        start.ArgumentList.Add(RepoPaths.HostContentRoot);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add(BaseUrl);
        // 数据目录（SQLite 库、上传、插件包、密钥）：配置键 DataDirectory 认环境变量
        start.Environment["DataDirectory"] = _dataDirectory!;
        // 静态资源（NP/UI 的 npui.css / npui.js）走静态 Web 资源清单，只在开发环境装上
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        // 临时 E2E 宿主使用回环 HTTP，显式允许 OAuth 的测试传输。
        start.Environment["Identity__AllowInsecureOAuth"] = "true";
        // WXR 导入下载附件缺省拒绝本机地址（防 SSRF）；E2E 里附件就在这个宿主上
        start.Environment["Transfer__AllowPrivateAddresses"] = "true";
        // 仅隔离测试站开启 SVG，覆盖真实上传后的清洗；默认拒绝由内容测试的默认站点验证。
        start.Environment["Media__AllowSvg"] = "true";
        // E2E 宿主默认完全离线，避免在浏览器测试中依赖外网应用市场索引。
        start.Environment["Plugins__EnableOfficialMarketplace"] = "false";
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        start.Environment["Logging__LogLevel__Microsoft.AspNetCore"] = "Warning";
        start.Environment["Logging__LogLevel__Microsoft.EntityFrameworkCore"] = "Warning";

        _host = Process.Start(start) ?? throw new InvalidOperationException("起不来宿主进程。");
        _host.OutputDataReceived += OnHostOutput;
        _host.ErrorDataReceived += OnHostOutput;
        _host.BeginOutputReadLine();
        _host.BeginErrorReadLine();
    }

    private async Task WaitForHostAsync()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(120))
        {
            if (_host!.HasExited)
            {
                throw new InvalidOperationException($"宿主进程退出了（码 {_host.ExitCode}）：{HostLog}");
            }

            try
            {
                using var response = await client.GetAsync(new Uri(Url("/_np/hello")), TestContext.Current.CancellationToken);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // 还没监听
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
        }

        throw new InvalidOperationException($"宿主 120 秒内没起起来（{Url("/_np/hello")}）：{HostLog}");
    }

    private async Task StartBrowserAsync()
    {
        _playwright = await Playwright.CreateAsync();
        try
        {
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException exception)
        {
            throw new InvalidOperationException(
                $"起不来 Chromium。先装浏览器：pwsh {RepoPaths.PlaywrightScript} install chromium"
                + $"（没有 PowerShell 7 时用包里自带的 node 驱动：{RepoPaths.PlaywrightNodeCommand}）。原始错误：{exception.Message}",
                exception);
        }
    }

    private async Task StopHostAsync()
    {
        if (_host is null)
        {
            return;
        }

        _host.OutputDataReceived -= OnHostOutput;
        _host.ErrorDataReceived -= OnHostOutput;
        try
        {
            if (!_host.HasExited)
            {
                // Windows 上 dotnet 可能再派子进程：整树杀
                _host.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await _host.WaitForExitAsync(timeout.Token);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            // 已经退出，或者已经没有权限收尸
        }
        finally
        {
            _host.Dispose();
            _host = null;
        }
    }

    private async Task DeleteDataDirectoryAsync()
    {
        if (_dataDirectory is null || !Directory.Exists(_dataDirectory))
        {
            return;
        }

        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Delete(_dataDirectory, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 宿主刚退出，SQLite 库或插件程序集可能还被锁着
                await Task.Delay(TimeSpan.FromMilliseconds(300));
            }
        }
    }

    private void OnHostOutput(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is { Length: > 0 } line)
        {
            Append(line);
        }
    }

    private void Append(string line)
    {
        lock (_log)
        {
            if (_log.Length < 64 * 1024)
            {
                _log.AppendLine(line);
            }
        }
    }

    private static ProcessStartInfo Prepare(string assembly)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoPaths.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        start.ArgumentList.Add(assembly);
        start.Environment["DOTNET_NOLOGO"] = "1";
        return start;
    }

    /// <summary>一个空闲的回环端口（绑 0 让系统挑，立刻放掉）。</summary>
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>E2E 用例共用一个站点与一个浏览器，所以全在一个集合里（集合内串行，用例之间不会互相撞）。</summary>
[CollectionDefinition(Name)]
public sealed class E2ESuite : ICollectionFixture<HostFixture>
{
    /// <summary>集合名。</summary>
    public const string Name = "NetPress E2E";
}
