using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Cli.Commands;

/// <summary>
/// <c>netpress export</c> 与 <c>netpress import wxr</c>：WXR 导出到文件、从文件导入（同后台「工具 → 导入 / 导出」与 REST 走同一个导出器 / 导入器）。
/// 两个命令都先按库里的描述起 Shell（内容类型、分类法、区块渲染都在 Shell 里）。
/// </summary>
internal static class TransferCommands
{
    public static Command Export(CommandContext context)
    {
        var output = new Option<FileInfo?>("--output", "-o") { Description = "写到这个文件；缺省写到标准输出" };
        var content = new Option<string>("--content") { Description = "导什么：all（全部）、post、page、media 或插件的内容类型名", DefaultValueFactory = static _ => WxrExportOptions.All };
        var author = new Option<long?>("--author") { Description = "只要这个作者（用户 ID）的；按类型导时才生效" };
        var start = new Option<string?>("--start") { Description = "起始月份 yyyy-MM；按类型导时才生效" };
        var end = new Option<string?>("--end") { Description = "结束月份 yyyy-MM（含整月）；按类型导时才生效" };
        var status = new Option<string?>("--status") { Description = "只要这个状态的：published / draft / pending / scheduled / private / trashed" };
        var category = new Option<string?>("--category") { Description = "只要挂着这个分类目录（slug）的文章" };

        var command = new Command("export", "导出成 WordPress eXtended RSS（WXR）文件");
        command.Options.Add(output);
        command.Options.Add(content);
        command.Options.Add(author);
        command.Options.Add(start);
        command.Options.Add(end);
        command.Options.Add(status);
        command.Options.Add(category);
        command.SetAction(async (parse, cancellationToken) =>
        {
            if (!TryMonth(parse.GetValue(start), out var from) || !TryMonth(parse.GetValue(end), out var to))
            {
                await context.Error.WriteLineAsync("月份要写成 yyyy-MM");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var exporter = scope.ServiceProvider.GetRequiredService<IWxrExporter>();
            var options = new WxrExportOptions
            {
                Content = parse.GetValue(content)!,
                AuthorId = parse.GetValue(author),
                From = from,
                To = to,
                Status = parse.GetValue(status),
                Category = parse.GetValue(category),
            };

            try
            {
                if (parse.GetValue(output) is { } file)
                {
                    var count = await ExportFileAsync(file, exporter, options, cancellationToken);

                    await runtime.Output.WriteLineAsync($"已导出 {count} 条内容到 {file.FullName}");
                }
                else
                {
                    using var buffer = new MemoryStream();
                    _ = await exporter.ExportAsync(buffer, options, cancellationToken);
                    buffer.Position = 0;
                    using var reader = new StreamReader(buffer);
                    await runtime.Output.WriteAsync(await reader.ReadToEndAsync(cancellationToken));
                }
            }
            catch (ContentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static async Task<int> ExportFileAsync(FileInfo file, IWxrExporter exporter, WxrExportOptions options, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(file.DirectoryName))
        {
            Directory.CreateDirectory(file.DirectoryName);
        }

        var temporary = Path.Combine(file.DirectoryName!, $".netpress-export-{Guid.NewGuid():N}.tmp");
        var open = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows() && file.Exists)
        {
            open.UnixCreateMode = File.GetUnixFileMode(file.FullName);
        }

        var stream = new FileStream(temporary, open);
        try
        {
            int count;
            await using (stream)
            {
                count = await exporter.ExportAsync(stream, options, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, file.FullName, overwrite: true);
            return count;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static Command Import(CommandContext context)
    {
        var import = new Command("import", "从别的站点导入");
        import.Subcommands.Add(Wxr(context));
        return import;
    }

    private static Command Wxr(CommandContext context)
    {
        var file = new Argument<FileInfo>("file") { Description = "WordPress 导出的 WXR（.xml）文件" };
        var fetch = new Option<bool>("--fetch-attachments") { Description = "按文件里的地址下载附件存进媒体库（同导入器的「下载并导入文件附件」）" };
        var map = new Option<string[]>("--author") { Description = "作者去向：文件里的登录名=本站登录名，可重复；没列的按同名找，没有就创建", AllowMultipleArgumentsPerToken = false };
        var create = new Option<string[]>("--new-author") { Description = "以新用户名创建：文件里的登录名=新登录名，可重复" };
        var fallback = new Option<string?>("--default-author") { Description = "作者对不上任何用户时归给这个登录名的用户" };

        var command = new Command("wxr", "导入一个 WXR 文件：作者、分类目录 / 标签、文章 / 页面 / 附件、评论");
        command.Arguments.Add(file);
        command.Options.Add(fetch);
        command.Options.Add(map);
        command.Options.Add(create);
        command.Options.Add(fallback);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var source = parse.GetValue(file)!;
            if (!source.Exists)
            {
                await context.Error.WriteLineAsync($"文件 {source.FullName} 不存在");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var assignments = new Dictionary<string, WxrAuthorAssignment>(StringComparer.Ordinal);
            foreach (var pair in parse.GetValue(map) ?? [])
            {
                var (login, target) = Split(pair);
                if (await users.FindByNameAsync(target, cancellationToken) is not { } user)
                {
                    await runtime.Error.WriteLineAsync($"用户 {target} 不存在");
                    return CliApp.Failed;
                }

                assignments[login] = new WxrAuthorAssignment { ExistingUserId = user.Id };
            }

            foreach (var pair in parse.GetValue(create) ?? [])
            {
                var (login, name) = Split(pair);
                assignments[login] = new WxrAuthorAssignment { CreateUserName = name };
            }

            long? fallbackId = null;
            if (parse.GetValue(fallback) is { Length: > 0 } fallbackLogin)
            {
                fallbackId = (await users.FindByNameAsync(fallbackLogin, cancellationToken))?.Id;
                if (fallbackId is null)
                {
                    await runtime.Error.WriteLineAsync($"用户 {fallbackLogin} 不存在");
                    return CliApp.Failed;
                }
            }

            var importer = scope.ServiceProvider.GetRequiredService<IWxrImporter>();
            WxrImportReport report;
            try
            {
                await using var stream = source.OpenRead();
                var options = new WxrImportOptions
                {
                    Authors = assignments,
                    FetchAttachments = parse.GetValue(fetch),
                    FallbackAuthorId = fallbackId,
                    AllowCustomCss = true,
                    AllowUnfilteredHtml = true,
                };
                report = await importer.ImportAsync(stream, options, cancellationToken);
            }
            catch (WxrFormatException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }

            foreach (var problem in report.Problems)
            {
                await runtime.Output.WriteLineAsync("• " + problem);
            }

            await runtime.Output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"已导入 {report.Contents} 条内容、{report.Media} 个媒体、{report.Comments} 条评论、{report.Terms} 个术语，新建 {report.Users} 个用户，跳过 {report.Skipped} 条"));
            return CliApp.Ok;
        });
        return command;
    }

    private static (string Login, string Target) Split(string pair)
    {
        var index = pair.IndexOf('=', StringComparison.Ordinal);
        return index <= 0 ? (pair.Trim(), pair.Trim()) : (pair[..index].Trim(), pair[(index + 1)..].Trim());
    }

    private static bool TryMonth(string? text, out DateOnly? month)
    {
        month = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        month = parsed;
        return true;
    }
}
