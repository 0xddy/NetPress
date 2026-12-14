using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NetPress.Blocks;

namespace NetPress.Api.Models;

/// <summary>作者选择所需的公开资料，不含登录名、邮箱或账号管理字段。</summary>
public sealed class AuthorOptionResponse
{
    /// <summary>用户 ID。</summary>
    public long Id { get; set; }

    /// <summary>显示名。</summary>
    public string Name { get; set; } = "";
}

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

    /// <summary>作者自定义文本字段：键对应有序文本值数组；缺省保留，空对象清空。</summary>
    public Dictionary<string, string[]>? CustomFields { get; set; }

    /// <summary>术语：分类法 → 术语 ID 数组。</summary>
    public JsonElement? Terms { get; set; }

    /// <summary>文章形式；standard 清除已有形式，缺省保留。</summary>
    public string? Format { get; set; }

    /// <summary>特色图媒体 ID，0 清除，缺省保留。</summary>
    public long? FeaturedMediaId { get; set; }

    /// <summary>外部特色图地址（与 <see cref="FeaturedMediaId"/> 互斥）；空字符串清除，缺省保留。</summary>
    public string? FeaturedImageUrl { get; set; }

    /// <summary>外部特色图替代文本；空字符串清除，缺省保留。</summary>
    public string? FeaturedImageAlt { get; set; }

    /// <summary>作者；缺省为当前用户。</summary>
    public long? AuthorId { get; set; }

    /// <summary>父内容 ID，0 清除，缺省保留。</summary>
    public long? ParentId { get; set; }

    /// <summary>排序值。</summary>
    public int? SortOrder { get; set; }

    /// <summary>模板；空字符串恢复默认模板，<see langword="null"/> 保持原值。</summary>
    public string? Template { get; set; }

    /// <summary>区域性。</summary>
    public string? Locale { get; set; }

    /// <summary>发布时间（定时发布时给将来的时间）。</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>访问密码；空字符串表示去掉密码，<see langword="null"/> 不改。</summary>
    public string? Password { get; set; }

    /// <summary>置顶；<see langword="null"/> 不改。</summary>
    public bool? Sticky { get; set; }

    /// <summary>允许评论；<see langword="null"/> 不改（新内容按「讨论」设置的缺省）。</summary>
    public bool? CommentsOpen { get; set; }

    /// <summary>并发版本；也可以用 <c>If-Match</c> 头。</summary>
    public int? Version { get; set; }
}

/// <summary>某类型各状态的内容条数：后台列表的状态标签页按它显示计数。没有内容的状态不出现。</summary>
/// <param name="Counts">状态 → 条数。</param>
/// <param name="Total">总数，不含回收站。</param>
public sealed record ContentCountsResponse(IReadOnlyDictionary<string, int> Counts, int Total);

/// <summary>一个声明式设置页（35 P23）：声明与当前值。</summary>
/// <param name="Key">设置键。</param>
/// <param name="Title">标题。</param>
/// <param name="Description">说明。</param>
/// <param name="Capability">需要的能力。</param>
/// <param name="Fields">字段声明。</param>
/// <param name="Values">当前值（字段名 → 值；没存过的字段给声明的缺省值）。</param>
public sealed record SettingsPageResponse(string Key, string Title, string? Description, string Capability, IReadOnlyList<FieldDefinitionResponse> Fields, JsonObject Values);

/// <summary>修订。</summary>
public sealed record RevisionResponse(long Id, long ContentId, string Kind, long? AuthorId, string Title, string? Excerpt, BlockTree Body, JsonObject Fields, DateTimeOffset CreatedAt)
{
    /// <summary>修订中的作者自定义文本字段。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CustomFields { get; set; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
}

/// <summary>时间线项，仅含版本标识和保存者的显示名称。</summary>
public sealed record RevisionHeaderResponse(long Id, string Kind, long? AuthorId, string? AuthorName, string Title, DateTimeOffset CreatedAt);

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
public sealed record UserResponse(long Id, string UserName, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Email, string DisplayName, string Slug, string? Bio, string? Website, long? AvatarMediaId, JsonObject Fields, IReadOnlyList<string> Roles, bool IsLockedOut, string Url, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version);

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

    /// <summary>站点（个人网址）；空串清掉。</summary>
    public string? Website { get; set; }

    /// <summary>头像媒体 ID。</summary>
    public long? AvatarMediaId { get; set; }

    /// <summary>字段值。</summary>
    public JsonElement? Fields { get; set; }

    /// <summary>角色（要 <c>users:promote</c>）。</summary>
    public string[]? Roles { get; set; }

    /// <summary>密码（创建时）。</summary>
    public string? Password { get; set; }

    /// <summary>当前密码（本人修改邮箱时用于再次核验身份）。</summary>
    public string? CurrentPassword { get; set; }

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

/// <summary>管理员重置别人的密码（<c>POST /users/{id}/password</c>）：不要当前密码，改自己的走 <c>POST /me/password</c>。</summary>
public sealed class PasswordResetRequest
{
    /// <summary>新密码。</summary>
    public string Password { get; set; } = "";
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

/// <summary>媒体。<c>attachedTo</c> 是「上传至」的内容；<c>canRestore</c> 表示编辑过图片、原件还在；<c>variants</c> 是已生成的派生尺寸（尺寸名 → 地址与宽高）；<c>link</c> 是附件页（WordPress 的 <c>attachment_link</c>）。</summary>
public sealed record MediaResponse(long Id, Guid Uid, string Title, string Alt, string? Caption, string FileName, string Path, string MimeType, long Size, int? Width, int? Height, string Url, long? AuthorId, DateTimeOffset CreatedAt, long? AttachedTo, bool CanRestore, IReadOnlyDictionary<string, MediaVariantResponse> Variants)
{
    /// <summary>附件页是否接受新评论。</summary>
    public bool CommentsOpen { get; set; }

    /// <summary>动画 GIF 的伴生视频地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AnimatedVideoUrl { get; set; }

    /// <summary>动画 GIF 的伴生视频海报地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AnimatedVideoPosterUrl { get; set; }

    /// <summary>音频艺术家。</summary>
    public string? Artist { get; set; }

    /// <summary>音频专辑。</summary>
    public string? Album { get; set; }

    /// <summary>音频发行年份。</summary>
    public int? Year { get; set; }

    /// <summary>音频曲目编号，可含总曲目数。</summary>
    public string? TrackNumber { get; set; }

    /// <summary>音频流派。</summary>
    public string? Genre { get; set; }

    /// <summary>音频时长（秒）。</summary>
    public double? DurationSeconds { get; set; }

    /// <summary>音频封面的独立图片附件。</summary>
    public MediaArtworkResponse? Artwork { get; set; }

    /// <summary>当前编辑者能否从此附件制作新图片。只在编辑上下文中提供。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CanCreateEditedCopy { get; init; }

    /// <summary>打开媒体编辑器时显示的附件作者。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AuthorName { get; init; }
    /// <summary>附件描述，独立于图片说明。</summary>
    public string? Description { get; init; }

    /// <summary>附件页的站内地址（<c>/attachment/{slug}</c>）；没有路由器时为 <see langword="null"/>。</summary>
    public string? Link { get; init; }
}

/// <summary>音频封面的独立图片附件。</summary>
public sealed class MediaArtworkResponse
{
    /// <summary>图片 ID。</summary>
    public long Id { get; set; }
    /// <summary>图片地址。</summary>
    public required string Url { get; set; }
    /// <summary>替代文字。</summary>
    public required string Alt { get; set; }
    /// <summary>宽。</summary>
    public int? Width { get; set; }
    /// <summary>高。</summary>
    public int? Height { get; set; }
}

/// <summary>WXR 文件里的一位作者。</summary>
public sealed record WxrAuthorResponse(string Login, string? Email, string DisplayName);

/// <summary>看一眼 WXR 文件的结果（导入前）。</summary>
public sealed record WxrInspectionResponse(string? SiteTitle, string? SiteUrl, string? Version, IReadOnlyList<WxrAuthorResponse> Authors, int Posts, int Pages, int Attachments, int Others, int Comments, int Terms);

/// <summary>WXR 导入的结果。</summary>
public sealed record WxrImportResponse(int Contents, int Media, int Comments, int Terms, int Users, int Skipped, IReadOnlyList<string> Problems);

/// <summary>导入时某位作者的去向：<c>existingUserId</c> 归到已有用户，否则 <c>createUserName</c> 建新用户；都没给按文件里的登录名找同名用户或创建。</summary>
public sealed class WxrAuthorAssignmentRequest
{
    /// <summary>已有用户 ID。</summary>
    public long? ExistingUserId { get; set; }

    /// <summary>新用户的登录名。</summary>
    public string? CreateUserName { get; set; }
}

/// <summary>一档派生尺寸。</summary>
public sealed record MediaVariantResponse(string Url, int Width, int Height);

/// <summary>「附件显示设置」的缺省与可选尺寸（媒体窗口、经典编辑器插入、图片区块共用一份）。</summary>
/// <param name="Align">缺省对齐：none / left / center / right。</param>
/// <param name="Link">缺省链接：none / file / custom。</param>
/// <param name="Size">缺省尺寸：尺寸名或 full。</param>
/// <param name="Sizes">可选的派生尺寸（按「媒体」设置；full 由前端自己补）。</param>
public sealed record MediaDefaultsResponse(string Align, string Link, string Size, MediaSizeResponse[] Sizes);

/// <summary>一档可选尺寸：名字、显示名、最大宽高、是否裁剪。</summary>
public sealed record MediaSizeResponse(string Name, string Label, int Width, int Height, bool Crop);

/// <summary>设置附件描述，空字符串表示清除。</summary>
public sealed class MediaDescriptionRequest
{
    /// <summary>描述正文。</summary>
    public required string Description { get; set; }
}

/// <summary>改媒体元数据。</summary>
public sealed class MediaUpdateRequest
{
    /// <summary>附件页评论开关；省略不改。</summary>
    public bool? CommentsOpen { get; set; }

    /// <summary>音频艺术家；省略不改，空字符串清除。</summary>
    public string? Artist { get; set; }

    /// <summary>音频专辑；省略不改，空字符串清除。</summary>
    public string? Album { get; set; }

    /// <summary>附件描述；省略则不修改。</summary>
    public string? Description { get; set; }

    /// <summary>标题。</summary>
    public string? Title { get; set; }

    /// <summary>替代文本。</summary>
    public string? Alt { get; set; }

    /// <summary>说明。</summary>
    public string? Caption { get; set; }

    /// <summary>「上传至」：内容 ID；<c>0</c> 解开（同 WordPress 的 post_parent = 0）；<see langword="null"/> 不改。</summary>
    public long? AttachedTo { get; set; }
}

/// <summary>音频附件的封面选择。</summary>
public sealed class MediaArtworkRequest
{
    /// <summary>站内图片附件 ID；<see langword="null"/> 移除封面。</summary>
    public required long? MediaId { get; set; }
}

/// <summary>媒体库里有上传记录的一个月（站点时区）。</summary>
public sealed record MediaMonthResponse(int Year, int Month, int Count);

/// <summary>编辑图片：按顺序的步骤与作用范围。</summary>
public sealed class MediaEditRequest
{
    /// <summary>步骤，每步四选一。</summary>
    public List<MediaEditStep> Operations { get; set; } = [];

    /// <summary><c>all</c>（缺省）/ <c>thumbnail</c> / <c>allButThumbnail</c>。</summary>
    public string? Target { get; set; }
}

/// <summary>编辑图片的一步（四选一）。</summary>
public sealed class MediaEditStep
{
    /// <summary>另存图片的顺时针旋转角度；与原有正交旋转二选一。</summary>
    public double? RotationDegrees { get; set; }
    /// <summary>裁剪（原图像素）。</summary>
    public MediaCropRequest? Crop { get; set; }

    /// <summary>旋转：90 向左、-90 向右、180。</summary>
    public int? Rotate { get; set; }

    /// <summary>翻转：<c>horizontal</c> / <c>vertical</c>。</summary>
    public string? Flip { get; set; }

    /// <summary>缩放（只缩小）。</summary>
    public MediaScaleRequest? Scale { get; set; }
}

/// <summary>区块媒体编辑器另存新附件。请求的源网址仅用于核对当前附件。</summary>
public sealed class MediaImageCopyRequest
{
    /// <summary>打开时的原图网址。</summary>
    public string? SourceUrl { get; set; }

    /// <summary>按顺序应用的图像操作。</summary>
    public List<MediaEditStep> Operations { get; set; } = [];

    /// <summary>新标题；未提供则沿用。</summary>
    public string? Title { get; set; }

    /// <summary>新替代文字；未提供则沿用。</summary>
    public string? Alt { get; set; }

