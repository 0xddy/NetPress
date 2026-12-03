namespace NetPress.Data.Entities;

/// <summary>
/// 术语可查询字段的索引行 <c>term_field_index</c>：只有声明了可查询的术语字段才进这张表，按值类型落到对应列；
/// 普通读取术语时不碰它。多值字段一个值一行。
/// </summary>
public sealed class TermFieldIndexRecord
{
    /// <summary>行 ID。</summary>
    public long Id { get; set; }

    /// <summary>术语 ID（级联删除）。</summary>
    public long TermId { get; set; }

    /// <summary>所属术语导航属性，供新建术语与索引行在单次保存中原子写入。</summary>
    public TermRecord? Term { get; set; }

    /// <summary>分类法（冗余，便于按分类法 + 字段走索引）。</summary>
    public required string Taxonomy { get; set; }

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
