using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Plugins;
using NetPress.Themes;
using NetPress.Theming;
using NuGet.Versioning;

namespace NetPress.Cli.Commands;

/// <summary>
/// <c>netpress theme install / delete / installed / search / updates / update / pack</c>：主题包管理，走主题子系统的 <see cref="IThemeInstaller"/>
/// （与后台、REST 同一套：哈希与签名、清单与布局、审计，解到 <c>{Themes:InstallDirectory}/{id}/{version}_{sha8}/</c> 再换 <c>current</c> 指针）。
/// 命令行没有宿主：装、更新之前先按库里的描述建好 Shell，安装器才知道当前主题链——更新的是当前主题链上的主题时，它重建本进程的 Shell 并把描述版本 + 1，
/// 运行中的宿主按版本号轮询跟着重建。<c>install</c> 的参数是 <c>http://</c> / <c>https://</c> 开头的地址时从地址安装。<c>pack</c> 把主题目录打成 zip（同 WordPress 主题包）或 nupkg（主题源用）。
/// </summary>
internal static class ThemePackageCommands
{
    /// <summary>主题源里的包类型（同 <see cref="PackagePipeline.ThemePackageType"/>）。</summary>
    private const string PackageType = PackagePipeline.ThemePackageType;

    public static Command Install(CommandContext context)
    {
        var package = new Argument<string>("package") { Description = "包文件路径（.zip 或 .nupkg）、包文件的地址（http:// 或 https:// 开头，从地址安装），或主题源里的包 ID（即主题 ID）" };
        var version = new Option<string?>("--version") { Description = "版本（按包 ID 从主题源安装时用）；缺省为最新稳定版" };
        var source = new Option<string?>("--source") { Description = "只用这个源（Plugins:Sources 里的名字）" };
        var sha256 = new Option<string?>("--sha256") { Description = "期望的包文件 SHA-256（十六进制）；给了就比对，不一致不装" };
        var force = new Option<bool>("--force") { Description = "越过审计里的错误（宿主版本、包与清单不一致等）继续安装；签名、哈希、保留 ID 的错误不能越过" };
        var replace = new Option<bool>("--replace") { Description = "同 ID 已安装时使用上传的版本替换已安装版本（升级或降级）；不加只列出比较并退出" };
        var noAudit = new Option<bool>("--no-audit") { Description = "跳过审计（宿主版本、程序集、漏洞库）" };
        var activate = new Option<bool>("--activate") { Description = "装好后启用这个主题（核对它的要求，要的插件已装就一并启用）" };

        var command = new Command("install", "安装主题包（本地 zip / nupkg、包的地址，或主题源里的包 ID）");
        command.Arguments.Add(package);
        command.Options.Add(version);
        command.Options.Add(source);
        command.Options.Add(sha256);
        command.Options.Add(force);
        command.Options.Add(replace);
        command.Options.Add(noAudit);
        command.Options.Add(activate);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var target = parse.GetValue(package)!;
            Uri? url = null;
            if (PluginInstallCommands.IsUrlTarget(target) && !Uri.TryCreate(target, UriKind.Absolute, out url))
            {
                await context.Error.WriteLineAsync($"地址 {target} 不合法：要是 http:// 或 https:// 开头的完整地址");
                return CliApp.Failed;
            }

            var file = url is null && File.Exists(target);
            if (url is null && !file && (target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)))
            {
                await context.Error.WriteLineAsync($"包文件 {target} 不存在");
                return CliApp.Failed;
            }

