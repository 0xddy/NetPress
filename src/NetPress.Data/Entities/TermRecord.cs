namespace NetPress.Data.Entities;

/// <summary>术语表 <c>terms</c>：分类法里的一个值。</summary>
public sealed class TermRecord : ITimestamped, IVersioned
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>对外引用用的 UUID v7。</summary>
    public Guid Uid { get; set; }

    /// <summary>分类法。</summary>
    public required string Taxonomy { get; set; }

    /// <summary>名称。</summary>
    public required string Name { get; set; }

    /// <summary>slug，同一分类法内唯一。</summary>
    public required string Slug { get; set; }

    /// <summary>描述。</summary>
    public string? Description { get; set; }

    /// <summary>父术语 ID。</summary>
    public long? ParentId { get; set; }

    /// <summary>字段值 JSON 对象。</summary>
    public required string Fields { get; set; }

    /// <summary>挂着的已发布内容数。</summary>
    public int Count { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}

/// <summary>关联表 <c>content_terms</c>：内容挂着哪些术语。</summary>
public sealed class ContentTermRecord
{
    /// <summary>内容 ID。</summary>
    public long ContentId { get; set; }

    /// <summary>术语 ID。</summary>
    public long TermId { get; set; }

    /// <summary>在该内容的同一分类法里的顺序。</summary>
    public int SortOrder { get; set; }
}

/// <summary>修订表 <c>content_revisions</c>：手动保存、发布与自动保存的快照。</summary>
public sealed class ContentRevisionRecord
{
    /// <summary>修订 ID，自增。</summary>
    public long Id { get; set; }

    /// <summary>所属内容。</summary>
    public long ContentId { get; set; }

    /// <summary>种类：<c>manual</c> / <c>publish</c> / <c>autosave</c>。</summary>
    public required string Kind { get; set; }

    /// <summary>保存者用户 ID。</summary>
    public long? AuthorId { get; set; }

    /// <summary>标题。</summary>
    public required string Title { get; set; }

    /// <summary>摘要。</summary>
    public string? Excerpt { get; set; }

    /// <summary>正文区块树 JSON。</summary>
    public required string Body { get; set; }

    /// <summary>字段值 JSON 对象。</summary>
    public required string Fields { get; set; }

    /// <summary>作者自定义文本字段的快照。</summary>
    public string CustomFields { get; set; } = "{}";

    /// <summary>创建时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>旧 slug 表 <c>content_slug_history</c>：slug 改过之后旧地址自动跳转。</summary>
public sealed class ContentSlugHistoryRecord
{
    /// <summary>行 ID，自增。</summary>
    public long Id { get; set; }

    /// <summary>现在的内容。</summary>
    public long ContentId { get; set; }

    /// <summary>内容类型。</summary>
    public required string Type { get; set; }

    /// <summary>旧 slug。</summary>
    public required string Slug { get; set; }

    /// <summary>改掉的时间（UTC）。</summary>
    public DateTime ChangedAt { get; set; }
}
