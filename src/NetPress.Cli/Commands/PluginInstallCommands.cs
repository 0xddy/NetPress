using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NuGet.Versioning;

namespace NetPress.Cli.Commands;

/// <summary>
/// <c>netpress plugin install / uninstall / search / installed / sources</c>：插件包管理，走内核的 <see cref="IPluginInstaller"/>
/// （哈希与签名、清单与布局、审计，再解包到 <c>{Plugins:InstallDirectory}/{id}/{version}/</c>）。
/// <c>install</c> 的参数可以是本地 nupkg、<c>http://</c> / <c>https://</c> 开头的包地址（从地址安装，见 <see cref="IsUrlTarget"/>），或插件源里的包 ID。
/// 同 ID 的安装会替换已有包，已启用的插件随安装切换。新装或已停用时使用 <c>plugin enable</c> 或 <c>install --enable</c> 启用。
/// </summary>
internal static class PluginInstallCommands
{
    /// <summary>包参数是不是地址（<c>http://</c> 或 <c>https://</c> 开头，大小写不限）：是就从地址安装（<c>theme install</c> 也用）。</summary>
    /// <param name="target">命令行上的包参数。</param>
    /// <returns>是地址为 <see langword="true"/>。</returns>
    public static bool IsUrlTarget(string target) =>
        target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public static Command Install(CommandContext context)
    {
        var package = new Argument<string>("package") { Description = "包文件路径（.nupkg）、包文件的地址（http:// 或 https:// 开头，从地址安装），或插件源里的包 ID" };
        var version = new Option<string?>("--version") { Description = "版本（按包 ID 从插件源安装时用）；缺省为最新稳定版" };
        var source = new Option<string?>("--source") { Description = "只用这个插件源（Plugins:Sources 里的名字）" };
        var sha256 = new Option<string?>("--sha256") { Description = "期望的包文件 SHA-256（十六进制）；给了就比对，不一致不装" };
        var force = new Option<bool>("--force") { Description = "越过审计里的错误（宿主版本、依赖、冲突、漏洞）继续安装；签名与哈希的错误不能越过" };
        var enable = new Option<bool>("--enable") { Description = "安装后立即启用刚装的这个版本" };
        var noAudit = new Option<bool>("--no-audit") { Description = "跳过插件源的漏洞库检查" };

        var command = new Command("install", "安装或覆盖插件包（本地 nupkg、nupkg 的地址或插件源里的包 ID）");
        command.Arguments.Add(package);
        command.Options.Add(version);
        command.Options.Add(source);
        command.Options.Add(sha256);
        command.Options.Add(force);
        command.Options.Add(enable);
        command.Options.Add(noAudit);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var target = parse.GetValue(package)!;
            Uri? url = null;
            if (IsUrlTarget(target) && !Uri.TryCreate(target, UriKind.Absolute, out url))
            {
                await context.Error.WriteLineAsync($"地址 {target} 不合法：要是 http:// 或 https:// 开头的完整地址");
                return CliApp.Failed;
            }

            var file = url is null && File.Exists(target);
            if (url is null && !file && target.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
            {
                await context.Error.WriteLineAsync($"包文件 {target} 不存在");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IPluginInstaller>();
            var options = new PluginInstallOptions
            {
                ExpectedSha256 = parse.GetValue(sha256),
                Force = parse.GetValue(force),
                Audit = !parse.GetValue(noAudit),
                Source = parse.GetValue(source),
            };

            PluginInstallResult result;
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
                result = await installer.InstallAsync(target, parse.GetValue(version), options, cancellationToken);
            }

            if (!result.Succeeded)
            {
                var what = url is not null ? PackagePipeline.UrlSource(url) : target;
                await runtime.Error.WriteLineAsync(result.Id is { } failedId ? $"安装 {failedId} 失败：" : $"安装 {what} 失败：");
                await WriteFindingsAsync(runtime.Error, result.Findings);
                return CliApp.Failed;
            }

            var replaced = result.Replaced ? "（覆盖了已有插件）" : "";
            await runtime.Output.WriteLineAsync($"已安装 {result.Id} {result.Version!.ToNormalizedString()} → {result.Directory}{replaced}");
            await runtime.Output.WriteLineAsync($"  SHA-256 {result.Sha256}");
            if (result.Signature is { } signature)
            {
                var trusted = signature.Trusted ? "受信任" : "不在受信任发布者列表";
                var chain = signature.ChainValid ? "证书链通过" : "证书链未通过";
                var timestamp = signature.Timestamp is { } at ? $"，时间戳 {at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}Z" : "";
                await runtime.Output.WriteLineAsync($"  签名 {signature.Subject}（{signature.Fingerprint}）：{trusted}，{chain}{timestamp}");
            }

            await WriteFindingsAsync(runtime.Output, result.Findings);
            if (result.Switched is not null)
            {
                await runtime.Output.WriteLineAsync($"插件 {result.Id} 已切换到 {result.Version.ToNormalizedString()}，继续保持启用。");
                return CliApp.Ok;
            }

            if (!parse.GetValue(enable))
            {
                await runtime.Output.WriteLineAsync($"尚未启用；用 plugin enable {result.Id} 启用。");
                return CliApp.Ok;
            }

            return await PluginCommands.EnableAsync(runtime, result.Id!, result.Version, cancellationToken);
        });
        return command;
    }

    public static Command Uninstall(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var version = new Option<string?>("--version") { Description = "只删这个版本；缺省删全部版本" };
        var deleteData = new Option<bool>("--delete-data") { Description = "同时删除插件的文档存储、设置与激活状态（插件自己的表由它的卸载回调删）" };

        var command = new Command("uninstall", "删除已安装的插件包（已启用的要先停用）");
        command.Arguments.Add(id);
        command.Options.Add(version);
        command.Options.Add(deleteData);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var pluginId = parse.GetValue(id)!;
            SemanticVersion? wanted = null;
            if (parse.GetValue(version) is { Length: > 0 } text && !SemanticVersion.TryParse(text, out wanted))
            {
                await context.Error.WriteLineAsync($"版本 {text} 不是合法的语义化版本");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IPluginInstaller>();
            var erase = parse.GetValue(deleteData);
            _ = await runtime.EnsureShellAsync(cancellationToken);   // 卸载回调要在当前 Shell 的作用域里跑；deleteData=true 且未就绪时由卸载器统一校验并返回 not-ready

            var result = await installer.UninstallAsync(pluginId, wanted, erase, cancellationToken);
            if (!result.Succeeded)
            {
                var message = result.Message ?? $"没有删除 {pluginId}";
                if (result.Code == "enabled")
                {
                    message += $"：plugin disable {pluginId}";
                }

                await runtime.Error.WriteLineAsync(message);
                return CliApp.Failed;
            }

            if (result.Warning is { Length: > 0 } warning)
            {
                await runtime.Error.WriteLineAsync($"警告：{warning}");
            }

            await runtime.Output.WriteLineAsync($"已删除插件包 {pluginId} {wanted?.ToNormalizedString() ?? "的全部版本"}{(erase ? "，数据已删除" : "")}。");
            return CliApp.Ok;
        });
        return command;
    }

    public static Command Search(CommandContext context)
    {
        var query = new Argument<string>("query") { Description = "关键词（市场源可省略以浏览目录）", DefaultValueFactory = static _ => "" };
        var take = new Option<int>("--take") { Description = "最多几条", DefaultValueFactory = static _ => 20 };
        var source = new Option<string?>("--source") { Description = "只查指定插件源" };
        var category = new Option<string?>("--category") { Description = "按分类筛选" };

        var command = new Command("search", "在配置的插件源里搜索或浏览包");
        command.Arguments.Add(query);
        command.Options.Add(take);
        command.Options.Add(source);
        command.Options.Add(category);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IPluginInstaller>();
            var packages = await installer.SearchAsync(
                parse.GetValue(query) ?? "",
                parse.GetValue(take),
                parse.GetValue(source),
                parse.GetValue(category),
                cancellationToken);
            if (packages.Count == 0)
            {
                await runtime.Output.WriteLineAsync("没有找到");
                return CliApp.Ok;
            }

            await runtime.Output.WriteLineAsync($"找到 {packages.Count} 个包：");
            foreach (var found in packages)
            {
                await runtime.Output.WriteLineAsync($"  {found.Id} {found.Version}  {found.Title ?? ""}  ({found.Source})");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Installed(CommandContext context)
    {
        var command = new Command("installed", "列出已安装的插件包（安装目录里的 install.json）");
        command.SetAction(async (parse, _) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var installer = runtime.Services.GetRequiredService<IPluginInstaller>();
            var packages = installer.Installed();
            var root = runtime.Services.GetRequiredService<IOptions<PluginOptions>>().Value.InstallDirectory ?? "（未配置）";
            await runtime.Output.WriteLineAsync($"已安装的插件包 {packages.Count} 个（{root}）");
            foreach (var installed in packages)
            {
                var at = installed.InstalledAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                await runtime.Output.WriteLineAsync($"  {installed.Id} {installed.Version}  安装于 {at}Z  来源 {installed.Source}  签名 {installed.Signer ?? "无"}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Sources(CommandContext context)
    {
        var command = new Command("sources", "列出配置的插件源（Plugins:Sources 与启用的官方应用市场）");
        command.SetAction(async (parse, _) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var sources = runtime.Services.GetRequiredService<IOptions<PluginOptions>>().Value.ResolveEffectiveSources();
            if (sources.Count == 0)
            {
                await runtime.Output.WriteLineAsync("没有配置插件源（Plugins:Sources）");
                return CliApp.Ok;
            }

            await runtime.Output.WriteLineAsync($"插件源 {sources.Count} 个：");
            foreach (var configured in sources)
            {
                var displayUrl = Uri.TryCreate(configured.Url, UriKind.Absolute, out var sourceUri)
                    && (sourceUri.Scheme == Uri.UriSchemeHttp || sourceUri.Scheme == Uri.UriSchemeHttps || !string.IsNullOrEmpty(sourceUri.UserInfo))
                    ? NetPress.Kernel.Packages.PackagePipeline.UrlSource(sourceUri)
                    : configured.Url;
                var suffix = configured.IsMarketplace ? "  [marketplace]" : "";
                await runtime.Output.WriteLineAsync($"  {configured.Name}  {displayUrl}{suffix}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command ClaimSource(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var source = new Option<string>("--source") { Description = "目标命名插件源名称", Required = true };

        var command = new Command("claim-source", "将历史上传或无源安装的插件包显式认领到命名插件源");
        command.Arguments.Add(id);
        command.Options.Add(source);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            var sourceName = parse.GetValue(source)!;
            var installer = runtime.Services.GetRequiredService<IPluginInstaller>();
            var result = await installer.ClaimSourceAsync(pluginId, sourceName, cancellationToken);
            if (!result.Succeeded)
            {
                await runtime.Error.WriteLineAsync(result.Message ?? $"认领插件源失败：{pluginId}");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已将插件 {pluginId} 的来源绑定到 {result.Source}。");
            return CliApp.Ok;
        });
        return command;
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
