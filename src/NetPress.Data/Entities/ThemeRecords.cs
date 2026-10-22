namespace NetPress.Data.Entities;

/// <summary>用户保存的模板覆盖（表 <c>theme_templates</c>）：五层查找的第一层。</summary>
public sealed class ThemeTemplateRecord : ITimestamped, IVersioned
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>主题 ID。</summary>
    public required string ThemeId { get; set; }

    /// <summary>主题包内的相对路径。</summary>
    public required string Path { get; set; }

    /// <summary>模板内容。</summary>
    public required string Content { get; set; }

    /// <summary>创建时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>更新时间（UTC）。</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>并发版本。</summary>
    public int Version { get; set; }
}

/// <summary>区域里用户放置的区块（表 <c>theme_regions</c>）。</summary>
public sealed class ThemeRegionRecord : ITimestamped, IVersioned
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>主题 ID。</summary>
    public required string ThemeId { get; set; }

    /// <summary>区域名。</summary>
    public required string Region { get; set; }

    /// <summary>区块树 JSON。</summary>
    public required string Body { get; set; }

    /// <summary>创建时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>更新时间（UTC）。</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>并发版本。</summary>
    public int Version { get; set; }
}
