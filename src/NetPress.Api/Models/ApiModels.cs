using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NetPress.Blocks;

namespace NetPress.Api.Models;

/// <summary>写内容的请求体：缺省的属性不改（PUT 时）或取默认（POST 时）。</summary>
public sealed class ContentWriteRequest
{
    /// <summary>标题。</summary>
    public string? Title { get; set; }

    /// <summary>slug。</summary>
    public string? Slug { get; set; }

    /// <summary>状态。</summary>
    public string? Status { get; set; }

    /// <summary>摘要。</summary>
    public string? Excerpt { get; set; }

    /// <summary>正文区块树。</summary>
    public BlockTree? Body { get; set; }

    /// <summary>纯文本正文（给没有编辑器的客户端：按段落变成段落区块）；与 <see cref="Body"/> 二选一。</summary>
    public string? Text { get; set; }

    /// <summary>字段值（对象）。</summary>
    public JsonElement? Fields { get; set; }

    /// <summary>术语：分类法 → 术语 ID 数组。</summary>
    public JsonElement? Terms { get; set; }

    /// <summary>特色图媒体 ID。</summary>
    public long? FeaturedMediaId { get; set; }

    /// <summary>作者；缺省为当前用户。</summary>
    public long? AuthorId { get; set; }

    /// <summary>父内容。</summary>
    public long? ParentId { get; set; }

    /// <summary>排序值。</summary>
    public int? SortOrder { get; set; }

    /// <summary>模板。</summary>
    public string? Template { get; set; }

    /// <summary>区域性。</summary>
    public string? Locale { get; set; }

    /// <summary>发布时间（定时发布时给将来的时间）。</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>并发版本；也可以用 <c>If-Match</c> 头。</summary>
    public int? Version { get; set; }
}

/// <summary>修订。</summary>
public sealed record RevisionResponse(long Id, long ContentId, string Kind, long? AuthorId, string Title, string? Excerpt, BlockTree Body, JsonObject Fields, DateTimeOffset CreatedAt);

/// <summary>术语。</summary>
public sealed record TermResponse(long Id, Guid Uid, string Taxonomy, string Name, string Slug, string? Description, long? ParentId, JsonObject Fields, int Count, string? Url, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version);

/// <summary>写术语的请求体。</summary>
public sealed class TermWriteRequest
{
    /// <summary>名称。</summary>
    public string? Name { get; set; }

    /// <summary>slug。</summary>
    public string? Slug { get; set; }

    /// <summary>描述。</summary>
    public string? Description { get; set; }

    /// <summary>父术语。</summary>
    public long? ParentId { get; set; }

    /// <summary>字段值。</summary>
    public JsonElement? Fields { get; set; }

    /// <summary>并发版本。</summary>
    public int? Version { get; set; }
}

/// <summary>用户。邮箱只对本人与能管理用户的人可见。</summary>
public sealed record UserResponse(long Id, string UserName, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Email, string DisplayName, string Slug, string? Bio, long? AvatarMediaId, JsonObject Fields, IReadOnlyList<string> Roles, bool IsLockedOut, string Url, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version);

/// <summary>写用户的请求体。</summary>
public sealed class UserWriteRequest
{
    /// <summary>登录名。</summary>
    public string? UserName { get; set; }

    /// <summary>邮箱。</summary>
    public string? Email { get; set; }

    /// <summary>显示名。</summary>
    public string? DisplayName { get; set; }

    /// <summary>slug。</summary>
    public string? Slug { get; set; }

    /// <summary>简介。</summary>
    public string? Bio { get; set; }

    /// <summary>头像媒体 ID。</summary>
    public long? AvatarMediaId { get; set; }

    /// <summary>字段值。</summary>
    public JsonElement? Fields { get; set; }

    /// <summary>角色（要 <c>users:promote</c>）。</summary>
    public string[]? Roles { get; set; }

    /// <summary>密码（创建时）。</summary>
    public string? Password { get; set; }

    /// <summary>并发版本。</summary>
    public int? Version { get; set; }
}

/// <summary>登录。</summary>
public sealed class LoginRequest
{
    /// <summary>登录名或邮箱。</summary>
    public string UserName { get; set; } = "";

    /// <summary>密码。</summary>
    public string Password { get; set; } = "";

    /// <summary>是否记住（持久 cookie）。</summary>
    public bool Remember { get; set; }
}