            var wanted = parse.GetValue(version);
            if (wanted is { Length: > 0 } && !SemanticVersion.TryParse(wanted, out _))
            {
                await context.Error.WriteLineAsync($"版本 {wanted} 不是合法的语义化版本");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IThemeInstaller>();

            // 安装器要知道当前主题链（更新当前主题时重建 Shell）；建不起来就按库里的描述处理（只把描述版本 + 1，交给宿主重建）
            await runtime.EnsureShellAsync(cancellationToken);
            var options = new ThemeInstallOptions
            {
                ExpectedSha256 = parse.GetValue(sha256),
                Force = parse.GetValue(force),
                Replace = parse.GetValue(replace),
                Audit = !parse.GetValue(noAudit),
                Source = parse.GetValue(source),
                // 命令行是服务器上的运维，同 WP-CLI：带程序集的主题照装
                AllowAssembly = true,
            };

            ThemeInstallResult result;
            if (url is not null)
            {
                result = await installer.InstallFromUrlAsync(url, options, cancellationToken);
            }
            else if (file)
            {
                await using var stream = File.OpenRead(target);
                result = await installer.InstallAsync(stream, options, cancellationToken);
            }
            else
            {
                result = await installer.InstallAsync(target, wanted, options, cancellationToken);
            }

            if (result.Outcome == ThemeInstallOutcome.Exists)
            {
                // 命令行不留暂存：要替换就带 --replace 再装一次
                if (result.PendingId is { } pendingId)
                {
                    _ = await installer.DiscardAsync(pendingId, CancellationToken.None);
                }

                await WriteExistsAsync(runtime.Error, result);
                return CliApp.Failed;
            }

            if (!await ReportAsync(runtime, result, "主题安装失败。"))
            {
                return CliApp.Failed;
            }

            if (!parse.GetValue(activate))
            {
                await runtime.Output.WriteLineAsync($"尚未启用；用 theme use {result.Id} 启用。");
                return CliApp.Ok;
            }

            return await ThemeCommands.UseAsync(runtime, result.Id!, cancellationToken);
        });
        return command;
    }

    public static Command Delete(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "主题 ID" };
        var deleteData = new Option<bool>("--delete-data") { Description = "同时删除这个主题的设置、模板覆盖与区域内容（缺省保留，重新安装后还在）" };
        var command = new Command("delete", "删除装进安装根的主题（随部署的、当前主题与它的父主题不能删）");
        command.Arguments.Add(id);
        command.Options.Add(deleteData);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IThemeInstaller>();
            var themeId = parse.GetValue(id)!;
            var erase = parse.GetValue(deleteData);
            var result = await installer.DeleteAsync(themeId, erase, cancellationToken);
            if (!result.Succeeded)
            {
                var message = result.Message ?? $"没有删除主题 {themeId}";
                if (result.Code == "active")
                {
                    message += "（theme use 换一个主题）";
                }

                await runtime.Error.WriteLineAsync(message);
                return CliApp.Failed;
            }

            if (result.Warning is { Length: > 0 })
            {
                await runtime.Error.WriteLineAsync($"警告：{result.Warning}");
            }

            await runtime.Output.WriteLineAsync($"主题已删除。{themeId}{(erase ? "，设置、模板覆盖与区域已一并删除" : "")}");
            if (runtime.Themes.FindBundled(themeId) is not null)
            {
                await runtime.Output.WriteLineAsync($"  随部署的 {themeId} 重新可见。");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Installed(CommandContext context)
    {
        var command = new Command("installed", "列出装进安装根的主题包（每个主题 current 指着的版本）");
        command.SetAction(async (parse, _) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IThemeInstaller>();
            var packages = installer.Installed();
            await runtime.Output.WriteLineAsync($"已安装的主题包 {packages.Count} 个（{installer.InstallRoot ?? "未配置 Themes:InstallDirectory"}）");
            foreach (var installed in packages)
            {
                var at = installed.InstalledAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                await runtime.Output.WriteLineAsync($"  {installed.Id} {installed.Version}  安装于 {at}Z  来源 {installed.Source}  签名 {installed.Signer ?? "无"}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Search(CommandContext context)
    {
        var query = new Argument<string>("query") { Description = "关键词" };
        var take = new Option<int>("--take") { Description = "最多几条", DefaultValueFactory = static _ => 20 };
        var command = new Command("search", "在配置的源里搜主题包（packageType NetPressTheme 或标签 netpress-theme）");
        command.Arguments.Add(query);
        command.Options.Add(take);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IThemeInstaller>();
            var packages = await installer.SearchAsync(parse.GetValue(query)!, Math.Clamp(parse.GetValue(take), 1, 100), cancellationToken);
            if (packages.Count == 0)
            {
                await runtime.Output.WriteLineAsync("没有找到");
                return CliApp.Ok;
            }

            await runtime.Output.WriteLineAsync($"找到 {packages.Count} 个主题包：");
            foreach (var found in packages)
            {
                await runtime.Output.WriteLineAsync($"  {found.Id} {found.Version}  {found.Title ?? ""}  ({found.Source})");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Updates(CommandContext context)
    {
        var check = new Option<bool>("--check") { Description = "先查一遍源再列（不加只显示本进程上次检查的结果）" };
        var command = new Command("updates", "列出可用的主题更新（只查有来源记录的已安装主题）");
        command.Options.Add(check);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IThemeInstaller>();
            var checking = parse.GetValue(check);
            var available = checking ? await installer.CheckAsync(cancellationToken) : installer.Available;
            if (available.Count == 0)
            {
                await runtime.Output.WriteLineAsync(checking ? "您的所有主题均为最新版本。" : "没有记录到可用的更新（加 --check 查一遍源）。");
                return CliApp.Ok;
            }

            await runtime.Output.WriteLineAsync($"可用更新 {available.Count} 个：");
            foreach (var update in available)
            {
                await runtime.Output.WriteLineAsync($"  {update.Id} {update.Current.ToNormalizedString()} → {update.Latest.ToNormalizedString()}  （{update.Source}）");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Update(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "主题 ID" };
        var version = new Option<string?>("--version") { Description = "目标版本；缺省为源上最新的稳定版" };
        var command = new Command("update", "从源更新主题（更新的是当前主题链上的主题时重建 Shell，失败就留在旧版本）");
        command.Arguments.Add(id);
        command.Options.Add(version);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var wanted = parse.GetValue(version);
            if (wanted is { Length: > 0 } && !SemanticVersion.TryParse(wanted, out _))
            {
                await context.Error.WriteLineAsync($"版本 {wanted} 不是合法的语义化版本");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IThemeInstaller>();
            await runtime.EnsureShellAsync(cancellationToken);
            var result = await installer.UpdateAsync(parse.GetValue(id)!, wanted, cancellationToken);
            return await ReportAsync(runtime, result, "主题升级失败。") ? CliApp.Ok : CliApp.Failed;
        });
        return command;
    }

    public static Command Pack(CommandContext context)
    {
        var directory = new Argument<string>("directory") { Description = "主题目录（根上有 theme.json）" };
        var output = new Option<string?>("--output", "-o") { Description = "输出文件；缺省为当前目录下的 {id}.{version}.zip（--nupkg 时为 .nupkg）" };
        var nupkg = new Option<bool>("--nupkg") { Description = "打成 nupkg（主题源用：nuspec 的 id 即主题 ID、version 同 theme.json，packageType NetPressTheme、标签 netpress-theme，文件放在包根）；缺省打 zip（文件放在 {id}/ 下，同 WordPress 主题包）" };
        var command = new Command("pack", "把主题目录打成可上传、可发布的主题包");
        command.Arguments.Add(directory);
        command.Options.Add(output);
        command.Options.Add(nupkg);
        command.SetAction(async (parse, cancellationToken) =>
        {
            // 只读目录、写文件：不用组合运行时（不碰数据库）
            var root = Path.GetFullPath(parse.GetValue(directory)!);
            var manifestPath = Path.Combine(root, ThemeDirectory.ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                await context.Error.WriteLineAsync($"目录 {root} 的根上没有 {ThemeDirectory.ManifestFileName}");
                return CliApp.Failed;
            }

            ThemeManifest manifest;
            try
            {
                manifest = ThemeManifest.Parse(await File.ReadAllTextAsync(manifestPath, cancellationToken));
            }
            catch (PluginManifestException ex)
            {
                await context.Error.WriteLineAsync("主题清单不合法：" + string.Join("", ex.Errors));
                return CliApp.Failed;
            }

            var asNupkg = parse.GetValue(nupkg);
            var version = SemanticVersion.Parse(manifest.Version).ToNormalizedString();
            var target = parse.GetValue(output) is { Length: > 0 } explicitPath
                ? Path.GetFullPath(explicitPath)
                : Path.Combine(Directory.GetCurrentDirectory(), $"{manifest.Id}.{version}{(asNupkg ? ".nupkg" : ".zip")}");
            var files = CollectFiles(root, target);
            if (manifest.Assembly is { } assembly && !files.Contains(assembly.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
            {
                await context.Error.WriteLineAsync($"清单写的程序集 {assembly} 不在主题目录里（先构建主题项目，把程序集放到这个相对路径）");
                return CliApp.Failed;
            }

            if (Path.GetDirectoryName(target) is { } parent)
            {
                Directory.CreateDirectory(parent);
            }

            await using (var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var prefix = asNupkg ? "" : manifest.Id + "/";
                if (asNupkg)
                {
                    await WriteNupkgPartsAsync(zip, manifest, version, files, cancellationToken);
                }

                foreach (var relative in files)
                {
                    zip.CreateEntryFromFile(Path.Combine(root, relative), prefix + relative, CompressionLevel.Optimal);
                }
            }

            var length = new FileInfo(target).Length;
            string hash;
            await using (var content = File.OpenRead(target))
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
            }

            await context.Output.WriteLineAsync($"已打包主题 {manifest.Name}（{manifest.Id} {version}）→ {target}：{files.Count} 个文件，{length.ToString("N0", CultureInfo.InvariantCulture)} 字节");
            await context.Output.WriteLineAsync($"  SHA-256 {hash}");
            await context.Output.WriteLineAsync(asNupkg ? $"  nupkg：packageType {PackageType}、标签 {PackagePipeline.ThemeTag}，可推到主题源后用 theme install {manifest.Id} 安装" : "  zip：可在后台「上传主题」或用 theme install 安装");
            return CliApp.Ok;
        });
        return command;
    }

    /// <summary>主题目录里要打进包的文件（相对路径，<c>/</c> 分隔，按序）：跳过点开头的文件与目录（<c>.git</c>、暂存目录）、安装元数据（<c>install.json</c>、<c>package.nupkg</c>）与输出文件本身。</summary>
    private static List<string> CollectFiles(string root, string target)
    {
        var files = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Split('/').Any(static segment => segment.StartsWith('.') || segment == "__MACOSX"))
            {
                continue;
            }

            if (relative is PackagePipeline.MetadataFileName or PackagePipeline.PackageCopyFileName or "port-report.json" or "styles/source-map.txt")
            {
                continue;
            }

            files.Add(relative);
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>nupkg 的 nuspec 与 OPC 部件（<c>[Content_Types].xml</c>、<c>_rels/.rels</c>，同 <c>dotnet pack</c>；安装器解包时跳过它们）。</summary>
    private static async Task WriteNupkgPartsAsync(ZipArchive zip, ThemeManifest manifest, string version, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        XNamespace nuspecNs = "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd";
        var metadata = new XElement(
            nuspecNs + "metadata",
            new XElement(nuspecNs + "id", manifest.Id),
            new XElement(nuspecNs + "version", version),
            new XElement(nuspecNs + "title", manifest.Name),
            new XElement(nuspecNs + "authors", string.IsNullOrWhiteSpace(manifest.Author) ? manifest.Id : manifest.Author),
            new XElement(nuspecNs + "description", string.IsNullOrWhiteSpace(manifest.Description) ? manifest.Name : manifest.Description),
            new XElement(nuspecNs + "tags", PackagePipeline.ThemeTag),
            new XElement(nuspecNs + "packageTypes", new XElement(nuspecNs + "packageType", new XAttribute("name", PackageType))));
        var nuspecName = manifest.Id + ".nuspec";
        await WriteXmlAsync(zip, nuspecName, new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement(nuspecNs + "package", metadata)), cancellationToken);

        XNamespace typesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        var types = new XElement(
            typesNs + "Types",
            new XElement(typesNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(typesNs + "Default", new XAttribute("Extension", "nuspec"), new XAttribute("ContentType", "application/octet")));
        foreach (var extension in files.Select(static f => Path.GetExtension(f).TrimStart('.')).Where(static e => e.Length > 0 && !e.Equals("rels", StringComparison.OrdinalIgnoreCase) && !e.Equals("nuspec", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            types.Add(new XElement(typesNs + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", "application/octet")));
        }

        foreach (var bare in files.Where(static f => Path.GetExtension(f).Length == 0))
        {
            types.Add(new XElement(typesNs + "Override", new XAttribute("PartName", "/" + bare), new XAttribute("ContentType", "application/octet")));
        }

        await WriteXmlAsync(zip, "[Content_Types].xml", new XDocument(new XDeclaration("1.0", "utf-8", null), types), cancellationToken);

        XNamespace relsNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        var relationshipId = "R" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.Id + "@" + version)))[..16];
        var rels = new XElement(
            relsNs + "Relationships",
            new XElement(relsNs + "Relationship", new XAttribute("Type", "http://schemas.microsoft.com/packaging/2010/07/manifest"), new XAttribute("Target", "/" + nuspecName), new XAttribute("Id", relationshipId)));
        await WriteXmlAsync(zip, "_rels/.rels", new XDocument(new XDeclaration("1.0", "utf-8", null), rels), cancellationToken);
    }

    private static async Task WriteXmlAsync(ZipArchive zip, string name, XDocument document, CancellationToken cancellationToken)
    {
        await using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        await document.SaveAsync(stream, SaveOptions.None, cancellationToken);
    }

    /// <summary>安装或更新的结果：成功写 WordPress 的那句提示、目录、哈希、签名、警告与 Shell 变化；失败写原因到标准错误。</summary>
    /// <returns>是否成功。</returns>
    private static async Task<bool> ReportAsync(CliRuntime runtime, ThemeInstallResult result, string failure)
    {
        if (!result.Succeeded)
        {
            await runtime.Error.WriteLineAsync(result.Id is { } failedId ? $"{failure}（{failedId}）" : failure);
            await WriteFindingsAsync(runtime.Error, result.Findings);
            if (result.Shell is { } failedShell)
            {
                await WriteShellAsync(runtime.Error, failedShell);
            }

            return false;
        }

        var headline = result.Outcome switch
        {
            ThemeInstallOutcome.Updated => "主题升级成功。",
            ThemeInstallOutcome.Downgraded => "主题降级成功。",
            _ => "主题安装成功。",
        };
        var source = runtime.Services.GetRequiredService<IThemeInstaller>().Installed().FirstOrDefault(i => i.Id == result.Id)?.Source;
        var from = result.Outcome is ThemeInstallOutcome.Updated or ThemeInstallOutcome.Downgraded && result.Current is { } current ? $"（原为 {current.Version}）" : "";
        await runtime.Output.WriteLineAsync(headline);
        await runtime.Output.WriteLineAsync($"{result.Id} {result.Version!.ToNormalizedString()}{from} → {result.Directory}{(source is null ? "" : $"，来源 {source}")}");
        await runtime.Output.WriteLineAsync($"  SHA-256 {result.Sha256}");
        if (result.Signature is { } signature)
        {
            var trusted = signature.Trusted ? "受信任" : "不在受信任发布者列表";
            var chain = signature.ChainValid ? "证书链通过" : "证书链未通过";
            await runtime.Output.WriteLineAsync($"  签名 {signature.Subject}（{signature.Fingerprint}）：{trusted}，{chain}");
        }

        await WriteFindingsAsync(runtime.Output, result.Findings);
        if (result.Shell is { } shell)
        {
            await WriteShellAsync(runtime.Output, shell);
        }

        return true;
    }

    /// <summary>同 ID 已装：WordPress 覆盖页的比较表（已安装 / 主题已上传），能替换时提示 --replace，不能时列出原因。</summary>
    private static async Task WriteExistsAsync(TextWriter writer, ThemeInstallResult result)
    {
        await writer.WriteLineAsync("该主题已安装。");
        if (result.Current is { } current && result.Uploaded is { } uploaded)
        {
            await writer.WriteLineAsync("  （已安装 → 主题已上传）");
            await Row("主题名称", current.Name, uploaded.Name);
            await Row("版本", current.Version, uploaded.Version);
            await Row("作者", current.Author, uploaded.Author);
            await Row("所需的 NetPress 版本", current.RequiresNetPress, uploaded.RequiresNetPress);
            await Row("父主题", current.Parent, uploaded.Parent);
            await Row("所需插件", Plugins(current), Plugins(uploaded));
            await Row("程序集", current.HasAssembly ? "有" : "无", uploaded.HasAssembly ? "有" : "无");
        }

        foreach (var warning in result.Findings.Where(static f => f.Severity == PluginAuditSeverity.Warning))
        {
            await writer.WriteLineAsync($"  [警告] {warning.Code}: {warning.Message}");
        }

        if (result.CanReplace)
        {
            await writer.WriteLineAsync("加 --replace 使用上传的版本替换已安装版本。");
            return;
        }

        await writer.WriteLineAsync("主题无法更新，原因如下：");
        foreach (var error in result.Errors.Where(static f => f.Code != "exists"))
        {
            await writer.WriteLineAsync($"  [错误] {error.Code}: {error.Message}");
        }

        Task Row(string label, string? installed, string? incoming) =>
            writer.WriteLineAsync($"  {label}：{Value(installed)} → {Value(incoming)}{(string.Equals(installed, incoming, StringComparison.Ordinal) ? "" : "（不同）")}");

        static string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

        static string? Plugins(ThemePackageHeader header) =>
            header.RequiresPlugins.Count == 0 ? null : string.Join("、", header.RequiresPlugins.OrderBy(static p => p.Key, StringComparer.Ordinal).Select(static p => $"{p.Key} {p.Value}"));
    }

    private static async Task WriteShellAsync(TextWriter writer, ShellChangeResult shell)
    {
        var line = shell.Kind switch
        {
            ShellChangeKind.Applied => $"  站点：已按新版本重建 Shell，描述版本 {shell.Version}；运行中的宿主会在轮询间隔内跟着重建。",
            ShellChangeKind.Conflict => $"  站点：描述刚被别的进程改过（{shell.Message}），本进程已换回库里的描述。",
            ShellChangeKind.BuildFailed => $"  站点：Shell 构建失败（步骤 {shell.Step}，插件 {shell.PluginId ?? "-"}）：{shell.Message}",
            ShellChangeKind.Unmet => $"  站点：主题的要求没有满足：{shell.Message}",
            _ => $"  站点：{shell.Kind}（描述版本 {shell.Version}）{shell.Message}",
        };
        await writer.WriteLineAsync(line);
        if (shell.AutoEnabled.Count > 0)
        {
            await writer.WriteLineAsync($"  一并启用了主题要的插件：{string.Join("、", shell.AutoEnabled.Select(static p => p.Id))}");
        }

        foreach (var missing in shell.Missing)
        {
            await writer.WriteLineAsync($"  [{missing.Code}] {missing.Message}");
        }
    }

    private static async Task WriteFindingsAsync(TextWriter writer, IEnumerable<PluginAuditFinding> findings)
    {
        foreach (var finding in findings)
        {
            var label = finding.Severity switch
            {
                PluginAuditSeverity.Error => "错误",
                PluginAuditSeverity.Warning => "警告",
                _ => "提示",
            };
            await writer.WriteLineAsync($"  [{label}] {finding.Code}: {finding.Message}");
        }
    }
}
