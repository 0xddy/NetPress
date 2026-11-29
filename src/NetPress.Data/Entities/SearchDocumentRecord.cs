namespace NetPress.Data.Entities;

/// <summary>
/// 全文检索派生索引行 <c>search_documents</c>：保存单篇可检索内容的规范化元数据、跨三库编码词元与摘要纯文本；
/// 属于运维派生表，不触发公开页面缓存与 MySQL 写版本推进。
/// </summary>
public sealed class SearchDocumentRecord
{
    /// <summary>内容 ID（主键，级联删除）。</summary>
    public long ContentId { get; set; }

    /// <summary>内容类型。</summary>
    public required string Type { get; set; }

    /// <summary>内容状态（<c>published</c> 或 <c>private</c>）。</summary>
    public required string Status { get; set; }

    /// <summary>区域性标识。</summary>
    public required string Locale { get; set; }

    /// <summary>URL 别名。</summary>
    public required string Slug { get; set; }

    /// <summary>原始标题（供联想建议与摘要兜底展示）。</summary>
    public required string Title { get; set; }

    /// <summary>作者 ID。</summary>
    public long? AuthorId { get; set; }

    /// <summary>是否受密码保护。</summary>
    public bool IsProtected { get; set; }

    /// <summary>是否置顶。</summary>
    public bool Sticky { get; set; }

    /// <summary>发布时间（UTC）。</summary>
    public DateTime? PublishedAt { get; set; }

    /// <summary>更新时间（UTC）。</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>内容并发版本号。</summary>
    public int ContentVersion { get; set; }

    /// <summary>编码后的标题词元串。</summary>
    public required string TitleTokens { get; set; }

    /// <summary>编码后的分类标签与作者名词元串。</summary>
    public required string TermsTokens { get; set; }

    /// <summary>编码后的摘要词元串（受保护内容为空）。</summary>
    public required string ExcerptTokens { get; set; }

    /// <summary>编码后的正文与扩展字段词元串（受保护内容为空）。</summary>
    public required string BodyTokens { get; set; }

    /// <summary>干净纯文本预览（供命中片段提取，受保护内容为空）。</summary>
    public required string PlainText { get; set; }

    /// <summary>最后写入索引时间（UTC）。</summary>
    public DateTime IndexedAt { get; set; }
}