/// <summary>改密码。</summary>
public sealed class PasswordChangeRequest
{
    /// <summary>当前密码。</summary>
    public string CurrentPassword { get; set; } = "";

    /// <summary>新密码。</summary>
    public string NewPassword { get; set; } = "";
}

/// <summary>创建个人访问令牌。</summary>
public sealed class TokenCreateRequest
{
    /// <summary>名字。</summary>
    public string Name { get; set; } = "";

    /// <summary>能力范围；缺省不限。</summary>
    public string[]? Scopes { get; set; }

    /// <summary>过期时间。</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>个人访问令牌（不含明文）。</summary>
public sealed record TokenResponse(long Id, string Name, string Prefix, IReadOnlyList<string>? Scopes, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt);

/// <summary>刚创建的令牌：明文只给这一次。</summary>
public sealed record TokenCreatedResponse(TokenResponse Token, string Secret);

/// <summary>防伪令牌：cookie 登录的写请求把它放到响应里说的头。</summary>
public sealed record CsrfResponse(string Token, string HeaderName);

/// <summary>媒体。</summary>
public sealed record MediaResponse(long Id, Guid Uid, string Title, string Alt, string? Caption, string FileName, string Path, string MimeType, long Size, int? Width, int? Height, string Url, long? AuthorId, DateTimeOffset CreatedAt);

/// <summary>改媒体元数据。</summary>
public sealed class MediaUpdateRequest
{
    /// <summary>标题。</summary>
    public string? Title { get; set; }

    /// <summary>替代文本。</summary>
    public string? Alt { get; set; }

    /// <summary>说明。</summary>
    public string? Caption { get; set; }
}

/// <summary>评论；树形读取时带回复。</summary>
public sealed record CommentResponse(long Id, long ContentId, long? ParentId, long? UserId, string AuthorName, string Body, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CommentResponse>? Replies);

/// <summary>发评论。</summary>
public sealed class CommentWriteRequest
{
    /// <summary>内容 ID。</summary>
    public long ContentId { get; set; }

    /// <summary>父评论。</summary>
    public long? ParentId { get; set; }

    /// <summary>访客名字（登录用户忽略）。</summary>
    public string? AuthorName { get; set; }

    /// <summary>访客邮箱（登录用户忽略）。</summary>
    public string? AuthorEmail { get; set; }

    /// <summary>正文。</summary>
    public string Body { get; set; } = "";
}

/// <summary>改评论状态。</summary>
public sealed class CommentStatusRequest
{
    /// <summary>状态。</summary>
    public string Status { get; set; } = "";
}

/// <summary>菜单项。</summary>
public sealed record MenuItemResponse(long Id, long? ParentId, int SortOrder, string Kind, long? TargetId, string? Url, string Label, JsonObject Fields);

/// <summary>菜单。</summary>
public sealed record MenuResponse(long Id, string Name, string Slug, IReadOnlyList<string> Locations, IReadOnlyList<MenuItemResponse> Items, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version);

/// <summary>解析后的菜单项（渲染用）。</summary>
public sealed record ResolvedMenuItemResponse(long Id, string Label, string? Url, string Kind, IReadOnlyList<ResolvedMenuItemResponse> Children);

/// <summary>写菜单。</summary>
public sealed class MenuWriteRequest
{
    /// <summary>名称。</summary>
    public string? Name { get; set; }

    /// <summary>slug。</summary>
    public string? Slug { get; set; }

    /// <summary>位置。</summary>
    public string[]? Locations { get; set; }

    /// <summary>菜单项（树）。</summary>
    public MenuItemWriteRequest[]? Items { get; set; }

    /// <summary>并发版本。</summary>
    public int? Version { get; set; }
}

/// <summary>写菜单项。</summary>
public sealed class MenuItemWriteRequest
{
    /// <summary>ID（带着就是更新，保持 ID 稳定）。</summary>
    public long? Id { get; set; }

    /// <summary>种类：content / term / url / custom。</summary>
    public string Kind { get; set; } = "";

    /// <summary>标签。</summary>
    public string? Label { get; set; }

    /// <summary>目标 ID（内容或术语）。</summary>
    public long? TargetId { get; set; }

    /// <summary>地址。</summary>
    public string? Url { get; set; }

    /// <summary>字段值。</summary>
    public JsonElement? Fields { get; set; }

