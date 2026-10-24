namespace NetPress.Data.Entities;

/// <summary>审计日志表 <c>audit_log</c>（35 P26）：只追加，不改不删。</summary>
public sealed class AuditRecord
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>发生时间（UTC）。</summary>
    public DateTime At { get; set; }

    /// <summary>动作人的用户 ID；系统为 <see langword="null"/>。</summary>
    public long? UserId { get; set; }

    /// <summary>动作人的登录名；系统为空串。</summary>
    public required string UserName { get; set; }

    /// <summary>动作（<c>create</c> / <c>update</c> / <c>login</c>……）。</summary>
    public required string Action { get; set; }

    /// <summary>对象类型（<c>content:post</c> / <c>user</c> / <c>settings</c>……）。</summary>
    public required string ObjectType { get; set; }

    /// <summary>对象 ID。</summary>
    public string? ObjectId { get; set; }

    /// <summary>对象标题。</summary>
    public string? ObjectTitle { get; set; }

    /// <summary>一句话摘要。</summary>
    public required string Summary { get; set; }

    /// <summary>详情 JSON。PostgreSQL 为 <c>jsonb</c>，SQLite 为 <c>TEXT</c>。</summary>
    public string? Details { get; set; }

    /// <summary>来源 IP。</summary>
    public string? Ip { get; set; }
}
