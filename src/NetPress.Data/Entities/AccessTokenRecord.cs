namespace NetPress.Data.Entities;

/// <summary>个人访问令牌（表 <c>access_tokens</c>，19「用户数据」）：只存哈希。</summary>
public sealed class AccessTokenRecord
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>所属用户。</summary>
    public long UserId { get; set; }

    /// <summary>名字。</summary>
    public required string Name { get; set; }

    /// <summary>可识别前缀（明文）。</summary>
    public required string Prefix { get; set; }

    /// <summary>整段令牌的 SHA-256（十六进制）。</summary>
    public required string Hash { get; set; }

    /// <summary>能力范围（JSON 数组）；<see langword="null"/> 不限。</summary>
    public string? Scopes { get; set; }

    /// <summary>过期时间（UTC）。</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>最后使用时间（UTC）。</summary>
    public DateTime? LastUsedAt { get; set; }

    /// <summary>创建时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>吊销时间（UTC）。</summary>
    public DateTime? RevokedAt { get; set; }
}
