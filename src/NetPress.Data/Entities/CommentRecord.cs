namespace NetPress.Data.Entities;

/// <summary>评论表 <c>comments</c>。</summary>
public sealed class CommentRecord : ITimestamped, IVersioned
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>所属内容。</summary>
    public long ContentId { get; set; }

    /// <summary>编辑器私有批注；普通评论的全局查询过滤器始终排除此类记录。</summary>
    public bool IsEditorNote { get; set; }

    /// <summary>回复的评论。</summary>
    public long? ParentId { get; set; }

    /// <summary>登录用户。</summary>
    public long? UserId { get; set; }

    /// <summary>作者显示名。</summary>
    public required string AuthorName { get; set; }

    /// <summary>作者邮箱。</summary>
    public string? AuthorEmail { get; set; }

    /// <summary>作者网址。</summary>
    public string? AuthorUrl { get; set; }

    /// <summary>正文（清洗过的受限 HTML）。</summary>
    public required string Body { get; set; }

    /// <summary>状态。</summary>
    public required string Status { get; set; }

    /// <summary>作者 IP。</summary>
    public string? AuthorIp { get; set; }

    /// <summary>IP 哈希。</summary>
    public string? IpHash { get; set; }

    /// <summary>浏览器用户代理（最长 254）。</summary>
    public string? AuthorUserAgent { get; set; }

    /// <summary>移进回收站或标为垃圾之前的状态。</summary>
    public string? StatusBefore { get; set; }

    /// <summary>字段值 JSON 对象。</summary>
    public required string Fields { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}

/// <summary>菜单表 <c>menus</c>。</summary>
public sealed class MenuRecord : ITimestamped, IVersioned
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>名字。</summary>
    public required string Name { get; set; }

    /// <summary>slug，唯一。</summary>
    public required string Slug { get; set; }

    /// <summary>挂的位置，JSON 字符串数组。</summary>
    public required string Locations { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}

/// <summary>菜单项表 <c>menu_items</c>。</summary>
public sealed class MenuItemRecord
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>所属菜单。</summary>
    public long MenuId { get; set; }

    /// <summary>父项。</summary>
    public long? ParentId { get; set; }

    /// <summary>同级顺序。</summary>
    public int SortOrder { get; set; }

    /// <summary>种类：content / term / url / custom。</summary>
    public required string Kind { get; set; }

    /// <summary>目标 ID。</summary>
    public long? TargetId { get; set; }

    /// <summary>地址。</summary>
    public string? Url { get; set; }

    /// <summary>标签。</summary>
    public required string Label { get; set; }

    /// <summary>title 属性。</summary>
    public string AttrTitle { get; set; } = "";

    /// <summary>在新标签页中打开。</summary>
    public bool OpenInNewTab { get; set; }

    /// <summary>CSS 类，空格分隔。</summary>
    public string CssClasses { get; set; } = "";

    /// <summary>链接关系（XFN），空格分隔。</summary>
    public string Xfn { get; set; } = "";

    /// <summary>描述。</summary>
    public string Description { get; set; } = "";

    /// <summary>字段值 JSON 对象。</summary>
    public required string Fields { get; set; }
}

/// <summary>媒体文件表 <c>media_files</c>：与 <c>media</c> 类型的内容一对一。</summary>
public sealed class MediaFileRecord
{
    /// <summary>内容 ID（主键、外键）。</summary>
    public long ContentId { get; set; }

    /// <summary>上传时的文件名（已清洗）。</summary>
    public required string FileName { get; set; }

    /// <summary>存储名。</summary>
    public required string Storage { get; set; }

    /// <summary>存储内路径。</summary>
    public required string Path { get; set; }

    /// <summary>类型。</summary>
    public required string MimeType { get; set; }

    /// <summary>字节数。</summary>
    public long Size { get; set; }

    /// <summary>宽。</summary>
    public int? Width { get; set; }

    /// <summary>高。</summary>
    public int? Height { get; set; }

    /// <summary>SHA-256。</summary>
    public required string Sha256 { get; set; }

    /// <summary>焦点 X（0–1）。</summary>
    public double? FocalX { get; set; }

    /// <summary>焦点 Y（0–1）。</summary>
    public double? FocalY { get; set; }

    /// <summary>替代文本。</summary>
    public string Alt { get; set; } = "";

    /// <summary>说明。</summary>
    public string? Caption { get; set; }

    /// <summary>派生尺寸 JSON 对象（尺寸名 → 路径、宽、高、类型）。</summary>
    public required string Variants { get; set; }

    /// <summary>「上传至」：挂在哪条内容下；那条内容删了置空。</summary>
    public long? AttachedTo { get; set; }

    /// <summary>编辑图片前的原件路径；没编辑过为 <see langword="null"/>。</summary>
    public string? OriginalPath { get; set; }
}
