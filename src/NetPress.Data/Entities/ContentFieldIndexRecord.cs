namespace NetPress.Data.Entities;

/// <summary>
/// 可查询字段的索引行 <c>content_field_index</c>（17「字段存储与查询」）：只有声明了可查询的字段才进这张表，按值类型落到对应列；
/// 读取内容时不碰它。多值字段一个值一行。
/// </summary>
public sealed class ContentFieldIndexRecord
{
    /// <summary>行 ID。</summary>
    public long Id { get; set; }

    /// <summary>内容 ID（级联删除）。</summary>
    public long ContentId { get; set; }

    /// <summary>内容类型（冗余，便于按类型 + 字段走索引）。</summary>
    public required string Type { get; set; }

    /// <summary>字段名。</summary>
    public required string Field { get; set; }

    /// <summary>文本值。</summary>
    public string? ValueText { get; set; }

    /// <summary>数字值。</summary>
    public decimal? ValueNumber { get; set; }

    /// <summary>时间值（UTC）。</summary>
    public DateTime? ValueTime { get; set; }

    /// <summary>引用 ID。</summary>
    public long? ValueRef { get; set; }
}