    /// <summary>子项。</summary>
    public MenuItemWriteRequest[]? Children { get; set; }
}

/// <summary>站点设置。</summary>
public sealed record SiteSettingsResponse(string Name, string? Description, string Url, string Locale, string TimeZone, bool IsInstalled);

/// <summary>改站点设置。</summary>
public sealed class SiteSettingsRequest
{
    /// <summary>站点名。</summary>
    public string? Name { get; set; }

    /// <summary>副标题。</summary>
    public string? Description { get; set; }

    /// <summary>主域名地址。</summary>
    public string? Url { get; set; }

    /// <summary>区域性。</summary>
    public string? Locale { get; set; }

    /// <summary>时区。</summary>
    public string? TimeZone { get; set; }
}

/// <summary>区块类型。</summary>
public sealed record BlockTypesResponse(IReadOnlyList<string> Types);

/// <summary>服务端预览。</summary>
public sealed class BlockRenderRequest
{
    /// <summary>区块树。</summary>
    public BlockTree? Body { get; set; }
}

/// <summary>预览结果。</summary>
public sealed record BlockRenderResponse(string Html);

/// <summary>搜索命中。</summary>
public sealed record SearchHit(long Id, string Type, string Title, string Slug, string? Excerpt, string? Url, DateTimeOffset? PublishedAt);

/// <summary>插件。<c>Dependents</c> 是必需地依赖它的已启用插件（含间接依赖，直接依赖者在前）：非空时停用它要带 <c>withDependents=true</c>；未启用的插件一律为空。</summary>
public sealed record PluginResponse(string Id, string Name, string Version, string? Description, string Origin, bool Enabled, IReadOnlyList<string> Dependents);

/// <summary>插件发现时的问题。</summary>
public sealed record PluginProblemResponse(string Path, string Message);

/// <summary>插件列表。</summary>
public sealed record PluginsResponse(long DescriptorVersion, IReadOnlyList<PluginResponse> Plugins, IReadOnlyList<PluginProblemResponse> Problems);

/// <summary>安装插件包时的一条审计发现。<c>Severity</c> 是 <c>info</c> / <c>warning</c> / <c>error</c>；<c>Code</c> 见 <c>PluginAuditFinding</c>。</summary>
public sealed record PluginFindingResponse(string Severity, string Code, string Message);

/// <summary>插件包的签名信息。</summary>
public sealed record PluginSignatureResponse(string Subject, string Fingerprint, DateTimeOffset? Timestamp, bool Trusted, bool ChainValid);

/// <summary>安装插件包的结果：失败时 422 也是这个体，后台据 <c>Findings</c> 提示原因；<c>Descriptor</c> 只在顺带启用成功时有。</summary>
public sealed record PluginInstallResponse(
    bool Succeeded,
    string? Id,
    string? Version,
    string? Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PluginSignatureResponse? Signature,
    IReadOnlyList<PluginFindingResponse> Findings,
    bool Replaced,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DescriptorResponse? Descriptor);

/// <summary>从插件源安装。</summary>
public sealed class PluginSourceInstallRequest
{
    /// <summary>包 ID（NuGet 的，不是插件 ID）。</summary>
    public string Id { get; set; } = "";

    /// <summary>版本；空为最新稳定版。</summary>
    public string? Version { get; set; }

    /// <summary>只用这个源（名字）；空为全部源。</summary>
    public string? Source { get; set; }

    /// <summary>期望的包文件 SHA-256；给了就比对。</summary>
    public string? Sha256 { get; set; }

    /// <summary>越过审计里的错误继续安装（签名与哈希的错误不能越过）。</summary>
    public bool Force { get; set; }

    /// <summary>装完顺带启用。</summary>
    public bool Enable { get; set; }

