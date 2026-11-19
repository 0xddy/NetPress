using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.UI;

namespace NetPress.Admin.Services;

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
public sealed class PluginInstallService(IPluginInstaller installer, IOptions<PluginOptions> options, ShellChanges changes, AdminContext admin, AdminAuditTrail audit, IStringLocalizer translator)
{
    /// <summary>审计里能被「强制」越过的发现代码；签名、哈希与包结构类不在其中。</summary>
    private static readonly HashSet<string> Forceable = new(StringComparer.Ordinal)
    {
        "host-version", "dependency-missing", "dependency-version", "conflict", "sdk-version", "vulnerability",
    };

    /// <summary>源里没这个包、没配源、地址不合法、内网地址被拒、下载失败这类「不是审计发现」的代码。</summary>
    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal) { "not-found", "source", "install-directory", "url", "private-address", "download" };

    /// <summary>不可变部署模式：不能在运行期安装插件。</summary>
    public bool Immutable => !options.Value.AllowRuntimeInstall;

    /// <summary>配置了插件源。</summary>
    public bool HasSources => options.Value.Sources.Count > 0;

    /// <summary>源下拉的选项：「全部源」加每个源。</summary>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> Sources() =>
        [new NpOption("", translator["PluginInstall.AllSources"].Value), .. options.Value.Sources.Select(static s => new NpOption(s.Name, s.Name))];

    /// <summary>在插件源里搜索；给了源名只留这个源的结果。</summary>
    /// <param name="query">关键词。</param>
    /// <param name="source">源名；空为全部。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表。</returns>
    public async Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, string? source, CancellationToken cancellationToken)
    {
        if (!HasSources)
        {
            return [];
        }

        var packages = await installer.SearchAsync(query ?? "", 24, cancellationToken);
        return source is { Length: > 0 }
            ? [.. packages.Where(p => string.Equals(p.Source, source, StringComparison.Ordinal))]
            : packages;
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

    private static PluginInstallOutcome Blocked(PluginInstallInput input) => new() { Input = input, Immutable = true };

    private static string Value(IFormCollection form, string name) => form[name].ToString() ?? "";

    private static bool Flag(IFormCollection form, string name) => form[name].Count > 0;

    private static string? Trimmed(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}
