using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Fields;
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
        var field = new Option<string[]>("--field") { Description = "字段值，name=value；value 是 JSON（数字、true/false、[...]、{...}）或纯文本，可重复", AllowMultipleArgumentsPerToken = false };

        var command = new Command("create", "创建内容");
        command.Options.Add(type);
        command.Options.Add(title);
        command.Options.Add(slug);
        command.Options.Add(status);
        command.Options.Add(excerpt);
        command.Options.Add(body);
        command.Options.Add(bodyFile);
        command.Options.Add(field);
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

            Dictionary<string, JsonElement> fields;
            try
            {
                fields = ParseFields(parse.GetValue(field) ?? []);
            }
            catch (ArgumentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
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
                    Fields = fields,
                }, cancellationToken);
            }
            catch (ContentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }

            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var saved = result.Content!;
            await runtime.Output.WriteLineAsync($"已创建 {saved.Type} #{saved.Id}「{saved.Title}」，slug {saved.Slug}，状态 {saved.Status}，地址 {router.PermalinkFor(saved) ?? "（不公开）"}");
            return CliApp.Ok;
        });
        return command;
    }

    /// <summary><c>name=value</c> 解析成字段值：value 能按 JSON 解析（数字、布尔、数组、对象、带引号的字符串）就按 JSON，否则按纯文本。</summary>
    internal static Dictionary<string, JsonElement> ParseFields(IReadOnlyList<string> pairs)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                throw new ArgumentException($"--field 要写成 name=value：{pair}");
            }

            var name = pair[..separator].Trim();
            var text = pair[(separator + 1)..];
            fields[name] = LooksLikeJson(text) ? ParseJson(text) : JsonSerializer.SerializeToElement(text, FieldJsonContext.Default.String);
        }

        return fields;
    }

    private static bool LooksLikeJson(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length > 0
            && (trimmed[0] is '[' or '{' or '"' || trimmed is "true" or "false" or "null" || decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out _));
    }

    private static JsonElement ParseJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(text, FieldJsonContext.Default.String);
        }
    }
}
