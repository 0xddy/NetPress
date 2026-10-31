using System.CommandLine;
using System.Reflection;
using System.Text;
using NetPress.Cli.Reference;
using NetPress.Kernel.Hooks;
using NetPress.Modules.Audit;
using NetPress.Modules.Comments;
using NetPress.Modules.Feeds;
using NetPress.Modules.Mcp;
using NetPress.Modules.Menus;
using NetPress.Modules.Notifications;
using NetPress.Modules.Posts;
using NetPress.Modules.Search;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Modules.Webhooks;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress docs reference</c>：从代码生成开发者参考（<c>docs/reference/</c>：钩子目录 JSON、钩子 / 注册表 / Liquid / 区块参考页）。不需要装好的站点。</summary>
internal static class DocsCommands
{
    /// <summary>扫钩子的程序集：SDK 与内置模块（站点上启用的插件声明的钩子在诊断页与 REST 的目录里另外列出）。</summary>
    internal static IReadOnlyList<Assembly> HookAssemblies { get; } =
    [
        typeof(Plugin).Assembly,
        typeof(PostsPlugin).Assembly,
        typeof(CommentsPlugin).Assembly,
        typeof(MenusPlugin).Assembly,
        typeof(SeoPlugin).Assembly,
        typeof(FeedsPlugin).Assembly,
        typeof(SitemapsPlugin).Assembly,
        typeof(SearchPlugin).Assembly,
        typeof(WebhooksPlugin).Assembly,
        typeof(McpPlugin).Assembly,
        typeof(AuditPlugin).Assembly,
        typeof(NotificationsPlugin).Assembly,
    ];

    public static Command Create(CommandContext context)
    {
        var docs = new Command("docs", "开发者文档");
        docs.Subcommands.Add(Reference(context));
        return docs;
    }

    private static Command Reference(CommandContext context)
    {
        var output = new Option<DirectoryInfo?>("--output", "-o") { Description = "输出目录；缺省为内容根下的 docs/reference" };
        var command = new Command("reference", "生成 hooks.json 与钩子 / 注册表 / Liquid / 区块参考页（输出是确定的，可以提交进仓库）");
        command.Options.Add(output);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var directory = parse.GetValue(output)?.FullName ?? Path.Combine(context.ContentRoot ?? Directory.GetCurrentDirectory(), "docs", "reference");
            Directory.CreateDirectory(directory);
            var hooks = HookCatalog.Scan(HookAssemblies);
            var files = ReferenceWriter.Build(hooks);
            foreach (var (name, content) in files)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, name), content, new UTF8Encoding(false), cancellationToken);
            }

            await context.Output.WriteLineAsync($"已生成 {files.Count} 个文件到 {directory}：钩子 {hooks.Count} 个（{hooks.Count(static h => h.Summary.Length == 0)} 个没有说明）");
            return CliApp.Ok;
        });
        return command;
    }
}