    /// <summary>新说明；未提供则沿用。</summary>
    public string? Caption { get; set; }

    /// <summary>新描述；未提供则沿用。</summary>
    public string? Description { get; set; }
}

/// <summary>裁剪框。</summary>
public sealed class MediaCropRequest
{
    /// <summary>左边距。</summary>
    public int X { get; set; }

    /// <summary>上边距。</summary>
    public int Y { get; set; }

    /// <summary>宽。</summary>
    public int Width { get; set; }

    /// <summary>高。</summary>
    public int Height { get; set; }
}

/// <summary>缩放到。</summary>
public sealed class MediaScaleRequest
{
    /// <summary>宽。</summary>
    public int Width { get; set; }

    /// <summary>高。</summary>
    public int Height { get; set; }
}

/// <summary>评论；树形读取时带回复。作者邮箱、IP 与浏览器用户代理只给有 <c>comments:moderate</c> 的调用方（同 WordPress REST 的 context=edit），没有就不输出。</summary>
public sealed record CommentResponse(long Id, long ContentId, long? ParentId, long? UserId, string AuthorName, string? AuthorUrl, string Body, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CommentResponse>? Replies)
{
    /// <summary>作者邮箱（WordPress 的 <c>author_email</c>）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AuthorEmail { get; init; }

    /// <summary>作者 IP（<c>author_ip</c>）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AuthorIp { get; init; }

    /// <summary>作者的浏览器用户代理（<c>author_user_agent</c>）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AuthorUserAgent { get; init; }
}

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

    /// <summary>访客网址，选填（登录用户忽略，取账户的「站点」）。</summary>
    public string? AuthorUrl { get; set; }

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
/// <param name="Id">ID。</param>
/// <param name="ParentId">父项。</param>
/// <param name="SortOrder">同级顺序。</param>
/// <param name="Kind">种类：content / term / url / custom。</param>
/// <param name="TargetId">目标（内容或术语 ID）。</param>
/// <param name="Url">地址（url 种类）。</param>
/// <param name="Label">标签。</param>
/// <param name="TitleAttribute">title 属性。</param>
/// <param name="OpenInNewTab">在新标签页中打开链接。</param>
/// <param name="CssClasses">CSS 类（空格分隔、已清洗）。</param>
/// <param name="Rel">链接关系（XFN，空格分隔、已清洗）。</param>
/// <param name="Description">描述。</param>
/// <param name="Fields">插件字段。</param>
public sealed record MenuItemResponse(long Id, long? ParentId, int SortOrder, string Kind, long? TargetId, string? Url, string Label, string TitleAttribute, bool OpenInNewTab, string CssClasses, string Rel, string Description, JsonObject Fields);

/// <summary>菜单。</summary>
public sealed record MenuResponse(long Id, string Name, string Slug, IReadOnlyList<string> Locations, IReadOnlyList<MenuItemResponse> Items, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version);

/// <summary>解析后的菜单项（渲染用）。</summary>
/// <param name="Id">ID。</param>
/// <param name="Label">显示标签（留空时取目标标题）。</param>
/// <param name="Url">地址；分组标题没有。</param>
/// <param name="Kind">种类。</param>
/// <param name="ObjectName">指向的对象：内容项是内容类型名、术语项是分类法名、其余为 <see langword="null"/>。</param>
/// <param name="TitleAttribute">title 属性。</param>
/// <param name="OpenInNewTab">在新标签页中打开链接。</param>
/// <param name="CssClasses">CSS 类。</param>
/// <param name="Rel">链接关系（XFN）。</param>
/// <param name="Description">描述。</param>
/// <param name="Children">子项。</param>
public sealed record ResolvedMenuItemResponse(long Id, string Label, string? Url, string Kind, string? ObjectName, string TitleAttribute, bool OpenInNewTab, string CssClasses, string Rel, string Description, IReadOnlyList<ResolvedMenuItemResponse> Children);

/// <summary>一个菜单位置与挂在它上面的菜单（一个位置只挂一个菜单）。</summary>
/// <param name="Key">位置名，当前主题 <c>theme.json</c> 的 <c>menus</c> 的键。</param>
/// <param name="Label">显示名；主题没声明这个位置时与 <paramref name="Key"/> 相同。</param>
/// <param name="Declared">当前主题是否声明了它；换主题后留下的旧位置为 <see langword="false"/>。</param>
/// <param name="MenuId">挂着的菜单 ID；没挂为 <see langword="null"/>。</param>
/// <param name="MenuName">挂着的菜单名；没挂为 <see langword="null"/>。</param>
public sealed record MenuLocationResponse(string Key, string Label, bool Declared, long? MenuId, string? MenuName);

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

    /// <summary>title 属性（纯文本一行，最长 200）。整树替换：不给就是空。</summary>
    public string? TitleAttribute { get; set; }

    /// <summary>在新标签页中打开链接。</summary>
    public bool? OpenInNewTab { get; set; }

    /// <summary>CSS 类，空格分隔；每个只留 A–Z a–z 0–9 _ -（静默清洗），最长 500。</summary>
    public string? CssClasses { get; set; }

    /// <summary>链接关系（XFN），空格分隔，清洗同 CSS 类，最长 200。</summary>
    public string? Rel { get; set; }

    /// <summary>描述（纯文本，最长 1000）。</summary>
    public string? Description { get; set; }

    /// <summary>字段值。</summary>
    public JsonElement? Fields { get; set; }

    /// <summary>子项。</summary>
    public MenuItemWriteRequest[]? Children { get; set; }
}

/// <summary>站点设置。</summary>
public sealed record SiteSettingsResponse(string Name, string? Description, string Url, string Locale, string TimeZone, bool IsInstalled, long LogoId, long IconId)
{
    /// <summary>数据库保存的主域名基址。</summary>
    public string PrimaryUrl { get; init; } = Url;

    /// <summary>是否开启多域名模式（跟随当前请求域名）。</summary>
    public bool UrlFromRequest { get; init; }
}

/// <summary>编辑器只提交被修改的站点字段及其原值。空串表示清空，未提交的字段不改。</summary>
public sealed class SiteIdentityRequest
{
    /// <summary>新的站点名称。</summary>
    public string? Name { get; set; }
    /// <summary>修改前的名称。</summary>
    public string? PreviousName { get; set; }
    /// <summary>新的站点副标题。</summary>
    public string? Description { get; set; }
    /// <summary>修改前的副标题，无副标题时传空串。</summary>
    public string? PreviousDescription { get; set; }
    /// <summary>站点 Logo 附件。0 表示清除。</summary>
    public long? LogoId { get; set; }
    /// <summary>修改前的 Logo，无 Logo 时为 0。</summary>
    public long? PreviousLogoId { get; set; }
    /// <summary>站点图标附件。0 表示清除。</summary>
    public long? IconId { get; set; }
    /// <summary>修改前的图标，无图标时为 0。</summary>
    public long? PreviousIconId { get; set; }
}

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

/// <summary>常规设置（站点行之外的那几项）。</summary>
/// <param name="AdminEmail">管理员电子邮箱；没单独指定为 <see langword="null"/>。</param>
/// <param name="Membership">任何人都可以注册。</param>
/// <param name="DefaultRole">新用户默认角色。</param>
/// <param name="DateFormat">日期格式（.NET 格式串）。</param>
/// <param name="TimeFormat">时间格式。</param>
/// <param name="WeekStart">一周开始于（0 = 周日 … 6 = 周六）。</param>
public sealed record GeneralSettingsResponse(string? AdminEmail, bool Membership, string DefaultRole, string DateFormat, string TimeFormat, int WeekStart)
{
    /// <summary>多域名模式：公开输出地址是否跟随当前请求域名。</summary>
    public bool UrlFromRequest { get; init; } = true;
}

/// <summary>改常规设置；只改给了的字段（<see langword="null"/> 表示不动）。</summary>
public sealed class GeneralSettingsRequest
{
    /// <summary>管理员电子邮箱；空串表示不单独指定。</summary>
    public string? AdminEmail { get; set; }

    /// <summary>任何人都可以注册。</summary>
    public bool? Membership { get; set; }

    /// <summary>新用户默认角色。</summary>
    public string? DefaultRole { get; set; }

    /// <summary>日期格式。</summary>
    public string? DateFormat { get; set; }

    /// <summary>时间格式。</summary>
    public string? TimeFormat { get; set; }

    /// <summary>一周开始于（0–6）。</summary>
    public int? WeekStart { get; set; }

    /// <summary>多域名模式：公开输出地址是否跟随当前请求域名。</summary>
    public bool? UrlFromRequest { get; set; }
}

/// <summary>「阅读」设置。</summary>
/// <param name="FrontPage">主页显示：<c>posts</c> 或 <c>page</c>。</param>
/// <param name="FrontPageId">做主页的页面。</param>
/// <param name="PostsPageId">做文章页的页面。</param>
/// <param name="PostsPerPage">博客页面至多显示几篇。</param>
/// <param name="SearchEngineVisible">对搜索引擎可见。</param>
public sealed record ReadingSettingsResponse(string FrontPage, long? FrontPageId, long? PostsPageId, int PostsPerPage, bool SearchEngineVisible);

/// <summary>改「阅读」设置；只改给了的字段。</summary>
public sealed class ReadingSettingsRequest
{
    /// <summary>主页显示：<c>posts</c> 或 <c>page</c>。</summary>
    public string? FrontPage { get; set; }

    /// <summary>做主页的页面；0 表示不设。</summary>
    public long? FrontPageId { get; set; }

    /// <summary>做文章页的页面；0 表示不设。</summary>
    public long? PostsPageId { get; set; }

    /// <summary>博客页面至多显示几篇（1–200）。</summary>
    public int? PostsPerPage { get; set; }

    /// <summary>对搜索引擎可见。</summary>
    public bool? SearchEngineVisible { get; set; }
}

/// <summary>「讨论」设置。</summary>
public sealed record DiscussionSettingsResponse
{
    /// <summary>默认允许评论。</summary>
    public required bool AllowComments { get; init; }

    /// <summary>评论者必须填姓名与邮箱。</summary>
    public required bool RequireNameEmail { get; init; }

    /// <summary>必须注册并登录。</summary>
    public required bool RequireLogin { get; init; }

    /// <summary>显示评论者记住资料的选择框；关闭时不回填或记住。</summary>
    public required bool ShowCommentCookiesOptIn { get; set; }

    /// <summary>发布 N 天后自动关闭评论；0 为不关。</summary>
    public required int AutoCloseDays { get; init; }

    /// <summary>嵌套层数（1–10）。</summary>
    public required int ThreadDepth { get; init; }

    /// <summary>独立的嵌套开关。</summary>
    public bool Threaded { get; set; } = true;

    /// <summary>默认显示最后一页。</summary>
    public bool DefaultLastPage { get; set; } = true;

    /// <summary>分页显示评论。</summary>
    public required bool Paginate { get; init; }

    /// <summary>每页条数。</summary>
    public required int CommentsPerPage { get; init; }

    /// <summary>新的在前。</summary>
    public required bool NewestFirst { get; init; }

    /// <summary>所有评论都要人工批准。</summary>
    public required bool ModerateAll { get; init; }

    /// <summary>先前有评论通过的自动通过。</summary>
    public required bool ApproveKnown { get; init; }

    /// <summary>含这么多个以上链接进审核。</summary>
    public required int MaxLinks { get; init; }

    /// <summary>审核关键词。</summary>
    public required IReadOnlyList<string> ModerationKeys { get; init; }

    /// <summary>禁用关键词。</summary>
    public required IReadOnlyList<string> Blocklist { get; init; }

    /// <summary>显示头像。</summary>
    public required bool ShowAvatars { get; init; }

    /// <summary>最高头像分级。</summary>
    public required string AvatarRating { get; init; }

    /// <summary>默认头像。</summary>
    public required string AvatarDefault { get; init; }

    /// <summary>有人评论时通知作者。</summary>
    public required bool NotifyAuthor { get; init; }

    /// <summary>有评论待审时通知管理员。</summary>
    public required bool NotifyModeration { get; init; }
}

/// <summary>改「讨论」设置；只改给了的字段。</summary>
public sealed class DiscussionSettingsRequest
{
    /// <summary>默认允许评论。</summary>
    public bool? AllowComments { get; set; }

    /// <summary>评论者必须填姓名与邮箱。</summary>
    public bool? RequireNameEmail { get; set; }

    /// <summary>必须注册并登录。</summary>
    public bool? RequireLogin { get; set; }

    /// <summary>显示评论者记住资料的选择框；关闭时不回填或记住。</summary>
    public bool? ShowCommentCookiesOptIn { get; set; }

    /// <summary>发布 N 天后自动关闭评论（≥ 0）。</summary>
    public int? AutoCloseDays { get; set; }