    /// <summary>查插件源的漏洞库。</summary>
    public bool Audit { get; set; } = true;
}

/// <summary>插件源里的一个包。</summary>
public sealed record PluginPackageResponse(string Id, string Version, string? Title, string? Description, string? Authors, string Source);

/// <summary>已安装的插件包（装了不等于启用）。</summary>
public sealed record InstalledPluginResponse(string Id, string Version, string Sha256, DateTimeOffset InstalledAt, string Source, string? Signer, string? Fingerprint);

/// <summary>主题。<c>Assembly</c> 为 <see langword="null"/> 的是纯文件主题（后台据此区分）。</summary>
public sealed record ThemeResponse(
    string Id,
    string Name,
    string Version,
    string? Description,
    string? Parent,
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Assembly);

/// <summary>预览已开始。</summary>
/// <param name="Theme">正在预览的主题。</param>
/// <param name="ExpiresAt">预览 cookie 的过期时间，到点自动回到当前主题。</param>
/// <param name="Url">去哪儿看：后台在这个地址打开前台。</param>
public sealed record ThemePreviewResponse(string Theme, DateTimeOffset ExpiresAt, string Url);

/// <summary>模板覆盖。</summary>
public sealed record TemplateOverrideResponse(string ThemeId, string Path, string Content, DateTimeOffset UpdatedAt, int Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Warnings);

/// <summary>写模板覆盖。</summary>
public sealed class TemplateWriteRequest
{
    /// <summary>模板内容。</summary>
    public string Content { get; set; } = "";
}

/// <summary>区域内容。</summary>
public sealed record RegionResponse(string ThemeId, string Region, BlockTree Body, DateTimeOffset UpdatedAt, int Version);

/// <summary>写区域内容。</summary>
public sealed class RegionWriteRequest
{
    /// <summary>区块树。</summary>
    public BlockTree? Body { get; set; }

    /// <summary>纯文本（没给区块树时按段落变成段落区块）。</summary>
    public string? Text { get; set; }
}

/// <summary>主题清单里声明的一个选项（后台按它生成表单）。</summary>
/// <param name="Name">名字。</param>
/// <param name="Type">类型。</param>
/// <param name="Label">标签。</param>
/// <param name="Group">分组（标签页）。</param>
/// <param name="Description">说明。</param>
/// <param name="Default">默认值。</param>
/// <param name="Options">select 的可选值。</param>
/// <param name="Item">list 每一项的子选项。</param>
public sealed record ThemeOptionDeclarationResponse(
    string Name,
    string Type,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Group,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Default,
    IReadOnlyList<string> Options,
    IReadOnlyList<ThemeOptionDeclarationResponse> Item);

/// <summary>主题选项：声明、已存的值与叠加默认值之后的有效值。</summary>
/// <param name="Declarations">声明，按清单顺序。</param>
/// <param name="Values">已存的值（没存过是空对象）。</param>
/// <param name="Effective">有效值：声明的默认值叠上 <paramref name="Values"/>。</param>
public sealed record ThemeOptionsResponse(IReadOnlyList<ThemeOptionDeclarationResponse> Declarations, JsonObject Values, JsonObject Effective);

/// <summary>写主题选项值。</summary>
public sealed class ThemeOptionsWriteRequest
{
    /// <summary>选项值（名 → 值）；<see langword="null"/> 清空。</summary>
    public JsonElement? Values { get; set; }
}

/// <summary>一个风格变体。</summary>
/// <param name="Id">变体 ID。</param>
/// <param name="Title">显示名。</param>
/// <param name="Active">是否是当前选中的。</param>
public sealed record ThemeVariationResponse(string Id, string Title, bool Active);

/// <summary>某个主题存的设置。</summary>
/// <param name="Variation">选中的风格变体。</param>
/// <param name="Options">选项值。</param>
/// <param name="Styles">用户全局样式。</param>
public sealed record ThemeSettingsResponse(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Variation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Options,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Styles);

/// <summary>写主题设置（整体替换，没给的属性按清空算）。</summary>
public sealed class ThemeSettingsWriteRequest
{
    /// <summary>选中的风格变体。</summary>
    public string? Variation { get; set; }

    /// <summary>选项值。</summary>
    public JsonElement? Options { get; set; }

