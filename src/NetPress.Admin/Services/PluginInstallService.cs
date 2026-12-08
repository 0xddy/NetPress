using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Http;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.UI;
using NuGet.Versioning;

namespace NetPress.Admin.Services;

/// <summary>浏览卡片对应的本地安装与启用状态。</summary>
/// <param name="HasLocal">本地已存在（已安装包或随附/开发副本）。</param>
/// <param name="Enabled">当前站点已启用。</param>
/// <param name="Origin">本地来源；未在本地目录时为 <see langword="null"/>。</param>
/// <param name="LocalVersion">本地版本；不存在时为 <see langword="null"/>。</param>
/// <param name="HasUpdate">已启用且候选版本或已检出更新高于当前运行版本。</param>
public sealed record PluginCardLocalState(
    bool HasLocal,
    bool Enabled,
    PluginOrigin? Origin,
    string? LocalVersion,
    bool HasUpdate);

/// <summary>「添加插件」页（35 P20）三种装法（从插件源、上传、从地址）共用的一套选项：版本、装完启用、查漏洞库、强制、期望哈希。</summary>
public sealed class PluginInstallInput
{
    /// <summary>包 ID（= 插件 ID）；上传与从地址安装时为空。</summary>
    public string Id { get; set; } = "";

    /// <summary>从地址安装时包文件的地址；别的装法为空。</summary>
    public string Url { get; set; } = "";

    /// <summary>版本；空为最新稳定版。</summary>
    public string Version { get; set; } = "";

    /// <summary>只在这个插件源里找；空为全部源。</summary>
    public string Source { get; set; } = "";

    /// <summary>期望的包 SHA-256；空为不比对。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>装完启用。</summary>
    public bool Enable { get; set; } = true;

    /// <summary>查漏洞库。</summary>
    public bool Audit { get; set; } = true;

    /// <summary>越过审计里的错误。</summary>
    public bool Force { get; set; }
}

/// <summary>一次安装的结果（35 P20「结果」）。</summary>
public sealed class PluginInstallOutcome
{
    /// <summary>包已落盘。</summary>
    public bool Succeeded { get; init; }

    /// <summary>这次提交的选项（失败后重试要原样带回去）。</summary>
    public PluginInstallInput Input { get; init; } = new();

    /// <summary>插件 ID。</summary>
    public string? Id { get; init; }

    /// <summary>版本。</summary>
    public string? Version { get; init; }

    /// <summary>包文件的 SHA-256。</summary>
    public string? Sha256 { get; init; }

    /// <summary>签名信息；未签名为 <see langword="null"/>。</summary>
    public PluginSignatureInfo? Signature { get; init; }

    /// <summary>审计发现（成功时也可能有警告）。</summary>
    public IReadOnlyList<PluginAuditFinding> Findings { get; init; } = [];

    /// <summary>覆盖了同 ID 已安装的插件。</summary>
    public bool Replaced { get; init; }

    /// <summary>不可变部署模式：没有安装，页面出 403。</summary>
    public bool Immutable { get; init; }

    /// <summary>一句话的失败原因（没选文件、源里没有这个包）；有它就不列发现表。</summary>
    public string? Error { get; init; }

    /// <summary>失败时的规范错误码（如 <c>runtime-install-disabled</c>、<c>install-directory</c>、<c>source</c>）；成功或无错误码时为 <see langword="null"/>。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>错误都能越过：页面给「勾选强制后重试」。</summary>
    public bool CanForce { get; init; }

    /// <summary>装完启用的结果；没勾启用或没装上为 <see langword="null"/>。</summary>
    public ShellChangeResult? Enabled { get; init; }
}

