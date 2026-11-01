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
        var i18n = new Command("i18n", "翻译：提取原文");
        i18n.Subcommands.Add(Extract(context));
        return i18n;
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
