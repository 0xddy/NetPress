using NetPress.Contents;

namespace NetPress.Data.Entities;

/// <summary>
/// 内容表 <c>contents</c>：文章、页面、媒体、插件类型都在这里。正文是 JSON 区块树，字段值是 JSON 对象；
/// 可查询字段的索引表、修订、旧 slug 随阶段 3 加入。
/// </summary>
public sealed class ContentRecord : ITimestamped, IVersioned, IContentRow
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>对外引用用的 UUID v7。</summary>
    public Guid Uid { get; set; }

    /// <summary>可选的跨站导入来源键，不随作者重命名、调整 slug 或修订而变动。</summary>
    public string? ImportKey { get; set; }

    /// <summary>内容类型。</summary>
    public required string Type { get; set; }

    /// <summary>状态。</summary>
    public required string Status { get; set; }

    /// <summary>slug，同一类型内唯一。</summary>
    public required string Slug { get; set; }

    /// <summary>标题。</summary>
    public required string Title { get; set; }

    /// <summary>摘要。</summary>
    public string? Excerpt { get; set; }

    /// <summary>正文区块树 JSON。</summary>
    public required string Body { get; set; }

    /// <summary>字段值 JSON 对象。</summary>
    public required string Fields { get; set; }

    /// <summary>作者自定义文本字段 JSON 对象，值为有序字符串数组。</summary>
    public string CustomFields { get; set; } = "{}";

    /// <summary>特色图的媒体 ID。</summary>
    public long? FeaturedMediaId { get; set; }

    /// <summary>外部特色图地址。</summary>
    public string? FeaturedImageUrl { get; set; }

    /// <summary>外部特色图替代文本。</summary>
    public string? FeaturedImageAlt { get; set; }

    /// <summary>作者用户 ID。</summary>
    public long? AuthorId { get; set; }

    /// <summary>父内容 ID。</summary>
    public long? ParentId { get; set; }

    /// <summary>手动排序值。</summary>
    public int SortOrder { get; set; }

    /// <summary>访问密码；<see langword="null"/> 不保护。</summary>
    public string? Password { get; set; }

    /// <summary>置顶。</summary>
    public bool Sticky { get; set; }

    /// <summary>允许评论。</summary>
    public bool CommentsOpen { get; set; } = true;

    /// <summary>用户指定的模板名。</summary>
    public string? Template { get; set; }

    /// <summary>区域性。</summary>
    public required string Locale { get; set; }

    /// <summary>发布时间（UTC）。</summary>
    public DateTime? PublishedAt { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}
