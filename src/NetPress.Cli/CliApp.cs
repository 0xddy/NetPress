using System.CommandLine;
using NetPress.Cli.Commands;

namespace NetPress.Cli;

/// <summary>命令树：<c>install</c>、<c>migrate</c>、<c>content create</c>、<c>term</c>、<c>comment</c>、<c>menu</c>、<c>media</c>、<c>job</c>、<c>token</c>、<c>oauth</c>、<c>mcp</c>、<c>plugin</c>、<c>theme</c>、<c>user</c>、<c>diagnostics</c>、<c>export</c>、<c>import</c>、<c>docs</c>、<c>i18n</c>。</summary>
internal static class CliApp
{
    /// <summary>退出码：成功。</summary>
    public const int Ok = 0;

    /// <summary>退出码：失败（原因在标准错误）。</summary>
    public const int Failed = 1;

    /// <summary>退出码：尚未实现。</summary>
    public const int NotImplemented = 2;

    /// <summary>解析并执行。</summary>
    /// <param name="args">参数。</param>
    /// <param name="output">标准输出。</param>
    /// <param name="error">标准错误。</param>
    /// <param name="contentRoot">内容根（找 appsettings.json、themes/ 的起点）；缺省为当前目录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>退出码。</returns>
    public static Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, string? contentRoot = null, CancellationToken cancellationToken = default)
    {
        var root = Build(output, error, contentRoot);
        var configuration = new InvocationConfiguration { Output = output, Error = error };
        return root.Parse(args).InvokeAsync(configuration, cancellationToken);
    }

    private static RootCommand Build(TextWriter output, TextWriter error, string? contentRoot)
    {
        var dataDirectory = new Option<string?>("--data-directory") { Description = "数据目录（SQLite 库、影子副本）；缺省读配置 DataDirectory，再缺省为 ./data" };
        var database = new Option<string?>("--database") { Description = "数据库提供者：sqlite（默认）、postgresql 或 mysql；缺省读配置 Database:Provider" };
        var connection = new Option<string?>("--connection") { Description = "连接串；缺省读配置 ConnectionStrings:netpress" };
        var verbose = new Option<bool>("--verbose", "-v") { Description = "输出信息级日志" };
        var root = new RootCommand("NetPress 命令行（对应 WP-CLI，核心自带）");
        root.Options.Add(dataDirectory);
        root.Options.Add(database);
        root.Options.Add(connection);
        root.Options.Add(verbose);

        var context = new CommandContext(output, error, contentRoot, parse => new CliSettings(parse.GetValue(dataDirectory), parse.GetValue(database), parse.GetValue(connection), parse.GetValue(verbose), contentRoot));
        root.Subcommands.Add(InstallCommand.Create(context));
        root.Subcommands.Add(MigrateCommand.Create(context));
        root.Subcommands.Add(ContentCommands.Create(context));
        root.Subcommands.Add(TermCommands.Create(context));
        root.Subcommands.Add(CommentCommands.Create(context));
        root.Subcommands.Add(MenuCommands.Create(context));
        root.Subcommands.Add(MediaCommands.Create(context));
        root.Subcommands.Add(JobCommands.Create(context));
        root.Subcommands.Add(SearchCommands.Create(context));
        root.Subcommands.Add(TokenCommands.Create(context));
        root.Subcommands.Add(OAuthCommands.Create(context));
        root.Subcommands.Add(McpCommands.Create(context));
        root.Subcommands.Add(PluginCommands.Create(context));
        root.Subcommands.Add(ThemeCommands.Create(context));
        root.Subcommands.Add(UserCommands.Create(context));
        root.Subcommands.Add(DiagnosticsCommand.Create(context));
        root.Subcommands.Add(TransferCommands.Export(context));
        root.Subcommands.Add(TransferCommands.Import(context));
        root.Subcommands.Add(DocsCommands.Create(context));
        root.Subcommands.Add(I18nCommands.Create(context));
        return root;
    }
}

/// <summary>各命令共用：输出流、内容根、从解析结果取全局参数。</summary>
internal sealed record CommandContext(TextWriter Output, TextWriter Error, string? ContentRoot, Func<ParseResult, CliSettings> Settings)
{
    /// <summary>按解析结果组合运行时。</summary>
    /// <param name="parse">解析结果。</param>
    /// <returns>运行时。</returns>
    public CliRuntime CreateRuntime(ParseResult parse) => CliRuntime.Create(Settings(parse), Output, Error);
}