/// <summary>
/// 「添加插件」页（35 P20）的后台逻辑：在插件源里搜包、上传、按 ID 或从地址安装、把 <see cref="PluginInstallResult"/>
/// 整理成页面要展示的东西；勾了「装完启用」就接着调 <see cref="ShellChanges.EnablePluginAsync"/> 重建站点运行时。
/// 判定与 <c>POST /admin/plugins/install</c>、<c>install-from-source</c>、<c>install-from-url</c> 一致。装上了写一条审计（<see cref="AdminAuditTrail"/>，审计模块没启用就跳过）。
/// </summary>
public sealed class PluginInstallService(
    IPluginInstaller installer,
    IPluginCatalog catalog,
    IPluginUpdater updater,
    IOptions<PluginOptions> options,
    ShellChanges changes,
    AdminContext admin,
    AdminAuditTrail audit,
    IStringLocalizer translator)
{
    /// <summary>审计里能被「强制」越过的发现代码；签名、哈希、包身份不匹配与包结构类不在其中。</summary>
    private static readonly HashSet<string> Forceable = new(StringComparer.Ordinal)
    {
        "host-version", "dependency-missing", "dependency-version", "conflict", "sdk-version", "vulnerability",
    };

    /// <summary>源里没这个包、没配源、地址不合法、内网地址被拒、下载失败这类「不是审计发现」的代码。</summary>
    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal) { "not-found", "source", "install-directory", "url", "private-address", "download" };

    /// <summary>不可变部署模式：不能在运行期安装插件。</summary>
    public bool Immutable => !options.Value.AllowRuntimeInstall;

    /// <summary>存在生效的插件源（含默认官方应用市场源）。</summary>
    public bool HasSources => options.Value.ResolveEffectiveSources().Count > 0;

    /// <summary>是否存在支持无关键词默认浏览的应用市场源。</summary>
    /// <param name="source">可选源名；空为全部生效源。</param>
    /// <returns>存在可浏览源时为 <see langword="true"/>。</returns>
    public bool HasBrowseableSources(string? source = null) => installer.HasBrowseableSources(Trimmed(source ?? ""));

    /// <summary>指定源是否为应用市场源。</summary>
    /// <param name="source">源名。</param>
    /// <returns>是市场源返回 <see langword="true"/>。</returns>
    public bool IsMarketplaceSource(string? source) =>
        !string.IsNullOrWhiteSpace(source)
        && options.Value.ResolveEffectiveSources().Any(s => string.Equals(s.Name, source, StringComparison.Ordinal) && s.IsMarketplace);

    /// <summary>源下拉的选项：「全部源」加每个生效源。</summary>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> Sources() =>
        [new NpOption("", translator["PluginInstall.AllSources"].Value), .. options.Value.ResolveEffectiveSources().Select(static s => new NpOption(s.Name, s.Name))];

    /// <summary>获取市场源声明的分类清单。</summary>
    /// <param name="source">源名；空为全部生效市场源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类列表。</returns>
    public Task<IReadOnlyList<MarketplaceCategoryInfo>> GetCategoriesAsync(string? source, CancellationToken cancellationToken) =>
        HasSources ? installer.GetCategoriesAsync(Trimmed(source ?? ""), cancellationToken) : Task.FromResult<IReadOnlyList<MarketplaceCategoryInfo>>([]);

    /// <summary>获取单个插件在指定市场源中的完整详情。</summary>
    /// <param name="source">市场源名称。</param>
    /// <param name="id">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>市场详情；不存在或非市场源返回 <see langword="null"/>。</returns>
    public Task<MarketplacePluginDetail?> GetMarketplaceDetailAsync(string source, string id, CancellationToken cancellationToken) =>
        installer.GetMarketplaceDetailAsync(source, id, cancellationToken);

    /// <summary>在插件源里搜索；给了源名先按源过滤再发网络请求。</summary>
    /// <param name="query">关键词。</param>
    /// <param name="source">源名；空为全部。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表。</returns>
    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, string? source, CancellationToken cancellationToken) =>
        SearchAsync(query, source, category: null, cancellationToken);

    /// <summary>在插件源里按源与分类搜索或浏览。</summary>
    /// <param name="query">关键词（市场源允许空串）。</param>
    /// <param name="source">源名；空为全部生效源。</param>
    /// <param name="category">分类标识；空为全部分类。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表。</returns>
    public async Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, string? source, string? category, CancellationToken cancellationToken)
    {
        if (!HasSources)
        {
            return [];
        }

        return await installer.SearchAsync(query ?? "", 24, Trimmed(source ?? ""), Trimmed(category ?? ""), cancellationToken);
    }

    /// <summary>已安装的某个包的版本；没装为 <see langword="null"/>。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>版本。</returns>
    public string? InstalledVersion(string id) =>
        installer.Installed().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))?.Version;

    /// <summary>这个插件已经启用了。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>启用了为 <see langword="true"/>。</returns>
    public bool IsEnabled(string id) => admin.Descriptor.Plugins.Any(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>综合已安装包、随附插件与当前站点描述判断浏览卡片对应的本地状态，避免已启用的随附插件显示「立即安装」绕过更新器。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="candidateVersion">源上候选版本号。</param>
    /// <returns>本地状态。</returns>
    public PluginCardLocalState DescribeLocalState(string id, string? candidateVersion)
    {
        var enabledRef = admin.Descriptor.Plugins.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
        var candidates = catalog.Find(id);
        var installed = installer.Installed().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

        if (enabledRef.Id is not null)
        {
            var matched = candidates.FirstOrDefault(c => c.Version == enabledRef.Version) ?? (candidates.Count > 0 ? candidates[0] : null);
            var hasUpdate = updater.Available.Any(u => string.Equals(u.Id, id, StringComparison.Ordinal))
                || (candidateVersion is { Length: > 0 }
                    && SemanticVersion.TryParse(candidateVersion, out var candidate)
                    && candidate > enabledRef.Version);
            return new PluginCardLocalState(
                HasLocal: true,
                Enabled: true,
                Origin: matched?.Origin ?? (installed is not null ? PluginOrigin.Installed : null),
                LocalVersion: enabledRef.Version.ToNormalizedString(),
                HasUpdate: hasUpdate);
        }

        if (installed is not null)
        {
            return new PluginCardLocalState(true, false, PluginOrigin.Installed, installed.Version, false);
        }

        if (candidates.Count > 0)
        {
            return new PluginCardLocalState(true, false, candidates[0].Origin, candidates[0].Version.ToNormalizedString(), false);
        }

        return new PluginCardLocalState(false, false, null, null, false);
    }

    /// <summary>清洗外部展示链接：仅放行不含用户信息的 <c>http://</c> / <c>https://</c> 绝对地址。</summary>
    /// <param name="value">原始地址。</param>
    /// <returns>安全地址；非法为 <see langword="null"/>。</returns>
    public static string? SafeExternalUrl(string? value)
    {
        var safe = UrlSafety.TrySafeLink(value, allowRelative: false, allowMailtoTel: false);
        return safe is not null && Uri.TryCreate(safe, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo) ? safe : null;
    }

    /// <summary>从表单读一套选项（复选框没勾就不提交，所以缺省是关）。</summary>
    /// <param name="form">表单。</param>
    /// <returns>选项。</returns>
    public static PluginInstallInput Read(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return new PluginInstallInput
        {
            Id = Value(form, "id"),
            Url = Value(form, "url").Trim(),
            Version = Value(form, "version"),
            Source = Value(form, "source"),
            Sha256 = Value(form, "sha256"),
            Enable = Flag(form, "enable"),
            Audit = Flag(form, "audit"),
            Force = Flag(form, "force"),
        };
    }

    /// <summary>从插件源按 ID 安装。</summary>
    /// <param name="input">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<PluginInstallOutcome> InstallFromSourceAsync(PluginInstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Immutable)
        {
            return Blocked(input);
        }

        if (input.Id.Length == 0)
        {
            return new PluginInstallOutcome { Input = input, Error = translator["PluginInstall.APackageIDIsRequired"].Value };
        }

        var result = await installer.InstallAsync(input.Id, Trimmed(input.Version), Options(input), cancellationToken);
        return await CompleteAsync(result, input, Trimmed(input.Source), cancellationToken);
    }

    /// <summary>从地址安装（地址指向一个 .nupkg 静态文件）。</summary>
    /// <param name="input">选项（<see cref="PluginInstallInput.Url"/> 必填）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<PluginInstallOutcome> InstallFromUrlAsync(PluginInstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Immutable)
        {
            return Blocked(input);
        }

        if (input.Url.Length == 0)
        {
            return new PluginInstallOutcome { Input = input, Error = translator["PluginInstall.EnterTheURLOfTheNupkgPluginPackage"].Value };
        }

        if (!Uri.TryCreate(input.Url, UriKind.Absolute, out var url))
        {
            return new PluginInstallOutcome { Input = input, Error = translator["PluginInstall.TheURLIsNotValidOnlyFullURLsStartingWith"].Value };
        }

        var result = await installer.InstallFromUrlAsync(url, Options(input), cancellationToken);
        return await CompleteAsync(result, input, PackagePipeline.UrlSource(url), cancellationToken);
    }

    /// <summary>安装一个上传的包。</summary>
    /// <param name="package">nupkg 内容。</param>
    /// <param name="input">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<PluginInstallOutcome> InstallUploadAsync(IFormFile? package, PluginInstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Immutable)
        {
            return Blocked(input);
        }

        if (package is null || package.Length == 0)
        {
            return new PluginInstallOutcome { Input = input, Error = translator["PluginInstall.SelectANupkgFile"].Value };
        }

        await using var stream = package.OpenReadStream();
        var result = await installer.InstallAsync(stream, Options(input), cancellationToken);
        return await CompleteAsync(result, input, PackagePipeline.UploadSource, cancellationToken);
    }

    /// <summary>发现的级别文字。</summary>
    /// <param name="finding">发现。</param>
    /// <returns>文字。</returns>
    public static string LevelLabel(PluginAuditFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return finding.Severity switch
        {
            PluginAuditSeverity.Error => I18n.Mark("Fileeditor.Errors"),
            PluginAuditSeverity.Warning => I18n.Mark("Fileeditor.Warning"),
            _ => I18n.Mark("PluginInstall.Tip"),
        };
    }

    /// <summary>发现的级别色调。</summary>
    /// <param name="finding">发现。</param>
    /// <returns>色调。</returns>
    public static NpTone LevelTone(PluginAuditFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return finding.Severity switch
        {
            PluginAuditSeverity.Error => NpTone.Danger,
            PluginAuditSeverity.Warning => NpTone.Warning,
            _ => NpTone.Neutral,
        };
    }

    /// <summary>这条发现能不能被「强制」越过（页面「能否强制」一列）。</summary>
    /// <param name="finding">发现。</param>
    /// <returns>文字。</returns>
    public static string ForceLabel(PluginAuditFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.Severity != PluginAuditSeverity.Error)
        {
            return I18n.Mark("PluginInstall.DoesNotBlockInstallation");
        }

        return Forceable.Contains(finding.Code) ? I18n.Mark("PluginInstall.CanBeForced") : I18n.Mark("PluginInstall.CannotBeForced");
    }

    private static PluginInstallOptions Options(PluginInstallInput input) => new()
    {
        ExpectedSha256 = Trimmed(input.Sha256),
        Force = input.Force,
        Audit = input.Audit,
        Source = Trimmed(input.Source),
    };

    /// <summary>结果整理成页面要的东西；<paramref name="source"/> 记进审计（<c>upload</c>、源名或地址；依次试全部源为 <see langword="null"/>）。</summary>
    private async Task<PluginInstallOutcome> CompleteAsync(PluginInstallResult result, PluginInstallInput input, string? source, CancellationToken cancellationToken)
    {
        if (!result.Succeeded)
        {
            if (result.Findings.Any(static f => string.Equals(f.Code, "runtime-install-disabled", StringComparison.Ordinal)))
            {
                return Blocked(input);
            }

            var errors = result.Errors.ToList();
            var plain = errors.FirstOrDefault(static f => Plain.Contains(f.Code));
            return new PluginInstallOutcome
            {
                Input = input,
                Id = result.Id,
                Version = result.Version?.ToNormalizedString(),
                Sha256 = result.Sha256,
                Signature = result.Signature,
                Findings = plain is null ? result.Findings : [],
                Error = plain?.Message is { } message ? translator["MediaAction.Label", message].Value : null,
                ErrorCode = plain?.Code ?? errors.LastOrDefault()?.Code,
                CanForce = !input.Force && errors.Count > 0 && errors.TrueForAll(static f => Forceable.Contains(f.Code)),
            };
        }

        if (result.Id is { Length: > 0 } installedId)
        {
            // 操作已经做完：记录不跟着请求取消
            await audit.WriteAsync(PluginAudit.Installed(installedId, result.Version?.ToNormalizedString(), source, result.Sha256), CancellationToken.None);
        }

        var enabled = result.Switched ?? (input.Enable && result.Id is { Length: > 0 } id ? await changes.EnablePluginAsync(id, cancellationToken) : null);
        return new PluginInstallOutcome
        {
            Succeeded = true,
            Input = input,
            Id = result.Id,
            Version = result.Version?.ToNormalizedString(),
            Sha256 = result.Sha256,
            Signature = result.Signature,
            Findings = result.Findings,
            Replaced = result.Replaced,
            Enabled = enabled,
        };
    }

    private static PluginInstallOutcome Blocked(PluginInstallInput input) => new() { Input = input, Immutable = true, ErrorCode = "runtime-install-disabled" };

    private static string Value(IFormCollection form, string name) => form[name].ToString() ?? "";

    private static bool Flag(IFormCollection form, string name) => form[name].Count > 0;

    private static string? Trimmed(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}