    /// <summary>嵌套层数（1–10）。</summary>
    public int? ThreadDepth { get; set; }

    /// <summary>独立的嵌套开关。</summary>
    public bool? Threaded { get; set; }

    /// <summary>默认显示最后一页。</summary>
    public bool? DefaultLastPage { get; set; }

    /// <summary>分页显示评论。</summary>
    public bool? Paginate { get; set; }

    /// <summary>每页条数（1–500）。</summary>
    public int? CommentsPerPage { get; set; }

    /// <summary>新的在前。</summary>
    public bool? NewestFirst { get; set; }

    /// <summary>所有评论都要人工批准。</summary>
    public bool? ModerateAll { get; set; }

    /// <summary>先前有评论通过的自动通过。</summary>
    public bool? ApproveKnown { get; set; }

    /// <summary>含这么多个以上链接进审核（≥ 0）。</summary>
    public int? MaxLinks { get; set; }

    /// <summary>审核关键词（整列替换）。</summary>
    public string[]? ModerationKeys { get; set; }

    /// <summary>禁用关键词（整列替换）。</summary>
    public string[]? Blocklist { get; set; }

    /// <summary>显示头像。</summary>
    public bool? ShowAvatars { get; set; }

    /// <summary>最高头像分级。</summary>
    public string? AvatarRating { get; set; }

    /// <summary>默认头像。</summary>
    public string? AvatarDefault { get; set; }

    /// <summary>有人评论时通知作者。</summary>
    public bool? NotifyAuthor { get; set; }

    /// <summary>有评论待审时通知管理员。</summary>
    public bool? NotifyModeration { get; set; }
}

/// <summary>「媒体」设置。</summary>
/// <param name="ThumbnailWidth">缩略图宽。</param>
/// <param name="ThumbnailHeight">缩略图高。</param>
/// <param name="ThumbnailCrop">裁剪到精确尺寸。</param>
/// <param name="MediumWidth">中等最大宽。</param>
/// <param name="MediumHeight">中等最大高。</param>
/// <param name="LargeWidth">大图最大宽。</param>
/// <param name="LargeHeight">大图最大高。</param>
/// <param name="OrganizeByDate">按年月组织上传目录。</param>
/// <param name="ImageDefaultAlign">插图缺省对齐：none / left / center / right。</param>
/// <param name="ImageDefaultLink">插图缺省链接：none / file / post（附件页）/ custom。</param>
/// <param name="ImageDefaultSize">插图缺省尺寸：尺寸名或 full。</param>
public sealed record MediaSettingsResponse(
    int ThumbnailWidth,
    int ThumbnailHeight,
    bool ThumbnailCrop,
    int MediumWidth,
    int MediumHeight,
    int LargeWidth,
    int LargeHeight,
    bool OrganizeByDate,
    string ImageDefaultAlign,
    string ImageDefaultLink,
    string ImageDefaultSize)
{
    /// <summary>允许公开附件页面。</summary>
    public bool AttachmentPagesEnabled { get; init; }
}

/// <summary>改「媒体」设置；只改给了的字段。</summary>
public sealed class MediaSettingsRequest
{
    /// <summary>缩略图宽（0–10000）。</summary>
    public int? ThumbnailWidth { get; set; }

    /// <summary>缩略图高（0–10000）。</summary>
    public int? ThumbnailHeight { get; set; }

    /// <summary>裁剪到精确尺寸。</summary>
    public bool? ThumbnailCrop { get; set; }

    /// <summary>中等最大宽。</summary>
    public int? MediumWidth { get; set; }

    /// <summary>中等最大高。</summary>
    public int? MediumHeight { get; set; }

    /// <summary>大图最大宽。</summary>
    public int? LargeWidth { get; set; }

    /// <summary>大图最大高。</summary>
    public int? LargeHeight { get; set; }

    /// <summary>按年月组织上传目录。</summary>
    public bool? OrganizeByDate { get; set; }

    /// <summary>允许公开附件页面。</summary>
    public bool? AttachmentPagesEnabled { get; set; }

    /// <summary>插图缺省对齐：none / left / center / right。</summary>
    public string? ImageDefaultAlign { get; set; }

    /// <summary>插图缺省链接：none / file / custom。</summary>
    public string? ImageDefaultLink { get; set; }

    /// <summary>插图缺省尺寸：尺寸名或 full。</summary>
    public string? ImageDefaultSize { get; set; }
}

/// <summary>「隐私」设置。</summary>
/// <param name="PolicyPageId">隐私政策页面；没设为 <see langword="null"/>。</param>
public sealed record PrivacySettingsResponse(long? PolicyPageId);

/// <summary>改「隐私」设置。</summary>
public sealed class PrivacySettingsRequest
{
    /// <summary>隐私政策页面；0 表示不设。</summary>
    public long? PolicyPageId { get; set; }
}

/// <summary>安装前的检查（<c>GET /api/v1/setup</c>）。</summary>
/// <param name="IsInstalled">站点已经装好了（这时端点本身给 404）。</param>
/// <param name="Database">数据库提供者名。</param>
/// <param name="DatabaseLocation">库的位置（不含连接串里的密码）。</param>
/// <param name="PendingMigrations">待执行的迁移数。</param>
/// <param name="TimeZone">检测到的 IANA 时区。</param>
/// <param name="Locale">检测到的区域性。</param>
/// <param name="CanInstall">必需的检查都过了。</param>
/// <param name="Checks">各项检查。</param>
public sealed record SetupCheckResponse(
    bool IsInstalled,
    string Database,
    string DatabaseLocation,
    int PendingMigrations,
    string TimeZone,
    string Locale,
    bool CanInstall,
    IReadOnlyList<SetupCheckItemResponse> Checks);

/// <summary>一项安装前检查。</summary>
/// <param name="Key">键。</param>
/// <param name="Label">名字。</param>
/// <param name="Detail">说明。</param>
/// <param name="Ok">通过。</param>
/// <param name="Required">不通过就不能装。</param>
public sealed record SetupCheckItemResponse(string Key, string Label, string? Detail, bool Ok, bool Required);

/// <summary>执行安装（<c>POST /api/v1/setup</c>）。反序列化 DTO，属性用 <c>set</c>。</summary>
public sealed class SetupRequest
{
    /// <summary>站点名。</summary>
    public string? Name { get; set; }

    /// <summary>副标题。</summary>
    public string? Description { get; set; }

    /// <summary>主域名地址。</summary>
    public string? Url { get; set; }

    /// <summary>区域性；缺省 <c>zh-CN</c>。</summary>
    public string? Locale { get; set; }

    /// <summary>IANA 时区；缺省为检测到的本机时区。</summary>
    public string? TimeZone { get; set; }

    /// <summary>管理员登录名。</summary>
    public string? UserName { get; set; }

    /// <summary>管理员邮箱。</summary>
    public string? Email { get; set; }

    /// <summary>管理员密码（至少 8 位）。</summary>
    public string? Password { get; set; }
}

/// <summary>安装的结果。</summary>
/// <param name="Installed">装好了。</param>
/// <param name="Name">站点名。</param>
/// <param name="Url">主域名地址。</param>
/// <param name="Theme">启用的主题。</param>
/// <param name="DescriptorVersion">站点描述版本。</param>
/// <param name="AdminUserName">管理员登录名。</param>
/// <param name="Roles">核心角色。</param>
/// <param name="ElapsedMs">总耗时（毫秒）。</param>
/// <param name="Steps">各步结果，按执行顺序。</param>
public sealed record SetupResultResponse(
    bool Installed,
    string Name,
    string Url,
    string? Theme,
    long DescriptorVersion,
    string? AdminUserName,
    IReadOnlyList<string> Roles,
    double ElapsedMs,
    IReadOnlyList<SetupStepResponse> Steps);

/// <summary>安装的一步。</summary>
/// <param name="Key">键。</param>
/// <param name="Label">名字。</param>
/// <param name="Detail">说明。</param>
/// <param name="Ok">成了。</param>
/// <param name="Error">失败原因。</param>
/// <param name="ElapsedMs">耗时（毫秒）。</param>
public sealed record SetupStepResponse(string Key, string Label, string? Detail, bool Ok, string? Error, double ElapsedMs);

/// <summary>全部区块定义。</summary>
public sealed class BlockDefinitionsResponse
{
    /// <summary>绑定来源名称与编辑模块的站内地址。未注册编辑模块时省略。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? BindingEditors { get; set; }

    /// <summary>定义，按登记顺序。</summary>
    public IReadOnlyList<BlockDefinitionResponse> Items { get; set; } = [];
}

/// <summary>
/// 一个区块定义（<see cref="BlockDefinition"/> 的线上形状）：编辑器按它生成 schema 与控件。
/// 字段一律出现（数组最少是空数组、没有的地址是 <see langword="null"/>），只有属性的 <c>default</c> 在「没有缺省值」时整项不出现。
/// </summary>
public sealed class BlockDefinitionResponse
{
    /// <summary>区块名：<c>命名空间/名字</c>。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Title { get; set; } = "";

    /// <summary>一句话说明。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Description { get; set; }

    /// <summary>插入器分类。</summary>
    public string Category { get; set; } = "";

    /// <summary>图标名。</summary>
    public string Icon { get; set; } = "";

    /// <summary>搜索关键词。</summary>
    public IReadOnlyList<string> Keywords { get; set; } = [];

    /// <summary>属性结构的版本。</summary>
    public int Version { get; set; } = 1;

    /// <summary>属性 schema：属性名 → schema，按声明顺序。</summary>
    public Dictionary<string, BlockAttributeResponse> Attributes { get; set; } = [];

    /// <summary>内容模型。</summary>
    public BlockContentResponse Content { get; set; } = new();

    /// <summary>通用能力。</summary>
    public BlockSupportsResponse Supports { get; set; } = new();

    /// <summary>只能出现在这些父区块里；空表示任意位置。</summary>
    public IReadOnlyList<string> Parent { get; set; } = [];

    /// <summary>可放置的祖先区块名；不要求是直接父级。</summary>
    public IReadOnlyList<string> Ancestor { get; set; } = [];

    /// <summary>向子区块提供的上下文键。</summary>
    public IReadOnlyList<string> ProvidesContext { get; set; } = [];

    /// <summary>从父区块取的上下文键。</summary>
    public IReadOnlyList<string> UsesContext { get; set; } = [];

    /// <summary>渲染方式：<c>none</c> / <c>liquid</c> / <c>renderer</c>。</summary>
    public string Render { get; set; } = "none";

    /// <summary>编辑模块的站内地址；没有为 <see langword="null"/>。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Editor { get; set; }

    /// <summary>编辑器样式表的站内地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? EditorStyle { get; set; }

    /// <summary>前台样式表的站内地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Style { get; set; }

    /// <summary>前台交互模块的站内地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? ViewModule { get; set; }

    /// <summary>可选的区块样式（<c>is-style-{name}</c>）。</summary>
    public IReadOnlyList<BlockStyleResponse> Styles { get; set; } = [];

    /// <summary>变体。</summary>
    public IReadOnlyList<BlockVariationResponse> Variations { get; set; } = [];

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; set; } = "";

    /// <summary>区块钩子：锚点区块名 → <c>before</c> / <c>after</c> / <c>firstChild</c> / <c>lastChild</c>（同 <c>block.json</c> 的 <c>blockHooks</c>）；没有为空对象。</summary>
    public Dictionary<string, string> BlockHooks { get; set; } = [];
}

/// <summary>一个属性的 schema。</summary>
public sealed class BlockAttributeResponse
{
    /// <summary>属性的原生角色：content / local；未声明时省略。</summary>
    public string? Role { get; set; }
    /// <summary>类型：<c>string</c> / <c>integer</c> / <c>number</c> / <c>boolean</c> / <c>enum</c> / <c>array</c> / <c>object</c> / <c>richtext</c> / <c>media</c> / <c>ref</c> / <c>color</c> / <c>url</c>。</summary>
    public string Type { get; set; } = "";

    /// <summary>显示名。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Title { get; set; }

    /// <summary>缺省值；没有缺省值时整项不出现。</summary>
    public JsonElement? Default { get; set; }

    /// <summary>必填。</summary>
    public bool Required { get; set; }

    /// <summary>枚举的取值。</summary>
    public IReadOnlyList<string> Values { get; set; } = [];

    /// <summary>数值下限。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? Min { get; set; }

    /// <summary>数值上限。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? Max { get; set; }

    /// <summary>字符串最大长度。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? MaxLength { get; set; }

    /// <summary>字符串须匹配的正则。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Pattern { get; set; }

    /// <summary>数组元素的类型；不是数组为 <see langword="null"/>。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Items { get; set; }

    /// <summary>引用的目标，如 <c>content:event</c>；不是引用为 <see langword="null"/>。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? To { get; set; }

