using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Routing;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress content create</c>：起当前描述的 Shell，经 <see cref="IContentStore"/> 保存（走 slug、钩子与否决）。</summary>
internal static class ContentCommands
{
    public static Command Create(CommandContext context)
    {
        var content = new Command("content", "内容管理");
        content.Subcommands.Add(CreateCommand(context));
        return content;
    }

    private static Command CreateCommand(CommandContext context)
    {
        var type = new Option<string>("--type") { Description = "内容类型", DefaultValueFactory = static _ => "post" };
        var title = new Option<string>("--title") { Description = "标题", Required = true };
        var slug = new Option<string?>("--slug") { Description = "slug；缺省由标题生成" };
        var status = new Option<string>("--status") { Description = "状态：draft / published / private / pending", DefaultValueFactory = static _ => ContentStatus.Draft };
        var excerpt = new Option<string?>("--excerpt") { Description = "摘要" };
        var body = new Option<string?>("--body") { Description = "正文纯文本，每行一段" };
        var bodyFile = new Option<FileInfo?>("--body-file") { Description = "正文文件：.json 按区块树读取，其他按纯文本" };

        var command = new Command("create", "创建内容");
        command.Options.Add(type);
        command.Options.Add(title);
        command.Options.Add(slug);
        command.Options.Add(status);
        command.Options.Add(excerpt);
        command.Options.Add(body);
        command.Options.Add(bodyFile);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            BlockTree tree;
            if (parse.GetValue(bodyFile) is { } file)
            {
                var text = await File.ReadAllTextAsync(file.FullName, cancellationToken);
                tree = file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ? BlockTree.Parse(text) : BlockTree.FromText(text);
            }
            else
            {
                tree = parse.GetValue(body) is { } plain ? BlockTree.FromText(plain) : BlockTree.Empty;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();
            ContentSaveResult result;
            try
            {
                result = await store.SaveAsync(new ContentDraft(parse.GetValue(type)!)
                {
                    Title = parse.GetValue(title)!,
                    Slug = parse.GetValue(slug),
                    Status = parse.GetValue(status)!,
                    Excerpt = parse.GetValue(excerpt),
                    Body = tree,
                }, cancellationToken);
            }
            catch (ContentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }

            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被插件否决：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var saved = result.Content!;
            await runtime.Output.WriteLineAsync($"已创建 {saved.Type} #{saved.Id}「{saved.Title}」，slug {saved.Slug}，状态 {saved.Status}，地址 {router.PermalinkFor(saved) ?? "（不公开）"}");
            return CliApp.Ok;
        });
        return command;
    }
}
