using System.CommandLine;
using System.Text;
using NetPress.Localization;
using NetPress.Localization.Extraction;
using NetPress.Localization.Po;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress i18n extract</c>：扫 C# / Razor / Liquid / TypeScript 源码提取可翻译原文，生成 POT 模板。不需要装好的站点。</summary>
internal static class I18nCommands
{
    public static Command Create(CommandContext context)
    {
        var i18n = new Command("i18n", "翻译：提取稳定键与编译中文回退资源");
        i18n.Subcommands.Add(Extract(context));
        i18n.Subcommands.Add(Compile(context));
        return i18n;
    }

    private static Command Compile(CommandContext context)
    {
        var root = new Option<string?>("--root") { Description = "仓库根目录；缺省为当前目录" };
        var pot = new Option<string?>("--pot") { Description = "POT 路径，相对 --root" };
        var chinese = new Option<string?>("--chinese") { Description = "中文 PO 路径，相对 --root" };
        var english = new Option<string?>("--english") { Description = "英文 PO 路径，相对 --root" };
        var sdk = new Option<string?>("--sdk-output") { Description = "SDK 生成文件路径，相对 --root" };
        var client = new Option<string?>("--client-output") { Description = "前端生成文件路径，相对 --root" };
        var ui = new Option<string?>("--ui-output") { Description = "独立 UI 生成文件路径，相对 --root" };
        var command = new Command("compile", "校验中英文 PO，并从中文 PO 生成 SDK、UI 与前端回退资源");
        foreach (var option in new[] { root, pot, chinese, english, sdk, client, ui })
        {
            command.Options.Add(option);
        }

        command.SetAction(async (parse, cancellationToken) =>
        {
            var directory = Path.GetFullPath(parse.GetValue(root) ?? Directory.GetCurrentDirectory());
            string Resolve(Option<string?> option, string fallback) => Path.GetFullPath(parse.GetValue(option) ?? fallback, directory);
            try
            {
                const string languages = "src/NetPress.Localization/Languages/";
                var template = PoParser.Parse(await File.ReadAllTextAsync(Resolve(pot, languages + "netpress.pot"), cancellationToken));
                var zh = PoParser.Parse(await File.ReadAllTextAsync(Resolve(chinese, languages + "netpress-zh-CN.po"), cancellationToken));
                var en = PoParser.Parse(await File.ReadAllTextAsync(Resolve(english, languages + "netpress-en-US.po"), cancellationToken));
                var errors = CatalogCompiler.Validate(template, zh, en);
                if (errors.Count > 0)
                {
                    await context.Error.WriteLineAsync(string.Join('\n', errors));
                    return 1;
                }

                // 校验与生成全部成功后才开始写文件，错误资源不能覆盖已有回退表。
                var outputs = new[]
                {
                    (Resolve(sdk, "src/NetPress.Sdk/Localization/SourceMessages.g.cs"), CatalogCompiler.RenderSdk(zh)),
                    (Resolve(client, "client/i18n/src/source.ts"), CatalogCompiler.RenderScript(zh, template)),
                    (Resolve(ui, "src/NetPress.UI/NpTextDefaults.g.cs"), CatalogCompiler.RenderUi(zh, template)),
                };
                foreach (var (file, content) in outputs)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    await File.WriteAllTextAsync(file, content, new UTF8Encoding(false), cancellationToken);
                }

                await context.Output.WriteLineAsync($"已编译 {zh.Entries.Count} 条中文资源（SDK / UI / TypeScript）");
                return CliApp.Ok;
            }
            catch (Exception exception) when (exception is IOException or PoFormatException or UnauthorizedAccessException)
            {
                await context.Error.WriteLineAsync(exception.Message);
                return 1;
            }
        });
        return command;
    }

    private static Command Extract(CommandContext context)
    {
        var root = new Option<DirectoryInfo?>("--root") { Description = "源码根目录（仓库根或插件根）；缺省为当前目录" };
        var domain = new Option<string?>("--domain") { Description = $"文本域；缺省为 {TextDomains.Core}" };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "输出的 POT 文件；缺省为 {根}/languages/{文本域}.pot" };
        var command = new Command("extract", "从源码提取可翻译原文，生成 POT（输出是确定的，可以提交进仓库）");
        command.Options.Add(root);
        command.Options.Add(domain);
        command.Options.Add(output);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var directory = Path.GetFullPath(parse.GetValue(root)?.FullName ?? Directory.GetCurrentDirectory());
            var textDomain = parse.GetValue(domain) is { Length: > 0 } value ? value : TextDomains.Core;
            var file = parse.GetValue(output)?.FullName ?? Path.Combine(directory, "languages", textDomain + ".pot");
            var extractor = new PotExtractor(directory);
            var catalog = PotExtractor.ToCatalog(extractor.Scan(extractor.DefaultFiles()), textDomain);
            var folder = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            await File.WriteAllTextAsync(file, PoWriter.Write(catalog), new UTF8Encoding(false), cancellationToken);
            await context.Output.WriteLineAsync($"已提取 {catalog.Entries.Count} 条原文：{file}");
            return CliApp.Ok;
        });
        return command;
    }
}