    /// <summary>
    /// 纯文本内容属性，如代码区块的 text、Markdown 区块的 source。编辑器可以据此保留源码，
    /// 服务端渲染器负责安全输出。只有 <see langword="true"/> 时出现。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Plain { get; set; }

    /// <summary>编辑器可为此属性选择动态绑定。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Bindable { get; set; }
}

/// <summary>内容模型。</summary>
public sealed class BlockContentResponse
{
    /// <summary>种类：<c>none</c> / <c>inline</c> / <c>textblocks</c> / <c>blocks</c>。</summary>
    public string Kind { get; set; } = "none";

    /// <summary>作为行内内容的富文本属性名。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Attribute { get; set; }

    /// <summary>允许的子区块类型；空表示任意。</summary>
    public IReadOnlyList<string> Allowed { get; set; } = [];
}

/// <summary>通用能力。</summary>
public sealed class BlockSupportsResponse
{
    /// <summary>区块是否具有内容角色。</summary>
    public bool ContentRole { get; set; }
    /// <summary>允许的对齐；空表示不支持对齐。</summary>
    public IReadOnlyList<string> Align { get; set; } = [];

    /// <summary>背景色。</summary>
    public bool BackgroundColor { get; set; }

    /// <summary>文字色。</summary>
    public bool TextColor { get; set; }

    /// <summary>可编辑的内部元素颜色目标。</summary>
    public IReadOnlyList<string> ElementColors { get; set; } = [];

    /// <summary>主题阴影预设。</summary>
    public bool Shadow { get; set; }

    /// <summary>明确开放的边框控件。</summary>
    public IReadOnlyList<string> BorderControls { get; set; } = [];

    /// <summary>各类作者控件的默认显示项。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? DefaultControls { get; set; }

    /// <summary>交互能力声明，允许布尔值或带有客户端导航标记的对象。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Interactivity { get; set; }

    /// <summary>背景渐变。</summary>
    public bool Gradients { get; set; }

    /// <summary>字号预设与自定义字号。</summary>
    public bool FontSize { get; set; }

    /// <summary>主题字体预设。</summary>
    public bool FontFamily { get; set; }

    /// <summary>字重。</summary>
    public bool FontWeight { get; set; }

    /// <summary>正体与斜体。</summary>
    public bool FontStyle { get; set; }

    /// <summary>行高。</summary>
    public bool LineHeight { get; set; }

    /// <summary>字间距。</summary>
    public bool LetterSpacing { get; set; }

    /// <summary>文字装饰。</summary>
    public bool TextDecoration { get; set; }

    /// <summary>字母大小写。</summary>
    public bool TextTransform { get; set; }

    /// <summary>首行缩进。</summary>
    public bool TextIndent { get; set; }

    /// <summary>文本流分栏。</summary>
    public bool TextColumns { get; set; }

    /// <summary>横排与竖排。</summary>
    public bool WritingMode { get; set; }

    /// <summary>按容器适应文字大小。</summary>
    public bool FitText { get; set; }

    /// <summary>内边距。</summary>
    public bool Padding { get; set; }

    /// <summary>外边距；空表示不支持。</summary>
    public IReadOnlyList<string> Margin { get; set; } = [];

    /// <summary>最小高度。</summary>
    public bool MinHeight { get; set; }

    /// <summary>最小宽度。</summary>
    public bool MinWidth { get; set; }

    /// <summary>根容器宽高比例。</summary>
    public bool AspectRatio { get; set; }

    /// <summary>普通流与内容宽度布局。</summary>
    public bool Layout { get; set; }

    /// <summary>布局面板的内容对齐入口。</summary>
    public bool LayoutJustification { get; set; } = true;

    /// <summary>布局容器的相邻子区块间距。</summary>
    public bool BlockGap { get; set; }

    /// <summary>横纵独立的区块间距。</summary>
    public bool BlockGapAxes { get; set; }

    /// <summary>锚点。</summary>
    public bool Anchor { get; set; }

    /// <summary>自定义 class。</summary>
    public bool ClassName { get; set; }

    /// <summary>是否出现在插入器与斜杠菜单里。</summary>
    public bool Inserter { get; set; } = true;

    /// <summary>是否提供锁定与解锁控件。</summary>
    public bool Lock { get; set; } = true;

    /// <summary>是否提供区块重命名控件。</summary>
    public bool Renaming { get; set; } = true;

    /// <summary>是否提供区块可见性控件与按设备隐藏。</summary>
    public bool Visibility { get; set; } = true;

    /// <summary>是否提供内部区块的模板锁定。</summary>
    public bool TemplateLock { get; set; }
}

/// <summary>一个可选的区块样式。</summary>
public sealed class BlockStyleResponse
{
    /// <summary>样式名。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Label { get; set; } = "";
}

/// <summary>一个变体。</summary>
public sealed class BlockVariationResponse
{
    /// <summary>插入器省略重复的区块自身入口。</summary>
    public bool IsDefault { get; set; }
    /// <summary>变体名。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Title { get; set; } = "";

    /// <summary>预设属性（对象）。</summary>
    public JsonElement Attributes { get; set; }

    /// <summary>图标；空用区块的。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Icon { get; set; }

    /// <summary>说明。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Description { get; set; }
}

/// <summary>服务端预览。</summary>
public sealed class BlockRenderRequest
{
    /// <summary>区块树（旧名字，编辑器与自动保存一直用它）。</summary>
    public BlockTree? Body { get; set; }

    /// <summary>区块树（新名字，和 <see cref="Body"/> 等价；两个都给时用这个）。</summary>
    public BlockTree? Tree { get; set; }

    /// <summary>只渲染一个区块（编辑器里单块预览）；给了它就不看树。</summary>
    public Block? Block { get; set; }

    /// <summary>给画布降级预览返回清洗后的单块 HTML，并省略动态样式。</summary>
    public bool SafeHtml { get; set; }

    /// <summary>整棵树用于只读样板缩略图，动态块可以显示编辑占位。</summary>
    public bool PatternThumbnail { get; set; }

    /// <summary>渲染上下文：这块所在的内容。</summary>
    public BlockRenderContextRequest? Context { get; set; }
}

/// <summary>剪贴板里的 WordPress 序列化区块。</summary>
public sealed class BlockClipboardRequest
{
    /// <summary>含 WordPress 区块注释的正文。</summary>
    public string? Markup { get; set; }
}

/// <summary>单块预览的渲染上下文：下传给区块的 <c>contentId</c> / <c>contentType</c>。</summary>
public sealed class BlockRenderContextRequest
{
    /// <summary>模板编辑上下文的标识，只影响无文章时的预览占位，不读取或修改模板。</summary>
    public string? TemplateSlug { get; set; }

    /// <summary>内容 ID。</summary>
    public long? ContentId { get; set; }

    /// <summary>内容类型。</summary>
    public string? ContentType { get; set; }

    /// <summary>编辑器尚未保存的内容快照；只用于本次预览，不写入存储。</summary>
    public BlockPreviewContentRequest? Draft { get; set; }

    /// <summary>编辑器尚未保存的模板部件快照；只用于本次预览。</summary>
    public BlockPreviewTemplatePartRequest? TemplatePartDraft { get; set; }
}

/// <summary>按引用名称投影模板部件的草稿。</summary>
public sealed class BlockPreviewTemplatePartRequest
{
    /// <summary>当前主题部件的引用名。</summary>
    public string? Slug { get; set; }

    /// <summary>共享部件当前的区块树。</summary>
    public BlockTree? Body { get; set; }
}

/// <summary>预览使用的编辑中内容；标题、摘要和字段是当前完整值，正文不给时使用已保存的正文。</summary>
public sealed class BlockPreviewContentRequest
{
    /// <summary>未保存的特色图；省略沿用存储值，显式空值清除。</summary>
    public long? FeaturedMediaId
    {
        get;
        set { field = value; HasFeaturedMediaId = true; }
    }

    internal bool HasFeaturedMediaId { get; private set; }

    /// <summary>未保存的外部特色图地址；省略沿用存储值，显式空值或空串清除。</summary>
    public string? FeaturedImageUrl
    {
        get;
        set { field = value; HasFeaturedImageUrl = true; }
    }

    internal bool HasFeaturedImageUrl { get; private set; }

    /// <summary>未保存的外部特色图替代文本；省略沿用存储值，显式空值或空串清除。</summary>
    public string? FeaturedImageAlt
    {
        get;
        set { field = value; HasFeaturedImageAlt = true; }
    }

    internal bool HasFeaturedImageAlt { get; private set; }

    /// <summary>未保存的父级；省略沿用存储值，显式空值清除父级。</summary>
    public long? ParentId
    {
        get;
        set { field = value; HasParentId = true; }
    }

    internal bool HasParentId { get; private set; }

    /// <summary>未保存的分类关联；省略沿用存储值，空字典清除关联。</summary>
    public Dictionary<string, IReadOnlyList<long>>? Terms { get; set; }

    /// <summary>当前标题。</summary>
    public string Title { get; set; } = "";

    /// <summary>当前摘要。</summary>
    public string? Excerpt { get; set; }

    /// <summary>本次预览的发布时间；显式清空时使用文章创建日期，省略沿用存储值。</summary>
    public DateTimeOffset? PublishedAt
    {
        get;
        set { field = value; HasPublishedAt = true; }
    }

    internal bool HasPublishedAt { get; private set; }

    /// <summary>未保存的作者；省略或空值与保存接口一致，沿用原作者。</summary>
    public long? AuthorId { get; set; }

    /// <summary>当前字段值。</summary>
    public Dictionary<string, JsonElement> Fields { get; set; } = [];

    /// <summary>当前正文。</summary>
    public BlockTree? Body { get; set; }
}

/// <summary>区块绑定数据源与当前可选字段。</summary>
public sealed class BlockBindingSourcesResponse
{
    /// <summary>已注册的数据源，含没有编辑选项的数据源。</summary>
    public IReadOnlyList<BlockBindingSourceResponse> Items { get; set; } = [];
}

/// <summary>一个绑定数据源。</summary>
public sealed class BlockBindingSourceResponse
{
    /// <summary>数据源名。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Label { get; set; } = "";

    /// <summary>当前上下文可选的字段。</summary>
    public IReadOnlyList<BlockBindingFieldResponse> Fields { get; set; } = [];
}

/// <summary>一个绑定字段。</summary>
public sealed class BlockBindingFieldResponse
{
    /// <summary>源内字段名。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Label { get; set; } = "";

    /// <summary>值的类型，与区块属性 schema 的类型名一致。</summary>
    public string Type { get; set; } = "";

    /// <summary>选择字段时保存的参数。</summary>
    public JsonElement? Args { get; set; }

    /// <summary>当前值，仅用于菜单预览。</summary>
    public JsonElement? Value { get; set; }
}

/// <summary>预览结果。</summary>
/// <param name="Html">HTML。</param>
/// <param name="CacheTags">这次渲染收集到的缓存失效标签。</param>
public sealed record BlockRenderResponse(string Html, IReadOnlyList<string> CacheTags)
{
    /// <summary>已请求且允许绑定的字段快照，含区块和文章／术语上下文，仅预览返回。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? BindingValues { get; set; }
    /// <summary>与预览 HTML 配套的动态布局样式。</summary>
    public IReadOnlyList<string> Styles { get; set; } = [];
}

/// <summary>调色板里的一个槽。</summary>
/// <param name="Slug">槽名。</param>
/// <param name="Name">显示名。</param>
/// <param name="Value">值。</param>
public sealed record ThemePresetResponse(string Slug, string Name, string Value);

/// <summary>当前主题合并后的设计预设：编辑器的颜色、字号、间距控件按它出选项。</summary>
public sealed class BlockPaletteResponse
{
    /// <summary>作者字号的主题流体范围；空表示固定字号。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetPress.Themes.ThemeFluidTypography? FluidTypography { get; set; }

    /// <summary>已启用设备的主题响应式样式上界。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? ViewportBreakpoints { get; set; }

    /// <summary>主题允许的尺寸单位；未配置时省略，空数组保留显式设置。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? SpacingUnits { get; set; }
    /// <summary>活动主题的双色过滤器。</summary>
    public IReadOnlyList<NetPress.Themes.ThemeDuotonePreset> Duotones { get; set; } = [];

    /// <summary>各区块及变体的全局双色过滤器。</summary>
    public IReadOnlyDictionary<string, NetPress.Themes.ThemeDuotonePreset?> BlockDuotones { get; set; } = new Dictionary<string, NetPress.Themes.ThemeDuotonePreset?>();

    /// <summary>覆盖全局图片放大设置的变体。</summary>
    public IReadOnlyDictionary<string, bool> ImageLightboxVariants { get; set; } = new Dictionary<string, bool>();

