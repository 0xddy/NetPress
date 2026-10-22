namespace NetPress.Data.Entities;

/// <summary>
/// 设置：每组设置一行，键是设置 ID（如 <c>acme.events</c>），值是 JSON。
/// 相当于 WordPress 的 <c>options</c> 表，但有类型、有校验、有归属；Shell 构建时整体读入内存。
/// </summary>
public sealed class SettingRecord : ITimestamped, IVersioned
{
    /// <summary>设置 ID，主键。</summary>
    public required string Key { get; set; }

    /// <summary>JSON 值。PostgreSQL 为 <c>jsonb</c>，SQLite 为 <c>TEXT</c>。</summary>
    public required string Value { get; set; }

    /// <summary>归属的插件 ID；核心设置为 <see langword="null"/>。</summary>
    public string? Owner { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}
