using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;

namespace NetPress.Launcher;

internal sealed class LauncherForm : Form
{
    private enum HostState
    {
        Stopped,
        Busy,
        Running,
        Failed,
    }

    private static readonly Color Ink = Color.FromArgb(0x1F, 0x1F, 0x1F);
    private static readonly Color Muted = Color.FromArgb(0x6B, 0x6B, 0x6B);
    private static readonly Color Line = Color.FromArgb(0xE3, 0xE3, 0xE3);
    private static readonly Color Ok = Color.FromArgb(0x1E, 0x8E, 0x3E);
    private static readonly Color Pending = Color.FromArgb(0xB2, 0x6B, 0x00);
    private static readonly Color Bad = Color.FromArgb(0xC0, 0x29, 0x29);

    private readonly LauncherSettings settings = LauncherSettings.Load();
    private readonly HostRunner runner;
    private readonly ConcurrentQueue<(string Text, LogKind Kind)> pending = new();
    private readonly System.Windows.Forms.Timer flushTimer = new() { Interval = 100 };

    private readonly Label statusDot = new() { AutoSize = true, Text = "●", ForeColor = Muted, Font = new Font("Segoe UI", 14F), Margin = new Padding(0, 0, 4, 0) };
    private readonly Label statusText = new() { AutoSize = true, Text = "已停止", ForeColor = Ink, Margin = new Padding(0, 6, 12, 0) };
    private readonly LinkLabel urlLink = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0), LinkColor = Ink, ActiveLinkColor = Ink, VisitedLinkColor = Ink };

    private readonly TextBox repoBox = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 6, 2) };
    private readonly Button browseButton = new() { Text = "浏览…", AutoSize = true, FlatStyle = FlatStyle.System };
    private readonly NumericUpDown portBox = new() { Minimum = 1, Maximum = 65535, Width = 80, Margin = new Padding(0, 2, 16, 2) };
    private readonly CheckBox buildBackend = new() { Text = "启动前编译", AutoSize = true, Margin = new Padding(0, 4, 16, 0) };
    private readonly CheckBox buildFrontend = new() { Text = "先构建前端（pnpm build）", AutoSize = true, Margin = new Padding(0, 4, 16, 0) };
    private readonly CheckBox openAdmin = new() { Text = "就绪后打开后台", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };

    private readonly Button startButton = new() { Text = "启动", Width = 110, Height = 34, FlatStyle = FlatStyle.System };
    private readonly Button stopButton = new() { Text = "停止", Width = 80, Height = 34, FlatStyle = FlatStyle.System };
    private readonly Button openSiteButton = new() { Text = "打开站点", AutoSize = true, Height = 34, FlatStyle = FlatStyle.System };
    private readonly Button openAdminButton = new() { Text = "打开后台", AutoSize = true, Height = 34, FlatStyle = FlatStyle.System };
    private readonly Button clearButton = new() { Text = "清空日志", AutoSize = true, Height = 34, FlatStyle = FlatStyle.System };

    private readonly RichTextBox logBox = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = Color.FromArgb(0xFA, 0xFA, 0xFA),
        ForeColor = Ink,
        Font = new Font("Consolas", 9.5F),
        WordWrap = false,
        DetectUrls = false,
        HideSelection = false,
    };

    private readonly Font logBold;
    private CancellationTokenSource? operation;
    private HostState state = HostState.Stopped;
    private readonly bool autoStart;
    private bool closingConfirmed;

    /// <param name="autoStart">命令行带 <c>--start</c>：窗口一出来就启动。</param>
    public LauncherForm(bool autoStart)
    {
        this.autoStart = autoStart;
        logBold = new Font(logBox.Font, FontStyle.Bold);
        runner = new HostRunner((text, kind) => pending.Enqueue((text, kind)));
        runner.HostExited += code => BeginInvoke(() =>
        {
            Log($"NetPress 已退出（代码 {code}）", code == 0 ? LogKind.Launcher : LogKind.Error);
            SetState(code == 0 ? HostState.Stopped : HostState.Failed, code == 0 ? "已停止" : $"已退出（代码 {code}）");
        });

        Text = "NetPress 启动器";
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.White;
        ForeColor = Ink;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(960, 640);
        MinimumSize = new Size(720, 420);
        KeyPreview = true;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        BuildLayout();
        LoadSettings();
        WireEvents();
        flushTimer.Start();
        SetState(HostState.Stopped, "已停止");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            flushTimer.Dispose();
            logBold.Dispose();
            runner.Dispose();
            operation?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (autoStart)
        {
            await StartOrRestartAsync();
        }
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (closingConfirmed || (!runner.IsRunning && operation is null))
        {
            SaveSettings();
            return;
        }

        var answer = MessageBox.Show(this, "关闭启动器时一并停止 NetPress？", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        SaveSettings();
        if (answer == DialogResult.No)
        {
            return;
        }

        e.Cancel = true;
        await StopAsync();
        closingConfirmed = true;
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.F5 && e.Shift && stopButton.Enabled)
        {
            stopButton.PerformClick();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.F5 && startButton.Enabled)
        {
            startButton.PerformClick();
            e.Handled = true;
        }
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(16, 12, 16, 16),
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var status = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
        statusText.Font = new Font(Font.FontFamily, 11F, FontStyle.Bold);
        status.Controls.AddRange([statusDot, statusText, urlLink]);
        root.Controls.Add(status);

        var repoRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 0, 6) };
        repoRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        repoRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        repoRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        repoRow.Controls.Add(Caption("仓库"), 0, 0);
        repoRow.Controls.Add(repoBox, 1, 0);
        repoRow.Controls.Add(browseButton, 2, 0);
        root.Controls.Add(repoRow);

        var options = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
        options.Controls.AddRange([Caption("端口"), portBox, buildBackend, buildFrontend, openAdmin]);
        root.Controls.Add(options);

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
        var gap = new Panel { Width = 16, Height = 1 };
        actions.Controls.AddRange([startButton, stopButton, gap, openSiteButton, openAdminButton, clearButton]);
        root.Controls.Add(actions);

        var logFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Line, Margin = Padding.Empty };
        var logInner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 4, 4), BackColor = logBox.BackColor };
        logInner.Controls.Add(logBox);
        logFrame.Controls.Add(logInner);
        root.Controls.Add(logFrame);

        Controls.Add(root);
        AcceptButton = startButton;
    }

    private static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 6, 8, 0) };

    private void LoadSettings()
    {
        var repo = LauncherSettings.IsRepoRoot(settings.RepoPath) ? settings.RepoPath : LauncherSettings.FindRepoRoot();
        repoBox.Text = repo ?? string.Empty;
        portBox.Value = Math.Clamp(settings.Port, 1, 65535);
        buildBackend.Checked = settings.BuildBackend;
        buildFrontend.Checked = settings.BuildFrontend;
        openAdmin.Checked = settings.OpenAdminWhenReady;
        UpdateUrl();
    }

    private void SaveSettings()
    {
        settings.RepoPath = repoBox.Text.Trim();
        settings.Port = (int)portBox.Value;
        settings.BuildBackend = buildBackend.Checked;
        settings.BuildFrontend = buildFrontend.Checked;
        settings.OpenAdminWhenReady = openAdmin.Checked;
        settings.Save();
    }

    private void WireEvents()
    {
        flushTimer.Tick += (_, _) => FlushLog();
        startButton.Click += async (_, _) => await StartOrRestartAsync();
        stopButton.Click += async (_, _) => await StopAsync();
        openSiteButton.Click += (_, _) => OpenUrl("/");
        openAdminButton.Click += (_, _) => OpenUrl("/admin");
        urlLink.LinkClicked += (_, _) => OpenUrl("/");
        clearButton.Click += (_, _) => logBox.Clear();
        portBox.ValueChanged += (_, _) => UpdateUrl();
        browseButton.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "选择 NetPress 仓库根目录（含 NetPress.slnx）", UseDescriptionForTitle = true };
            if (Directory.Exists(repoBox.Text))
            {
                dialog.InitialDirectory = repoBox.Text;
            }

            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                repoBox.Text = dialog.SelectedPath;
                SaveSettings();
            }
        };
    }

    private int Port => (int)portBox.Value;

    private string BaseUrl => $"http://localhost:{Port}";

    private void UpdateUrl() => urlLink.Text = BaseUrl;

    private async Task StartOrRestartAsync()
    {
        var repo = repoBox.Text.Trim();
        if (!LauncherSettings.IsRepoRoot(repo))
        {
            MessageBox.Show(this, "这个目录里没有 NetPress.slnx，请选择 NetPress 仓库根目录。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SaveSettings();
        operation = new CancellationTokenSource();
        var cancellationToken = operation.Token;
        var port = Port;
        try
        {
            Log(runner.IsRunning ? "—— 重启 ——" : "—— 启动 ——", LogKind.Launcher);
            SetState(HostState.Busy, "正在停止旧进程…");
            await runner.StopAsync(repo, port);

            if (buildFrontend.Checked)
            {
                var client = Path.Combine(repo, "client");
                if (!Directory.Exists(Path.Combine(client, "node_modules")))
                {
                    SetState(HostState.Busy, "安装前端依赖…");
                    if (await runner.RunAsync("cmd.exe", "/c pnpm install", client, cancellationToken) != 0)
                    {
                        Fail("pnpm install 失败");
                        return;
                    }
                }

                SetState(HostState.Busy, "构建前端…");
                if (await runner.RunAsync("cmd.exe", "/c pnpm build", client, cancellationToken) != 0)
                {
                    Fail("前端构建失败");
                    return;
                }
            }

            if (buildBackend.Checked)
            {
                SetState(HostState.Busy, "编译中…");
                if (await runner.RunAsync("dotnet", "build src/NetPress.Host -v:minimal -clp:NoSummary", repo, cancellationToken) != 0)
                {
                    Fail("编译失败");
                    return;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            SetState(HostState.Busy, "启动中…");
            runner.StartHost(repo, port);

            if (await runner.WaitUntilReadyAsync(port, TimeSpan.FromMinutes(3), cancellationToken))
            {
                Log($"NetPress 已就绪：{BaseUrl}", LogKind.Launcher);
                SetState(HostState.Running, "运行中");
                if (openAdmin.Checked)
                {
                    OpenUrl("/admin");
                }
            }
            else if (!runner.IsRunning)
            {
                Fail("启动后退出了");
            }
            else
            {
                Log("3 分钟内没有应答，进程仍在运行", LogKind.Warning);
                SetState(HostState.Running, "运行中（未应答）");
            }
        }
        catch (OperationCanceledException)
        {
            Log("已取消", LogKind.Launcher);
        }
        catch (Win32Exception ex)
        {
            Fail($"命令跑不起来：{ex.Message}");
        }
        finally
        {
            operation.Dispose();
            operation = null;
            UpdateButtons();
        }
    }

    private async Task StopAsync()
    {
        operation?.Cancel();
        SetState(HostState.Busy, "正在停止…");
        await runner.StopAsync(LauncherSettings.IsRepoRoot(repoBox.Text.Trim()) ? repoBox.Text.Trim() : null, Port);
        Log("已停止", LogKind.Launcher);
        SetState(HostState.Stopped, "已停止");
    }

    private void Fail(string message)
    {
        Log($"{message}，详情看上面的日志", LogKind.Error);
        SetState(HostState.Failed, message);
    }

    private void SetState(HostState value, string text)
    {
        state = value;
        statusText.Text = runner.HostPid is { } pid && value == HostState.Running ? $"{text}（PID {pid}）" : text;
        statusDot.ForeColor = value switch
        {
            HostState.Running => Ok,
            HostState.Busy => Pending,
            HostState.Failed => Bad,
            _ => Muted,
        };
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var busy = operation is not null || state == HostState.Busy;
        startButton.Enabled = !busy;
        startButton.Text = runner.IsRunning ? "重启 (F5)" : "启动 (F5)";
        stopButton.Enabled = busy || runner.IsRunning;
        repoBox.Enabled = browseButton.Enabled = portBox.Enabled = !busy && !runner.IsRunning;
    }

    private void OpenUrl(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(BaseUrl + path) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception ex)
        {
            Log($"打不开浏览器：{ex.Message}", LogKind.Error);
        }
    }

    private void Log(string text, LogKind kind) => pending.Enqueue((text, kind));

    private void FlushLog()
    {
        if (pending.IsEmpty)
        {
            return;
        }

        if (logBox.TextLength > 2_000_000)
        {
            logBox.Select(0, logBox.TextLength / 2);
            logBox.SelectedText = string.Empty;
        }

        var atEnd = logBox.SelectionStart >= logBox.TextLength - 1;
        while (pending.TryDequeue(out var entry))
        {
            logBox.SelectionStart = logBox.TextLength;
            logBox.SelectionLength = 0;
            logBox.SelectionColor = entry.Kind switch
            {
                LogKind.Error => Bad,
                LogKind.Warning => Pending,
                LogKind.Launcher => Muted,
                _ => Ink,
            };
            logBox.SelectionFont = entry.Kind == LogKind.Launcher ? logBold : logBox.Font;
            logBox.AppendText(entry.Text + Environment.NewLine);
        }

        if (atEnd)
        {
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }
    }
}