    /// <summary>是否允许为图片自定义双色过滤器。</summary>
    public bool SupportsCustomDuotone { get; set; } = true;

    /// <summary>调色板。</summary>
    public IReadOnlyList<ThemePresetResponse> Colors { get; set; } = [];

    /// <summary>字号。</summary>
    public IReadOnlyList<ThemePresetResponse> FontSizes { get; set; } = [];

    /// <summary>渐变。</summary>
    public IReadOnlyList<ThemePresetResponse> Gradients { get; set; } = [];

    /// <summary>可选择的主题阴影预设。</summary>
    public IReadOnlyList<ThemePresetResponse> Shadows { get; set; } = [];

    /// <summary>字体。</summary>
    public IReadOnlyList<ThemePresetResponse> FontFamilies { get; set; } = [];

    /// <summary>间距。</summary>
    public IReadOnlyList<ThemePresetResponse> Spacing { get; set; } = [];

    /// <summary>按钮的尺寸预设。</summary>
    public IReadOnlyList<ThemePresetResponse> ButtonWidths { get; set; } = [];

    /// <summary>当前主题允许为分组设置置顶位置。</summary>
    public bool SupportsStickyPosition { get; set; }

    /// <summary>主题的图片放大默认值。</summary>
    public bool ImageLightboxEnabled { get; set; }

    /// <summary>编辑器是否显示单张图片的放大设置。</summary>
    public bool CanEditImageLightbox { get; set; }
}

/// <summary>插入器里的一个样板。</summary>
public sealed class PatternResponse
{
    /// <summary>当前请求用户能否编辑此原样板；由对象授权得出，不由服务可用性推断。</summary>
    public bool CanEdit { get; set; }

    /// <summary>样板适配的区块或模板区域。</summary>
    public IReadOnlyList<string> BlockTypes { get; set; } = [];

    /// <summary>缩略预览的排版宽度（CSS 像素）；为空时使用编辑器默认值。</summary>
    public int? ViewportWidth { get; set; }

    /// <summary>名字：<c>命名空间/名字</c>；用户样板是 <c>user/{id}</c>。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Title { get; set; } = "";

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>分类名。</summary>
    public IReadOnlyList<string> Categories { get; set; } = [];

    /// <summary>搜索关键词。</summary>
    public IReadOnlyList<string> Keywords { get; set; } = [];

    /// <summary>来源：主题、插件、用户或 WordPress.org 目录中的核心与精选。</summary>
    public string Source { get; set; } = "plugin";

    /// <summary>是否同步样板（插进去是 <c>core/pattern-ref</c> 引用）。</summary>
    public bool Synced { get; set; }

    /// <summary>用户样板的内容 ID；别的来源为 <see langword="null"/>。</summary>
    public long? Id { get; set; }

    /// <summary>区块树。</summary>
    public BlockTree Content { get; set; } = BlockTree.Empty;
}

/// <summary>样板分类。</summary>
public sealed class PatternCategoryResponse
{
    /// <summary>分类名。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名。</summary>
    public string Label { get; set; } = "";

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>用户样板分类法里同名术语的 ID；没有为 <see langword="null"/>。</summary>
    public long? TermId { get; set; }
}

/// <summary><c>GET /patterns</c> 的结果。</summary>
public sealed class PatternsResponse
{
    /// <summary>活动主题启用远程目录时，可另行请求目录样板。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DirectoryAvailable { get; set; }

    /// <summary>样板。</summary>
    public IReadOnlyList<PatternResponse> Items { get; set; } = [];

    /// <summary>分类。</summary>
    public IReadOnlyList<PatternCategoryResponse> Categories { get; set; } = [];
}

/// <summary>要解析的嵌入地址。</summary>
public sealed class EmbedRequest
{
    /// <summary>地址。</summary>
    public string? Url { get; set; }

    /// <summary>作者提交链接时可同时读取播放器尺寸。</summary>
    public bool IncludePlayback { get; set; }
}

/// <summary>一个嵌入的解析结果。</summary>
/// <param name="Provider">提供者名。</param>
/// <param name="Html">可直接输出的嵌入 HTML（核心按提供者模板生成）。</param>
/// <param name="Title">标题。</param>
/// <param name="Url">规范化后的地址。</param>
public sealed record EmbedResponse(string Provider, string Html, string? Title, string Url)
{
    /// <summary>可直接用于静音循环背景的受信任播放器地址。</summary>
    public string? BackgroundPlayerUrl { get; set; }

    /// <summary>已确认的播放器尺寸和类型。</summary>
    public EmbedPlayback? Playback { get; set; }
}

/// <summary>编辑器当前预览的站外链接。</summary>
public sealed class LinkPreviewRequest
{
    /// <summary>公开 HTTP 或 HTTPS 地址。</summary>
    public string? Url { get; set; }
}

/// <summary>正文链接预览使用的网页标题及可安全显示的内联图标。</summary>
/// <param name="Title">网页标题。</param>
/// <param name="Icon">内联位图数据地址。</param>
public sealed record LinkPreviewResponse(string? Title, string? Icon);

/// <summary>搜索命中。</summary>
public sealed record SearchHit(long Id, string Type, string Title, string Slug, string? Excerpt, string? Url, DateTimeOffset? PublishedAt)
{
    /// <summary>可选的命中纯文本摘要片段。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Snippet { get; init; }
}

/// <summary>后台搜索引擎状态响应。</summary>
public sealed record AdminSearchStatusResponse(
    string Provider,
    bool Healthy,
    long? DocumentCount,
    string? Message,
    bool SupportsTransactionalIndexing,
    bool SupportsSnippets,
    bool SupportsSuggestions,
    bool SupportsTypoTolerance,
    DateTimeOffset? LastRebuiltAt,
    int? LastRebuildIndexed,
    long? LastRebuildElapsedMs);

/// <summary>后台触发全文索引重建响应。</summary>
public sealed record AdminSearchRebuildResponse(
    bool Queued,
    string Provider,
    int Indexed,
    int Skipped,
    long ElapsedMs);

/// <summary>后台搜索沙盒测试请求。</summary>
public sealed class AdminSearchTestRequest
{
    /// <summary>检索词。</summary>
    public string Query { get; set; } = "";

    /// <summary>可选内容类型过滤。</summary>
    public string? Type { get; set; }

    /// <summary>最多返回条数（1–50）。</summary>
    public int PageSize { get; set; } = 10;
}

/// <summary>后台搜索沙盒单条命中。</summary>
public sealed record AdminSearchTestHitResponse(
    long Id,
    string Type,
    string Title,
    string? Url,
    double Score,
    string? Snippet);

/// <summary>后台搜索沙盒测试响应。</summary>
public sealed record AdminSearchTestResponse(
    string Provider,
    int Total,
    long ElapsedMs,
    IReadOnlyList<AdminSearchTestHitResponse> Hits);

/// <summary>
/// 插件。<c>Dependents</c> 是必需地依赖它的已启用插件（含间接依赖，直接依赖者在前）：非空时停用它要带 <c>withDependents=true</c>；未启用的插件一律为空。
/// <c>Origin</c> 为 <c>builtin</c>、<c>development</c>、<c>installed</c> 或 <c>bundled</c>。同 ID 有多个条目时，只有 Shell 选中的版本标为启用。
/// <c>Suspended</c> 是被熔断暂停（<c>SuspendedReason</c> 是原因）：这种插件不在站点描述里，所以 <c>Enabled</c> 为假，要 <c>POST {id}/resume</c> 才回来。
/// <c>UpdateAvailable</c> 是上次检查到的插件源最新版本（没有新版本或没查过为 <see langword="null"/>）。
/// </summary>
public sealed record PluginResponse(
    string Id,
    string Name,
    string Version,
    string? Description,
    string Origin,
    bool Enabled,
    IReadOnlyList<string> Dependents,
    bool Suspended,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SuspendedReason,
    bool AutoUpdate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UpdateAvailable);

/// <summary>一个可用的更新。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Current">现在启用的版本。</param>
/// <param name="Latest">插件源上最新的版本。</param>
/// <param name="Source">提供它的插件源名。</param>
/// <param name="CheckedAt">检查时间。</param>
public sealed record PluginUpdateResponse(string Id, string Current, string Latest, string Source, DateTimeOffset CheckedAt);

/// <summary>更新后的观察期：期内熔断就回滚到 <paramref name="From"/> 而不是停用。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="From">更新前的版本（回滚目标）。</param>
/// <param name="To">更新到的版本。</param>
/// <param name="Until">观察期截止。</param>
public sealed record PluginObservationResponse(string Id, string From, string To, DateTimeOffset Until);

/// <summary>存在更高版本但不兼容当前宿主版本的更新提示（不计入可执行更新队列）。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Current">当前运行版本。</param>
/// <param name="Latest">源上更高的不兼容版本。</param>
/// <param name="RequiredNetPress">目标版本要求的 NetPress 约束。</param>
/// <param name="Source">来源名称。</param>
/// <param name="CheckedAt">检查时间。</param>
public sealed record PluginIncompatibleUpdateResponse(
    string Id,
    string Current,
    string Latest,
    string RequiredNetPress,
    string Source,
    DateTimeOffset CheckedAt);

/// <summary>可用更新与观察期。</summary>
/// <param name="Available">可用更新。</param>
/// <param name="Observations">观察期内的更新。</param>
public sealed record PluginUpdatesResponse(IReadOnlyList<PluginUpdateResponse> Available, IReadOnlyList<PluginObservationResponse> Observations)
{
    /// <summary>存在更高版本但不兼容当前宿主的提示（无时省略）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PluginIncompatibleUpdateResponse>? Incompatible { get; init; }

    /// <summary>上次检查更新的时间（未检查过时省略）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastCheckedAt { get; init; }
}

/// <summary>更新 / 回滚 / 熔断恢复的结果：失败走 Problem Details，所以这个体只在成功时出现。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="From">切换前的版本。</param>
/// <param name="To">切换后的版本。</param>
/// <param name="Message">附带说明（例如「已经在站点描述里，只清掉了暂停标记」）。</param>
public sealed record PluginSwitchResponse(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? From,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? To,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message);

/// <summary>更新到某个版本（也可以用查询串 <c>?version=</c>）。</summary>
public sealed class PluginUpdateRequest
{
    /// <summary>目标版本；空为插件源上最新的稳定版。</summary>
    public string? Version { get; set; }
}

/// <summary>开关自动更新。</summary>
public sealed class PluginAutoUpdateRequest
{
    /// <summary>是否开启。</summary>
    public bool Enabled { get; set; }
}

/// <summary>手动熔断一个插件。</summary>
public sealed class PluginSuspendRequest
{
    /// <summary>原因（记进激活状态，诊断页与插件列表都显示它）。</summary>
    public string? Reason { get; set; }
}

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

/// <summary>从地址安装：地址指向一个 .nupkg 静态文件，由服务器下载。</summary>
public sealed class PluginUrlInstallRequest
{
    /// <summary>包文件的地址（http / https 的完整地址）。</summary>
    public string Url { get; set; } = "";

    /// <summary>期望的包文件 SHA-256；给了就比对。</summary>
    public string? Sha256 { get; set; }

    /// <summary>越过审计里的错误继续安装（签名与哈希的错误不能越过）。</summary>
    public bool Force { get; set; }

    /// <summary>装完顺带启用。</summary>
    public bool Enable { get; set; }

    /// <summary>查插件源的漏洞库。</summary>
    public bool Audit { get; set; } = true;
}

/// <summary>为历史上传或无源安装包显式认领命名插件源。</summary>
public sealed class PluginClaimSourceRequest
{
    /// <summary>目标命名源名称。</summary>
    public string Source { get; set; } = "";
}

/// <summary>插件源里的一个包。</summary>
public sealed record PluginPackageResponse(string Id, string Version, string? Title, string? Description, string? Authors, string Source)
{
    /// <summary>市场分类。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Category { get; init; }

    /// <summary>搜索标签。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>图标地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IconUrl { get; init; }

    /// <summary>主页地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Homepage { get; init; }

    /// <summary>许可证。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? License { get; init; }

    /// <summary>是否官方认证。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Verified { get; init; }

    /// <summary>是否精选。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Featured { get; init; }

    /// <summary>对宿主版本的要求。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequiresNetPress { get; init; }

    /// <summary>是否兼容当前宿主版本。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HostCompatible { get; init; }

    /// <summary>包文件 SHA-256（市场源提供）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Sha256 { get; init; }

    /// <summary>包大小（字节）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Size { get; init; }

    /// <summary>发布时间。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? PublishedAt { get; init; }
}

/// <summary>已安装的插件包（装了不等于启用）。</summary>
public sealed record InstalledPluginResponse(string Id, string Version, string Sha256, DateTimeOffset InstalledAt, string Source, string? Signer, string? Fingerprint);

