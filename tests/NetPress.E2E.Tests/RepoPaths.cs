namespace NetPress.E2E.Tests;

/// <summary>仓库里的路径：测试程序集的位置反推仓库根与构建配置，再拼出宿主与命令行的产物路径。</summary>
internal static class RepoPaths
{
    /// <summary>测试程序集的输出目录（<c>artifacts/bin/NetPress.E2E.Tests/{配置}</c>）。</summary>
    public static string TestOutput { get; } = Path.GetDirectoryName(typeof(RepoPaths).Assembly.Location)!;

    /// <summary>构建配置（<c>debug</c> / <c>release</c>）：输出目录的最后一段。</summary>
    public static string Configuration { get; } = Path.GetFileName(TestOutput);

    /// <summary>仓库根：从输出目录往上找 <c>NetPress.slnx</c>。</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>产物根：测试程序集所在的那一份（<c>artifacts</c>，或 <c>-p:ArtifactsPath=…</c> 换到的 <c>artifacts-alt</c>），输出目录往上三层。</summary>
    public static string Artifacts { get; } = Path.GetFullPath(Path.Combine(TestOutput, "..", "..", ".."));

    /// <summary>某个项目的产物目录（与测试程序集同一份产物）。</summary>
    /// <param name="project">项目名（产物目录名）。</param>
    /// <returns>绝对路径。</returns>
    public static string Bin(string project) => Path.Combine(Artifacts, "bin", project, Configuration);

    /// <summary>命令行的入口程序集（程序集名是 <c>netpress</c>）。</summary>
    public static string CliDll { get; } = Path.Combine(Bin("NetPress.Cli"), "netpress.dll");

    /// <summary>宿主的入口程序集。</summary>
    public static string HostDll { get; } = Path.Combine(Bin("NetPress.Host"), "NetPress.Host.dll");

    /// <summary>宿主的内容根（<c>appsettings.json</c> 在这里，<c>themes/</c> 由它向上找到仓库根）。</summary>
    public static string HostContentRoot { get; } = Path.Combine(Root, "src", "NetPress.Host");

    /// <summary>示例插件 HelloHooks 的产物目录：拼测试用的 nupkg 要一个真程序集。</summary>
    public static string SampleBin { get; } = Bin("NetPress.Samples.HelloHooks");

    /// <summary>示例插件 Events 的产物目录：拼「插件区块」用例的 nupkg（主程序集 + 导出的契约程序集 + wwwroot）。</summary>
    public static string EventsBin { get; } = Bin("NetPress.Samples.Events");

    /// <summary>Playwright 的浏览器安装脚本（要 PowerShell 7 的 <c>pwsh</c>）。</summary>
    public static string PlaywrightScript { get; } = Path.Combine(TestOutput, "playwright.ps1");

    /// <summary>没有 <c>pwsh</c> 时装浏览器的另一条路：包里自带的 node 驱动。</summary>
    public static string PlaywrightNodeCommand { get; } =
        $"\"{Path.Combine(TestOutput, ".playwright", "node", "win32_x64", "node.exe")}\" \"{Path.Combine(TestOutput, ".playwright", "package", "cli.js")}\" install chromium";

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(TestOutput);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NetPress.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"从 {TestOutput} 往上没找到 NetPress.slnx，无法定位仓库根。");
    }
}
