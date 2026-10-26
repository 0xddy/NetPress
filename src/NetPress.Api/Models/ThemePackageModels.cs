using System.Text.Json.Serialization;

namespace NetPress.Api.Models;

/// <summary>主题包清单里与比较表有关的几项（WordPress 覆盖页「已安装 / 主题已上传」两列）。</summary>
/// <param name="Id">主题 ID。</param>
/// <param name="Name">主题名称。</param>
/// <param name="Version">版本。</param>
/// <param name="Author">作者。</param>
/// <param name="Parent">父主题。</param>
/// <param name="RequiresNetPress">所需的 NetPress 版本约束。</param>
/// <param name="RequiresPlugins">必需插件：ID → 版本约束。</param>
/// <param name="HasAssembly">是否带程序集。</param>
public sealed record ThemePackageHeaderResponse(
    string Id,
    string Name,
    string Version,
    string? Author,
    string? Parent,
    string? RequiresNetPress,
    IReadOnlyDictionary<string, string> RequiresPlugins,
    bool HasAssembly);

/// <summary>主题的一条要求没满足（启用主题、更新当前主题链上的主题时）。</summary>
/// <param name="Code"><c>theme-missing</c>、<c>parent-missing</c>、<c>parent-cycle</c>、<c>host-version</c>、<c>plugin-missing</c>、<c>plugin-version</c>。</param>
/// <param name="ThemeId">提出这条要求的主题（链上的哪一个）。</param>
/// <param name="Subject">缺的东西：父主题 ID、插件 ID；宿主版本为 <c>netpress</c>。</param>
/// <param name="Constraint">版本约束（有时）。</param>
/// <param name="Message">说明。</param>
public sealed record ThemeRequirementResponse(string Code, string ThemeId, string Subject, string? Constraint, string Message);

/// <summary>装包或更新牵动了站点描述时（更新的是当前主题链上的主题）的 Shell 变更结果。</summary>
/// <param name="Kind"><c>applied</c>、<c>unchanged</c>、<c>not-found</c>、<c>blocked</c>、<c>build-failed</c>、<c>conflict</c>、<c>unmet</c>。</param>
/// <param name="Version">生效（或当前）的描述版本。</param>
/// <param name="Message">说明。</param>
/// <param name="Step">构建失败在哪一步。</param>
/// <param name="PluginId">构建失败归因的插件。</param>
/// <param name="Missing">没满足的主题要求（<c>unmet</c> 时）。</param>
/// <param name="AutoEnabled">随主题一并启用的插件 ID。</param>
public sealed record ThemeShellResponse(
    string Kind,
    long Version,
    string? Message,
    string? Step,
    string? PluginId,
    IReadOnlyList<ThemeRequirementResponse> Missing,
    IReadOnlyList<string> AutoEnabled);

/// <summary>
/// 主题包安装（上传、从源装、替换暂存的包、更新）的结果：成功 201（新装）或 200（升级、降级、重装），已存在 409，审计不过与重建失败 422 都是这个体。
/// <c>Outcome</c> 是 <c>installed</c> / <c>updated</c> / <c>downgraded</c> / <c>reinstalled</c> / <c>exists</c> / <c>failed</c>；<c>Message</c> 是 WordPress 的那句提示。
/// 已存在时 <c>Uploaded</c> 与 <c>Current</c> 是比较表的两列；<c>CanReplace</c> 为真时才有 <c>PendingId</c>（<c>POST install/{pendingId}/replace</c> 替换，<c>DELETE install/{pendingId}</c> 丢弃，两小时后过期）。
/// </summary>
public sealed record ThemeInstallResponse(
    bool Succeeded,
    string Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message,
    string? Id,
    string? Version,
    string? Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PluginSignatureResponse? Signature,
    IReadOnlyList<PluginFindingResponse> Findings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThemePackageHeaderResponse? Uploaded,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThemePackageHeaderResponse? Current,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PendingId,
    bool CanReplace,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThemeShellResponse? Shell);

/// <summary>从主题源安装（包 ID 就是主题 ID）。</summary>
public sealed class ThemeSourceInstallRequest
{
    /// <summary>包 ID（= 主题 ID）。</summary>
    public string Id { get; set; } = "";

    /// <summary>版本；空为最新稳定版。</summary>
    public string? Version { get; set; }

    /// <summary>只用这个源（<c>Plugins:Sources</c> 里的名字）；空为全部源。</summary>
    public string? Source { get; set; }

    /// <summary>期望的包文件 SHA-256；给了就比对。</summary>
    public string? Sha256 { get; set; }

    /// <summary>越过审计里的错误继续安装（签名、哈希、保留 ID、已存在、带程序集但无权这几项不能越过）。</summary>
    public bool Force { get; set; }

    /// <summary>同 ID 已装时直接替换（升级或降级）；为假时 409，包暂存待确认。</summary>
    public bool Replace { get; set; }

    /// <summary>审计（宿主版本、程序集、漏洞库）。</summary>
    public bool Audit { get; set; } = true;
}

/// <summary>从地址安装主题：地址指向一个 zip 或 nupkg 静态文件，由服务器下载。</summary>
public sealed class ThemeUrlInstallRequest
{
    /// <summary>包文件的地址（http / https 的完整地址）。</summary>
    public string Url { get; set; } = "";

    /// <summary>期望的包文件 SHA-256；给了就比对。</summary>
    public string? Sha256 { get; set; }

    /// <summary>越过审计里的错误继续安装（签名、哈希、保留 ID、已存在、带程序集但无权这几项不能越过）。</summary>
    public bool Force { get; set; }

    /// <summary>同 ID 已装时直接替换（升级或降级）；为假时 409，包暂存待确认。</summary>
    public bool Replace { get; set; }

    /// <summary>审计（宿主版本、程序集、漏洞库）。</summary>
    public bool Audit { get; set; } = true;
}

/// <summary>装进安装根的主题包（每个主题一条：<c>current</c> 指着的那个版本）。</summary>
/// <param name="Id">主题 ID。</param>
/// <param name="Version">版本。</param>
/// <param name="Sha256">包的 SHA-256。</param>
/// <param name="InstalledAt">安装时间。</param>
/// <param name="Source">来源：<c>upload</c>、主题源名，或从地址安装时的地址。</param>
/// <param name="Signer">签名者（已签名的 nupkg）。</param>
/// <param name="Fingerprint">签名证书指纹。</param>
/// <param name="PackageId">NuGet 包 ID（nupkg 或从源装的；zip 上传为 <see langword="null"/>）。</param>
public sealed record InstalledThemeResponse(string Id, string Version, string Sha256, DateTimeOffset InstalledAt, string Source, string? Signer, string? Fingerprint, string? PackageId);

/// <summary>主题的可用更新（只查有来源记录的已安装主题）。</summary>
/// <param name="Available">可用更新。</param>
public sealed record ThemeUpdatesResponse(IReadOnlyList<PluginUpdateResponse> Available);