    /// <summary>用户全局样式。</summary>
    public JsonElement? Styles { get; set; }
}

/// <summary>站点描述（启停插件、切主题的结果）。</summary>
public sealed record DescriptorResponse(long Version, string? Theme, IReadOnlyList<string> Plugins);

/// <summary>任务。</summary>
public sealed record JobResponse(long Id, string PluginId, string Type, JsonElement Payload, string? UniqueKey, DateTimeOffset RunAt, int Attempts, int MaxAttempts, string Status, DateTimeOffset? LeaseUntil, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

/// <summary>入队任务。</summary>
public sealed class JobEnqueueRequest
{
    /// <summary>任务类型。</summary>
    public string Type { get; set; } = "";

    /// <summary>负载。</summary>
    public JsonElement? Payload { get; set; }

    /// <summary>计划执行时间。</summary>
    public DateTimeOffset? RunAt { get; set; }

    /// <summary>去重键。</summary>
    public string? UniqueKey { get; set; }
}

/// <summary>手动跑一轮的结果。</summary>
public sealed record JobRunResponse(int Scheduled, int Executed, IReadOnlyDictionary<string, int> Counts);

/// <summary>API 的 JSON 上下文：核心 DTO 源生成，其余（插件的类型、<see cref="JsonObject"/>）回退到反射。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ContentWriteRequest))]
[JsonSerializable(typeof(RevisionResponse))]
[JsonSerializable(typeof(PageResponse<RevisionResponse>))]
[JsonSerializable(typeof(TermResponse))]
[JsonSerializable(typeof(PageResponse<TermResponse>))]
[JsonSerializable(typeof(TermWriteRequest))]
[JsonSerializable(typeof(UserResponse))]
[JsonSerializable(typeof(PageResponse<UserResponse>))]
[JsonSerializable(typeof(UserWriteRequest))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(PasswordChangeRequest))]
[JsonSerializable(typeof(TokenCreateRequest))]
[JsonSerializable(typeof(TokenResponse))]
[JsonSerializable(typeof(TokenResponse[]))]
[JsonSerializable(typeof(TokenCreatedResponse))]
[JsonSerializable(typeof(CsrfResponse))]
[JsonSerializable(typeof(MediaResponse))]
[JsonSerializable(typeof(PageResponse<MediaResponse>))]
[JsonSerializable(typeof(MediaUpdateRequest))]
[JsonSerializable(typeof(CommentResponse))]
[JsonSerializable(typeof(CommentResponse[]))]
[JsonSerializable(typeof(PageResponse<CommentResponse>))]
[JsonSerializable(typeof(CommentWriteRequest))]
[JsonSerializable(typeof(CommentStatusRequest))]
[JsonSerializable(typeof(MenuResponse))]
[JsonSerializable(typeof(MenuResponse[]))]
[JsonSerializable(typeof(ResolvedMenuItemResponse[]))]
[JsonSerializable(typeof(MenuWriteRequest))]
[JsonSerializable(typeof(SiteSettingsResponse))]
[JsonSerializable(typeof(SiteSettingsRequest))]
[JsonSerializable(typeof(BlockTypesResponse))]
[JsonSerializable(typeof(BlockRenderRequest))]
[JsonSerializable(typeof(BlockRenderResponse))]
[JsonSerializable(typeof(PageResponse<SearchHit>))]
[JsonSerializable(typeof(PluginsResponse))]
[JsonSerializable(typeof(PluginInstallResponse))]
[JsonSerializable(typeof(PluginSourceInstallRequest))]
[JsonSerializable(typeof(PluginPackageResponse[]))]
[JsonSerializable(typeof(InstalledPluginResponse[]))]
[JsonSerializable(typeof(ThemeResponse[]))]
[JsonSerializable(typeof(ThemePreviewResponse))]
[JsonSerializable(typeof(TemplateOverrideResponse))]
[JsonSerializable(typeof(TemplateOverrideResponse[]))]
[JsonSerializable(typeof(TemplateWriteRequest))]
[JsonSerializable(typeof(RegionResponse))]
[JsonSerializable(typeof(RegionResponse[]))]
[JsonSerializable(typeof(RegionWriteRequest))]
[JsonSerializable(typeof(ThemeOptionsResponse))]
[JsonSerializable(typeof(ThemeOptionsWriteRequest))]
[JsonSerializable(typeof(ThemeVariationResponse[]))]
[JsonSerializable(typeof(ThemeSettingsResponse))]
[JsonSerializable(typeof(ThemeSettingsWriteRequest))]
[JsonSerializable(typeof(DescriptorResponse))]
[JsonSerializable(typeof(JobResponse))]
[JsonSerializable(typeof(PageResponse<JobResponse>))]
[JsonSerializable(typeof(JobEnqueueRequest))]
[JsonSerializable(typeof(JobRunResponse))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonObject[]))]
[JsonSerializable(typeof(PageResponse<JsonObject>))]
public sealed partial class ApiJsonContext : JsonSerializerContext;