/// <summary>对宿主版本的要求（清单 <c>requires.netpress</c>）。</summary>
/// <param name="Constraint">约束原文。</param>
/// <param name="Satisfied">当前宿主版本是否满足。</param>
/// <param name="HostVersion">当前宿主版本。</param>
public sealed record PluginHostRequirementResponse(string Constraint, bool Satisfied, string HostVersion);

/// <summary>
/// 依赖 / 可选依赖 / 冲突里的一项。<c>Satisfied</c> 对依赖与可选依赖表示「已启用且版本满足约束」；
/// 对冲突表示「没有冲突」（没启用，或启用的版本不在约束范围内）。
/// </summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Name">名称；目录里找不到（没安装）为 <see langword="null"/>。</param>
/// <param name="Constraint">版本约束原文。</param>
/// <param name="Installed">插件目录里能找到（任意版本）。</param>
/// <param name="Enabled">是否已启用。</param>
/// <param name="EnabledVersion">已启用的版本；未启用为 <see langword="null"/>。</param>
/// <param name="Satisfied">见类型说明。</param>
public sealed record PluginRelationResponse(
    string Id,
    string? Name,
    string Constraint,
    bool Installed,
    bool Enabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EnabledVersion,
    bool Satisfied);

/// <summary>
/// 插件详情（35 P21）：列表那一项的字段，加清单全文、依赖关系是否满足、已安装版本表、可用更新、观察期与熔断信息。
/// 装了多个版本时，清单按站点描述里启用的那个版本给；没启用就取插件目录给出的第一个（开发副本优先，同来源按版本降序）。
/// </summary>
public sealed record PluginDetailResponse(
    string Id,
    string Name,
    string Version,
    string? Description,
    string Origin,
    bool Enabled,
    IReadOnlyList<string> Dependents,
    bool Suspended,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SuspendedReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SuspendedAt,
    bool AutoUpdate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UpdateAvailable,
    IReadOnlyList<string> Authors,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? License,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Homepage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category,
    string? TextDomain,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PluginHostRequirementResponse? Requires,
    IReadOnlyList<PluginRelationResponse> Dependencies,
    IReadOnlyList<PluginRelationResponse> OptionalDependencies,
    IReadOnlyList<PluginRelationResponse> Conflicts,
    IReadOnlyList<string> Exports,
    IReadOnlyList<string> Replaces,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> AvailableVersions,
    IReadOnlyList<InstalledPluginResponse> Installed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PluginUpdateResponse? Update,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PluginObservationResponse? Observation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PreviousVersion);

/// <summary>
/// 主题。<c>Assembly</c> 为 <see langword="null"/> 的是纯文件主题（后台据此区分）。
/// <c>Origin</c> 是 <c>bundled</c>（随部署，只读）或 <c>installed</c>（装进安装根，同 ID 时遮住随部署的）；
/// <c>Deletable</c> 是装进安装根、不是当前主题也不在当前主题的父主题链上、且能在运行时装删（安装根有值、没开不可变部署）；
/// <c>Update</c> 是上次检查到的主题源最新版本（没有新版本或没查过时省略）。
/// </summary>
public sealed record ThemeResponse(
    string Id,
    string Name,
    string Version,
    string? Description,
    string? Parent,
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Assembly,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Screenshot = null,
    string Origin = "bundled",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Author = null,
    bool Deletable = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Update = null);

/// <summary>预览已开始。</summary>
/// <param name="Theme">正在预览的主题。</param>
/// <param name="ExpiresAt">预览 cookie 的过期时间，到点自动回到当前主题。</param>
/// <param name="Url">去哪儿看：后台在这个地址打开前台。</param>
public sealed record ThemePreviewResponse(string Theme, DateTimeOffset ExpiresAt, string Url);

/// <summary>模板覆盖。</summary>
public sealed record TemplateOverrideResponse(string ThemeId, string Path, string Content, DateTimeOffset UpdatedAt, int Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Warnings);

/// <summary>主题里一个可以覆盖的模板文件。</summary>
/// <param name="Path">相对路径，如 <c>templates/single.liquid</c>。</param>
/// <param name="Layer">来自哪一层：<c>theme</c>（这个主题）、<c>parent</c>（父主题）、<c>core</c>（核心兜底）。</param>
/// <param name="Overridden">是否已有用户覆盖。</param>
public sealed record ThemeFileResponse(string Path, string Layer, bool Overridden);

/// <summary>写模板覆盖。</summary>
public sealed class TemplateWriteRequest
{
    /// <summary>模板内容。</summary>
    public string Content { get; set; } = "";
}

/// <summary>当前主题可选的覆盖层模板。</summary>
public sealed record NavigationOverlayIndex(string Theme, NavigationOverlaySummary[] Items);

/// <summary>模板列表项的公开别名与标题。</summary>
public sealed record NavigationOverlaySummary(string Slug, string Title);

/// <summary>编辑中的模板组件。</summary>
public sealed record NavigationOverlayRecord(string Theme, string Slug, string Title, BlockTree Body, int Version, DateTimeOffset? UpdatedAt = null);

/// <summary>提交覆盖层模板的内容与原版本。</summary>
public sealed class NavigationOverlayWriteRequest
{
    /// <summary>原版本，拒绝覆盖并发更新。</summary>
    public int Version { get; set; }
    /// <summary>标题；省略沿用原值。</summary>
    public string? Title { get; set; }
    /// <summary>编辑后的完整区块树。</summary>
    public BlockTree? Body { get; set; }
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

/// <summary>编辑器中确认要存为站点默认值的分隔符样式。</summary>
public sealed class SeparatorStylesWriteRequest
{
    /// <summary>打开样式对话框时的主题。</summary>
    public string? Theme { get; set; }
    /// <summary>打开时的主题设置版本。</summary>
    public int? Version { get; set; }
    /// <summary>选中的分隔符样式。</summary>
    public Dictionary<string, string>? Changes { get; set; }
}

/// <summary>按区块类型分组，一次保存到同一主题版本。</summary>
public sealed class BlockGlobalStylesWriteRequest
{
    /// <summary>活动主题。</summary>
    public string? Theme { get; set; }
    /// <summary>读取时的设置版本。</summary>
    public int? Version { get; set; }
    /// <summary>所选区块类型与样式。</summary>
    public Dictionary<string, Dictionary<string, string>>? Changes { get; set; }
}

/// <summary>整体替换主题的设置。</summary>
public sealed class ThemeSettingsWriteRequest
{
    /// <summary>选中的风格变体。</summary>
    public string? Variation { get; set; }

    /// <summary>选项值。</summary>
    public JsonElement? Options { get; set; }

    /// <summary>用户全局样式。</summary>
    public JsonElement? Styles { get; set; }
}

/// <summary>站点描述（启停插件、切主题的结果）。切主题时一并启用了主题要的插件：<c>AutoEnabled</c> 列出它们，<c>Message</c> 说明；其余省略。</summary>
public sealed record DescriptorResponse(
    long Version,
    string? Theme,
    IReadOnlyList<string> Plugins,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? AutoEnabled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

/// <summary>任务（出于凭据最小暴露原则，不包含原始负载内容）。</summary>
public sealed record JobResponse(long Id, string PluginId, string Type, string? UniqueKey, DateTimeOffset RunAt, int Attempts, int MaxAttempts, string Status, DateTimeOffset? LeaseUntil, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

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

/// <summary>审计日志里的一条记录（35 P26）。</summary>
public sealed record AuditEntryResponse(
    long Id,
    DateTimeOffset At,
    long? UserId,
    string UserName,
    string Action,
    string ObjectType,
    string? ObjectId,
    string? ObjectTitle,
    string Summary,
    JsonElement? Details,
    string? Ip);

/// <summary>构建流程里一步的耗时（毫秒）。</summary>
/// <param name="Step">步骤名。</param>
/// <param name="ElapsedMs">耗时毫秒。</param>
public sealed record DiagnosticsStepResponse(string Step, double ElapsedMs);

/// <summary>一次核心服务替换。</summary>
/// <param name="ServiceType">被替换的服务类型。</param>
/// <param name="PluginId">替换者。</param>
/// <param name="Declared">替换者是否在清单的 <c>replaces</c> 里声明了。</param>
public sealed record DiagnosticsReplacementResponse(string ServiceType, string PluginId, bool Declared);

/// <summary>一次插件迁移的执行情况。</summary>
/// <param name="PluginId">插件。</param>
/// <param name="ElapsedMs">耗时毫秒。</param>
public sealed record DiagnosticsMigrationResponse(string PluginId, double ElapsedMs);

/// <summary>安全模式的原因：启动时的构建是在哪一步、哪个插件上失败的。</summary>
/// <param name="Step">构建步骤。</param>
/// <param name="PluginId">出问题的插件；与某个插件无关时为 <see langword="null"/>。</param>
/// <param name="Message">原因。</param>
public sealed record DiagnosticsSafeModeResponse(string Step, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PluginId, string Message);

/// <summary>当前 Shell：描述版本、构建时间、安全模式、各步耗时、插件顺序、服务替换、告警、迁移、已退役未回收的 Shell 数。</summary>
/// <param name="Version">站点描述版本。</param>
/// <param name="BuiltAt">构建完成时间。</param>
/// <param name="SafeMode">是否安全模式（只有内置模块与默认主题）。</param>
/// <param name="SafeModeError">进安全模式的原因；正常时为 <see langword="null"/>。</param>
/// <param name="Steps">各步耗时，按执行顺序。</param>
/// <param name="TotalMs">构建总耗时毫秒。</param>
/// <param name="PluginOrder">插件加载顺序（<c>id@version</c>）。</param>
/// <param name="ReplacedServices">核心服务替换。</param>
/// <param name="Warnings">构建期告警。</param>
/// <param name="Migrations">这次构建执行的插件迁移。</param>
/// <param name="RetiredAlive">已切换下线但尚未被回收的旧 Shell 数，包含正常排空和等待 GC，不能仅据此判定引用泄漏。</param>
public sealed record DiagnosticsShellResponse(
    long Version,
    DateTimeOffset BuiltAt,
    bool SafeMode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DiagnosticsSafeModeResponse? SafeModeError,
    IReadOnlyList<DiagnosticsStepResponse> Steps,
    double TotalMs,
    IReadOnlyList<string> PluginOrder,
    IReadOnlyList<DiagnosticsReplacementResponse> ReplacedServices,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<DiagnosticsMigrationResponse> Migrations,
    int RetiredAlive);

/// <summary>一个钩子处理器：登记信息加上运行统计（没开统计时计数全为零）。</summary>
/// <param name="Id">完整 ID（<c>{插件ID}.{名字}</c>）。</param>
/// <param name="Hook">所在的钩子或带键槽位。</param>
/// <param name="PluginId">注册它的插件。</param>
/// <param name="Kind">钩子类型。</param>
/// <param name="Priority">优先级，越小越早。</param>
/// <param name="Before">必须排在这些处理器之前。</param>
/// <param name="After">必须排在这些处理器之后。</param>
/// <param name="RemovedBy">被哪个插件移除；未移除为 <see langword="null"/>。</param>
/// <param name="Calls">调用次数。</param>
/// <param name="Errors">错误次数。</param>
/// <param name="TotalMs">累计耗时毫秒。</param>
/// <param name="AverageMs">平均耗时毫秒。</param>
public sealed record DiagnosticsHookResponse(
    string Id,
    string Hook,
    string PluginId,
    string Kind,
    int Priority,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RemovedBy,
    long Calls,
    long Errors,
    double TotalMs,
    double AverageMs);

/// <summary>钩子目录里的一条。</summary>
/// <param name="Name">字符串名。</param>
/// <param name="Kind">种类：Action / Filter / AsyncFilter / Takeover。</param>
/// <param name="Keyed">是否带键（<c>.For(key)</c>）。</param>
/// <param name="Value">过滤的值类型。</param>
/// <param name="Args">参数类型。</param>
/// <param name="Result">接管的结果类型。</param>
/// <param name="Field">代码里的写法，如 <c>ContentHooks.Saved</c>。</param>
/// <param name="Assembly">声明它的程序集。</param>
/// <param name="Summary">说明（代码用反引号）。</param>
/// <param name="WordPress">对应的 WordPress 钩子。</param>
/// <param name="Handlers">当前 Shell 里订阅它的处理器数（带键的连各槽位）。</param>
public sealed record HookCatalogEntryResponse(string Name, string Kind, bool Keyed, string? Value, string Args, string? Result, string Field, string Assembly, string Summary, IReadOnlyList<string> WordPress, int Handlers);

/// <summary>钩子表。</summary>
/// <param name="CollectsStatistics">是否在统计调用次数与耗时（<c>Shell:Hooks:CollectStatistics</c>）。</param>
/// <param name="Handlers">全部处理器（含被移除的），按钩子与优先级排。</param>
/// <param name="Warnings">冻结期告警。</param>
public sealed record DiagnosticsHooksResponse(bool CollectsStatistics, IReadOnlyList<DiagnosticsHookResponse> Handlers, IReadOnlyList<string> Warnings);

/// <summary>一个注册表。</summary>
/// <param name="Type">声明类型名。</param>
/// <param name="Implementation">实例类型名。</param>
/// <param name="PluginId">开放它的插件（核心注册表是 <c>netpress</c>）。</param>
public sealed record DiagnosticsRegistryResponse(string Type, string Implementation, string PluginId);

/// <summary>一个已卸载的加载上下文。</summary>
/// <param name="Name">上下文名。</param>
/// <param name="UnloadedAt">卸载时间。</param>
/// <param name="Alive">是否仍未被回收。</param>
public sealed record DiagnosticsUnloadedResponse(string Name, DateTimeOffset UnloadedAt, bool Alive);

/// <summary>插件加载器。</summary>
/// <param name="Loaded">当前在用的动态加载插件。</param>
/// <param name="Unloaded">已卸载的上下文。</param>
/// <param name="Leaked">卸载超过宽限期仍未回收的个数（不为零时建议重启进程）。</param>
public sealed record DiagnosticsLoaderResponse(IReadOnlyList<string> Loaded, IReadOnlyList<DiagnosticsUnloadedResponse> Unloaded, int Leaked);

/// <summary>一个被熔断暂停的插件。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Version">暂停时的版本。</param>
/// <param name="Reason">暂停原因。</param>
/// <param name="SuspendedAt">暂停时间。</param>
public sealed record DiagnosticsSuspendedResponse(string Id, string Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason, DateTimeOffset? SuspendedAt);

/// <summary>插件的健康情况。</summary>
/// <param name="Faulted">当前 Shell 的故障窗口里已经跨过阈值的插件。</param>
/// <param name="Suspended">被熔断暂停的插件。</param>
/// <param name="Trips">本进程熔断过几次。</param>
/// <param name="Updates">上次检查到的可用更新。</param>
/// <param name="Observations">更新后的观察期。</param>
/// <param name="Installed">已安装的插件包（装了不等于启用）。</param>
/// <param name="Problems">插件发现时的问题。</param>
public sealed record DiagnosticsPluginsResponse(
    IReadOnlyList<string> Faulted,
    IReadOnlyList<DiagnosticsSuspendedResponse> Suspended,
    int Trips,
    IReadOnlyList<PluginUpdateResponse> Updates,
    IReadOnlyList<PluginObservationResponse> Observations,
    IReadOnlyList<InstalledPluginResponse> Installed,
    IReadOnlyList<PluginProblemResponse> Problems);

/// <summary>插件相关的运行选项（配置节 <c>Plugins</c>）。</summary>
/// <param name="AllowRuntimeInstall">是否允许运行期装 / 卸 / 更新插件；假即不可变部署模式。</param>
/// <param name="AutoSuspend">出错达到阈值时是否自动停用插件。</param>
/// <param name="UpdateCheckIntervalSeconds">定时检查更新的间隔秒数；≤0 为关闭。</param>
/// <param name="UpdateObservationPeriodSeconds">更新后的观察期秒数。</param>
/// <param name="SyncPackages">是否把包同步到共享存储供其他节点取。</param>
public sealed record DiagnosticsOptionsResponse(bool AllowRuntimeInstall, bool AutoSuspend, double UpdateCheckIntervalSeconds, double UpdateObservationPeriodSeconds, bool SyncPackages);

/// <summary>组件运行健康单项快照。</summary>
/// <param name="Id">组件稳定标识。</param>
/// <param name="Status">组件状态：<c>healthy</c> 或 <c>degraded</c>。</param>
/// <param name="Title">已本地化的状态标题。</param>
/// <param name="Description">已本地化的状态详情。</param>
/// <param name="ErrorCode">失败时的稳定错误码。</param>
/// <param name="LastFailedAt">最近一次失败时间（UTC）。</param>
/// <param name="DegradedSince">进入降级状态的时间（UTC）。</param>
/// <param name="ConsecutiveFailures">连续失败次数。</param>
/// <param name="ActionUrl">可选后台操作路径。</param>
public sealed record DiagnosticsHealthComponentResponse(
    string Id,
    string Status,
    string Title,
    string? Description,
    string? ErrorCode,
    DateTimeOffset? LastFailedAt,
    DateTimeOffset? DegradedSince,
    int ConsecutiveFailures,
    string? ActionUrl);

/// <summary>整站组件运行健康快照。</summary>
/// <param name="Status">整体状态：<c>healthy</c> 或 <c>degraded</c>。</param>
/// <param name="Components">由内核与已启用插件贡献的组件健康列表。</param>
public sealed record DiagnosticsHealthResponse(
    string Status,
    IReadOnlyList<DiagnosticsHealthComponentResponse> Components);

/// <summary>整页诊断数据：各部分也有自己的子路径（<c>/shell</c>、<c>/hooks</c>、<c>/registries</c>、<c>/loader</c>、<c>/plugins</c>、<c>/health</c>）。</summary>
/// <param name="Shell">当前 Shell。</param>
/// <param name="Hooks">钩子表。</param>
/// <param name="Registries">注册表。</param>
/// <param name="Loader">插件加载器。</param>
/// <param name="Plugins">插件健康情况。</param>
/// <param name="Options">运行选项。</param>
/// <param name="Health">组件运行健康快照。</param>
public sealed record DiagnosticsResponse(
    DiagnosticsShellResponse Shell,
    DiagnosticsHooksResponse Hooks,
    IReadOnlyList<DiagnosticsRegistryResponse> Registries,
    DiagnosticsLoaderResponse Loader,
    DiagnosticsPluginsResponse Plugins,
    DiagnosticsOptionsResponse Options,
    DiagnosticsHealthResponse? Health = null);

/// <summary>一个字段定义。后台表单、列表列与筛选器都按它生成。</summary>
/// <param name="Name">字段名（JSON 里的键）。</param>
/// <param name="Label">显示名。</param>
/// <param name="Type">字段类型名，如 <c>text</c>、<c>datetime</c>。</param>
/// <param name="Required">是否必填。</param>
/// <param name="Indexed">是否写入索引表（可查询与排序）。</param>
/// <param name="Default">默认值（JSON）；没有则省略。</param>
/// <param name="Description">说明。</param>
/// <param name="Settings">类型相关的设置（<c>maxLength</c>、<c>options</c>、<c>multiple</c>、<c>target</c>……）；没有则省略。</param>
public sealed record FieldDefinitionResponse(
    string Name,
    string Label,
    string Type,
    bool Required,
    bool Indexed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Settings);

/// <summary>一个分类法。挂在内容类型下给出时 <paramref name="ContentTypes"/> 省略。</summary>
/// <param name="Name">分类法名。</param>
/// <param name="Label">显示名。</param>
/// <param name="Hierarchical">是否分层（术语可有父术语）。</param>
/// <param name="IsPublic">是否有前台术语归档页。</param>
/// <param name="Archive">术语归档的路径段；不公开则省略。</param>
/// <param name="Capabilities">该分类法的术语能力（<c>terms:{名}:manage</c>、<c>:assign</c>）。</param>
/// <param name="Fields">术语的字段定义。</param>
/// <param name="ContentTypes">挂接的内容类型名（两边声明取并集）；挂在某个类型下列出时省略。</param>
public sealed record TaxonomyDefinitionResponse(
    string Name,
    string Label,
    bool Hierarchical,
    bool IsPublic,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Archive,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<FieldDefinitionResponse> Fields,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ContentTypes)
{
    /// <summary>选择等短语使用的单个术语名。</summary>
    public string? ItemLabel { get; set; }

    /// <summary>是否在标签云的分类法选择器中显示。</summary>
    public bool ShowTagCloud { get; set; }
}

/// <summary>一个内容类型的注册信息。后台侧栏、列表页与编辑器按它生成。</summary>
/// <param name="Name">类型名。</param>
/// <param name="Label">显示名。</param>
/// <param name="NewLabel">「新建」项与按钮的文字（没单独设的话是「新建{显示名}」）。</param>
/// <param name="ItemLabel">单个内容的显示名。</param>
/// <param name="Icon">侧栏图标名。</param>
/// <param name="MenuOrder">侧栏「内容」组里的顺序，越小越靠前。</param>
/// <param name="Supports">启用的特性：<c>title</c>、<c>body</c>、<c>excerpt</c>、<c>featuredImage</c>、<c>revisions</c>、<c>comments</c>、<c>hierarchy</c>、<c>ordering</c>、<c>author</c>。</param>
/// <param name="IsPublic">是否有前台页面。</param>
/// <param name="Permalink">固定链接模式；非公开则省略。</param>
/// <param name="Archive">归档页的路径段；没有归档页则省略。</param>
/// <param name="ShowOnFrontPage">是否进首页的内容列表。</param>
/// <param name="CapabilityType">生效的能力组名（共用别人能力组时是对方的类型名）。</param>
/// <param name="Capabilities">该类型的内容能力名。</param>
/// <param name="Taxonomies">挂接的分类法。</param>
/// <param name="Fields">字段定义，按声明顺序。</param>
/// <param name="PluginId">注册它的插件；核心为 <c>netpress</c>。</param>
public sealed record ContentTypeDefinitionResponse(
    string Name,
    string Label,
    string NewLabel,
    string ItemLabel,
    string Icon,
    int MenuOrder,
    IReadOnlyList<string> Supports,
    bool IsPublic,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Permalink,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Archive,
    bool ShowOnFrontPage,
    string CapabilityType,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<TaxonomyDefinitionResponse> Taxonomies,
    IReadOnlyList<FieldDefinitionResponse> Fields,
    string PluginId);

/// <summary>一个内容状态。</summary>
/// <param name="Name">状态名。</param>
/// <param name="Label">显示名。</param>
/// <param name="IsPublic">前台是否可见。</param>
/// <param name="RequiredCapability">迁入该状态所需的能力；不限则省略。</param>
public sealed record ContentStatusDefinitionResponse(
    string Name,
    string Label,
    bool IsPublic,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RequiredCapability);

/// <summary>一个字段类型。</summary>
/// <param name="Name">类型名。</param>
/// <param name="Indexable">能否写入索引表（可查询与排序）。</param>
public sealed record FieldTypeDefinitionResponse(string Name, bool Indexable);

/// <summary>内容类型注册表的一次读取：类型、状态与字段类型。</summary>
/// <param name="Types">内容类型（缺省只给在后台出现的，<c>?all=true</c> 给全部）。</param>
/// <param name="Statuses">全部内容状态（各类型共用，所以只给一份）。</param>
/// <param name="FieldTypes">全部字段类型。</param>
public sealed record ContentTypesResponse(
    IReadOnlyList<ContentTypeDefinitionResponse> Types,
    IReadOnlyList<ContentStatusDefinitionResponse> Statuses,
    IReadOnlyList<FieldTypeDefinitionResponse> FieldTypes);

/// <summary>当前用户：用户字段加上他拥有的全部能力，后台按它决定菜单项与按钮是否出现。</summary>
/// <param name="Id">用户 ID。</param>
/// <param name="UserName">登录名。</param>
/// <param name="Email">邮箱。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Slug">slug。</param>
/// <param name="Bio">简介。</param>
/// <param name="Website">站点（个人网址）。</param>
/// <param name="AvatarMediaId">头像媒体 ID。</param>
/// <param name="Fields">字段值。</param>
/// <param name="Roles">角色。</param>
/// <param name="IsLockedOut">是否被锁定。</param>
/// <param name="Url">作者归档地址。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="UpdatedAt">修改时间。</param>
/// <param name="Version">并发版本。</param>
/// <param name="Capabilities">拥有的能力，已排序。</param>
public sealed record MeResponse(
    long Id,
    string UserName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Email,
    string DisplayName,
    string Slug,
    string? Bio,
    string? Website,
    long? AvatarMediaId,
    JsonObject Fields,
    IReadOnlyList<string> Roles,
    bool IsLockedOut,
    string Url,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version,
    IReadOnlyList<string> Capabilities)
{
    /// <summary>由用户响应与能力列表拼出。</summary>
    /// <param name="user">用户响应。</param>
    /// <param name="capabilities">能力，已排序。</param>
    /// <returns>DTO。</returns>
    public static MeResponse From(UserResponse user, IReadOnlyList<string> capabilities)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new MeResponse(
            user.Id,
            user.UserName,
            user.Email,
            user.DisplayName,
            user.Slug,
            user.Bio,
            user.Website,
            user.AvatarMediaId,
            user.Fields,
            user.Roles,
            user.IsLockedOut,
            user.Url,
            user.CreatedAt,
            user.UpdatedAt,
            user.Version,
            capabilities);
    }
}

/// <summary>一个角色（19「角色」）。</summary>
/// <param name="Name">角色名。</param>
/// <param name="Label">显示名。</param>
/// <param name="IsCore">是否核心预置角色（不能删）。</param>
/// <param name="Capabilities">授予的能力（含已不再注册的）。</param>
/// <param name="UserCount">在这个角色里的用户数。</param>
public sealed record RoleResponse(
    string Name,
    string Label,
    bool IsCore,
    IReadOnlyList<string> Capabilities,
    int UserCount);

/// <summary>一个能力的定义。</summary>
/// <param name="Name">能力名。</param>
/// <param name="Description">说明。</param>
/// <param name="DefaultRoles">核心角色建出来时默认授予的角色。</param>
/// <param name="PluginId">登记它的插件；核心为 <c>netpress</c>。</param>
public sealed record CapabilityResponse(
    string Name,
    string Description,
    IReadOnlyList<string> DefaultRoles,
    string PluginId);

/// <summary>一组能力（后台的能力矩阵按它分节）。</summary>
/// <param name="Id">分组标识。</param>
/// <param name="Label">分组显示名。</param>
/// <param name="Prefix">这一组能力名的共同前缀，如 <c>content:post:*</c>；没有共同前缀则省略。</param>
/// <param name="PluginId">登记这一组的插件；核心为 <c>netpress</c>。</param>
/// <param name="Capabilities">这一组的能力。</param>
public sealed record CapabilityGroupResponse(
    string Id,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Prefix,
    string PluginId,
    IReadOnlyList<CapabilityResponse> Capabilities);

/// <summary>新建角色的请求体。</summary>
public sealed class RoleCreateRequest
{
    /// <summary>角色名：小写字母开头，只含小写字母、数字、连字符。</summary>
    public string? Name { get; set; }

    /// <summary>显示名。</summary>
    public string? Label { get; set; }

    /// <summary>初始能力。</summary>
    public string[]? Capabilities { get; set; }

    /// <summary>从哪个角色复制能力（给了就用那个角色的能力，忽略 <see cref="Capabilities"/>）。</summary>
    public string? CopyFrom { get; set; }
}

/// <summary>改角色能力的请求体：按差集授予与收回；不在注册表里的能力保持不动。</summary>
public sealed class RoleUpdateRequest
{
    /// <summary>这个角色应当拥有的能力（已注册的那些）。</summary>
    public string[]? Capabilities { get; set; }
}

/// <summary>API 的 JSON 上下文：核心 DTO 源生成，其余（插件的类型、<see cref="JsonObject"/>）回退到反射。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RoleResponse))]
[JsonSerializable(typeof(RoleResponse[]))]
[JsonSerializable(typeof(CapabilityGroupResponse[]))]
[JsonSerializable(typeof(RoleCreateRequest))]
[JsonSerializable(typeof(RoleUpdateRequest))]
[JsonSerializable(typeof(ContentWriteRequest))]
[JsonSerializable(typeof(EditorNoteWriteRequest))]
[JsonSerializable(typeof(EditorNoteResponse))]
[JsonSerializable(typeof(PageResponse<EditorNoteUserResponse>))]
[JsonSerializable(typeof(PageResponse<EditorNoteResponse>))]
[JsonSerializable(typeof(ContentCountsResponse))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(SettingsPageResponse))]
[JsonSerializable(typeof(RevisionResponse))]
[JsonSerializable(typeof(PageResponse<RevisionResponse>))]
[JsonSerializable(typeof(PageResponse<RevisionHeaderResponse>))]
[JsonSerializable(typeof(TermResponse))]
[JsonSerializable(typeof(PageResponse<TermResponse>))]
[JsonSerializable(typeof(TermWriteRequest))]
[JsonSerializable(typeof(UserResponse))]
[JsonSerializable(typeof(MeResponse))]
[JsonSerializable(typeof(PageResponse<UserResponse>))]
[JsonSerializable(typeof(PageResponse<AuthorOptionResponse>))]
[JsonSerializable(typeof(UserWriteRequest))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(PasswordChangeRequest))]
[JsonSerializable(typeof(PasswordResetRequest))]
[JsonSerializable(typeof(TokenCreateRequest))]
[JsonSerializable(typeof(TokenResponse))]
[JsonSerializable(typeof(TokenResponse[]))]
[JsonSerializable(typeof(TokenCreatedResponse))]
[JsonSerializable(typeof(CsrfResponse))]
[JsonSerializable(typeof(MediaResponse))]
[JsonSerializable(typeof(HookCatalogEntryResponse[]))]
[JsonSerializable(typeof(WxrInspectionResponse))]
[JsonSerializable(typeof(WxrImportResponse))]
[JsonSerializable(typeof(Dictionary<string, WxrAuthorAssignmentRequest>))]
[JsonSerializable(typeof(PageResponse<MediaResponse>))]
[JsonSerializable(typeof(MediaUpdateRequest))]
[JsonSerializable(typeof(MediaDescriptionRequest))]
[JsonSerializable(typeof(MediaArtworkRequest))]
[JsonSerializable(typeof(MediaMonthResponse[]))]
[JsonSerializable(typeof(MediaEditRequest))]
[JsonSerializable(typeof(MediaImageCopyRequest))]
[JsonSerializable(typeof(MediaDefaultsResponse))]
[JsonSerializable(typeof(CommentResponse))]
[JsonSerializable(typeof(CommentResponse[]))]
[JsonSerializable(typeof(PageResponse<CommentResponse>))]
[JsonSerializable(typeof(CommentWriteRequest))]
[JsonSerializable(typeof(CommentStatusRequest))]
[JsonSerializable(typeof(MenuResponse))]
[JsonSerializable(typeof(MenuResponse[]))]
[JsonSerializable(typeof(ResolvedMenuItemResponse[]))]
[JsonSerializable(typeof(MenuLocationResponse[]))]
[JsonSerializable(typeof(Dictionary<string, long?>))]
[JsonSerializable(typeof(MenuWriteRequest))]
[JsonSerializable(typeof(SiteSettingsResponse))]
[JsonSerializable(typeof(SiteSettingsRequest))]
[JsonSerializable(typeof(SiteIdentityRequest))]
[JsonSerializable(typeof(GeneralSettingsResponse))]
[JsonSerializable(typeof(GeneralSettingsRequest))]
[JsonSerializable(typeof(ReadingSettingsResponse))]
[JsonSerializable(typeof(ReadingSettingsRequest))]
[JsonSerializable(typeof(DiscussionSettingsResponse))]
[JsonSerializable(typeof(DiscussionSettingsRequest))]
[JsonSerializable(typeof(MediaSettingsResponse))]
[JsonSerializable(typeof(MediaSettingsRequest))]
[JsonSerializable(typeof(PrivacySettingsResponse))]
[JsonSerializable(typeof(PrivacySettingsRequest))]
[JsonSerializable(typeof(SetupCheckResponse))]
[JsonSerializable(typeof(SetupRequest))]
[JsonSerializable(typeof(SetupResultResponse))]
[JsonSerializable(typeof(BlockDefinitionsResponse))]
[JsonSerializable(typeof(BlockRenderRequest))]
[JsonSerializable(typeof(BlockClipboardRequest))]
[JsonSerializable(typeof(BlockRenderResponse))]
[JsonSerializable(typeof(BlockBindingSourcesResponse))]
[JsonSerializable(typeof(BlockPaletteResponse))]
[JsonSerializable(typeof(PatternsResponse))]
[JsonSerializable(typeof(EmbedRequest))]
[JsonSerializable(typeof(EmbedResponse))]
[JsonSerializable(typeof(LinkPreviewRequest))]
[JsonSerializable(typeof(LinkPreviewResponse))]
[JsonSerializable(typeof(PageResponse<SearchHit>))]
[JsonSerializable(typeof(AdminSearchStatusResponse))]
[JsonSerializable(typeof(AdminSearchRebuildResponse))]
[JsonSerializable(typeof(AdminSearchTestRequest))]
[JsonSerializable(typeof(AdminSearchTestResponse))]
[JsonSerializable(typeof(PageResponse<NetPress.Routing.PageListEntry>))]
[JsonSerializable(typeof(PluginsResponse))]
[JsonSerializable(typeof(PluginInstallResponse))]
[JsonSerializable(typeof(PluginSourceInstallRequest))]
[JsonSerializable(typeof(PluginUrlInstallRequest))]
[JsonSerializable(typeof(PluginPackageResponse[]))]
[JsonSerializable(typeof(InstalledPluginResponse[]))]
[JsonSerializable(typeof(PluginUpdatesResponse))]
[JsonSerializable(typeof(PluginIncompatibleUpdateResponse))]
[JsonSerializable(typeof(PluginSwitchResponse))]
[JsonSerializable(typeof(PluginUpdateRequest))]
[JsonSerializable(typeof(PluginClaimSourceRequest))]
[JsonSerializable(typeof(PluginAutoUpdateRequest))]
[JsonSerializable(typeof(PluginSuspendRequest))]
[JsonSerializable(typeof(PluginDetailResponse))]
[JsonSerializable(typeof(DiagnosticsResponse))]
[JsonSerializable(typeof(DiagnosticsHealthResponse))]
[JsonSerializable(typeof(DiagnosticsHealthComponentResponse))]
[JsonSerializable(typeof(DiagnosticsShellResponse))]
[JsonSerializable(typeof(DiagnosticsHooksResponse))]
[JsonSerializable(typeof(DiagnosticsRegistryResponse[]))]
[JsonSerializable(typeof(DiagnosticsLoaderResponse))]
[JsonSerializable(typeof(DiagnosticsPluginsResponse))]
[JsonSerializable(typeof(ThemeResponse[]))]
[JsonSerializable(typeof(ThemeInstallResponse))]
[JsonSerializable(typeof(ThemeSourceInstallRequest))]
[JsonSerializable(typeof(ThemeUrlInstallRequest))]
[JsonSerializable(typeof(InstalledThemeResponse[]))]
[JsonSerializable(typeof(ThemeUpdatesResponse))]
[JsonSerializable(typeof(ThemeRequirementResponse[]))]
[JsonSerializable(typeof(ThemePreviewResponse))]
[JsonSerializable(typeof(TemplateOverrideResponse))]
[JsonSerializable(typeof(TemplateOverrideResponse[]))]
[JsonSerializable(typeof(TemplateWriteRequest))]
[JsonSerializable(typeof(ThemeFileResponse[]))]
[JsonSerializable(typeof(NavigationOverlayIndex))]
[JsonSerializable(typeof(NavigationOverlayRecord))]
[JsonSerializable(typeof(NavigationOverlayWriteRequest))]
[JsonSerializable(typeof(RegionResponse))]
[JsonSerializable(typeof(RegionResponse[]))]
[JsonSerializable(typeof(RegionWriteRequest))]
[JsonSerializable(typeof(ThemeOptionsResponse))]
[JsonSerializable(typeof(ThemeOptionsWriteRequest))]
[JsonSerializable(typeof(ThemeVariationResponse[]))]
[JsonSerializable(typeof(ThemeSettingsResponse))]
[JsonSerializable(typeof(BlockGlobalStylesWriteRequest))]
[JsonSerializable(typeof(NetPress.Themes.BlockGlobalStyleState))]
[JsonSerializable(typeof(SeparatorStylesWriteRequest))]
[JsonSerializable(typeof(NetPress.Themes.SeparatorStyleState))]
[JsonSerializable(typeof(ThemeSettingsWriteRequest))]
[JsonSerializable(typeof(DescriptorResponse))]
[JsonSerializable(typeof(JobResponse))]
[JsonSerializable(typeof(PageResponse<JobResponse>))]
[JsonSerializable(typeof(JobEnqueueRequest))]
[JsonSerializable(typeof(JobRunResponse))]
[JsonSerializable(typeof(AuditEntryResponse))]
[JsonSerializable(typeof(PageResponse<AuditEntryResponse>))]
[JsonSerializable(typeof(ContentTypesResponse))]
[JsonSerializable(typeof(ContentTypeDefinitionResponse))]
[JsonSerializable(typeof(TaxonomyDefinitionResponse[]))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonObject[]))]
[JsonSerializable(typeof(PageResponse<JsonObject>))]
[JsonSerializable(typeof(IconResponse))]
[JsonSerializable(typeof(IconResponse[]))]
[JsonSerializable(typeof(IconCollectionResponse))]
[JsonSerializable(typeof(IconCollectionResponse[]))]
public sealed partial class ApiJsonContext : JsonSerializerContext;
