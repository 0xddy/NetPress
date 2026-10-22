namespace NetPress.Data.Entities;

/// <summary>插件激活状态（表 <c>plugin_states</c>）：生命周期回调靠它判断首次、升级、停用。</summary>
public sealed class PluginStateRecord : ITimestamped
{
    /// <summary>插件 ID。</summary>
    public required string Id { get; set; }

    /// <summary>最近一次启用 / 升级到的版本。</summary>
    public required string Version { get; set; }

    /// <summary>首次启用时间。</summary>
    public DateTime FirstActivatedAt { get; set; }

    /// <summary>最近一次启用或升级时间。</summary>
    public DateTime ActivatedAt { get; set; }

    /// <summary>当前是否启用。</summary>
    public bool IsActive { get; set; }

    /// <summary>升级前的版本。</summary>
    public string? PreviousVersion { get; set; }

    /// <summary>熔断暂停时间。</summary>
    public DateTime? SuspendedAt { get; set; }

    /// <summary>暂停原因。</summary>
    public string? SuspendedReason { get; set; }

    /// <summary>自动更新。</summary>
    public bool AutoUpdate { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }
}

/// <summary>插件文档存储（表 <c>documents</c>）：（插件, 集合, 键）→ JSON，三个可选索引列。</summary>
public sealed class DocumentRecord : ITimestamped
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>所属插件。</summary>
    public required string PluginId { get; set; }

    /// <summary>集合。</summary>
    public required string Collection { get; set; }

    /// <summary>键。</summary>
    public required string Key { get; set; }

    /// <summary>文档 JSON。</summary>
    public required string Json { get; set; }

    /// <summary>索引 1。</summary>
    public string? Index1 { get; set; }

    /// <summary>索引 2。</summary>
    public string? Index2 { get; set; }

    /// <summary>索引 3。</summary>
    public string? Index3 { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }
}

/// <summary>共享存储里的插件包（多实例同步用）：包内容整段存库。</summary>
public sealed class PluginPackageRecord
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>插件 ID。</summary>
    public required string PluginId { get; set; }

    /// <summary>版本（规范化）。</summary>
    public required string Version { get; set; }

    /// <summary>SHA-256。</summary>
    public required string Sha256 { get; set; }

    /// <summary>来源。</summary>
    public required string Source { get; set; }

    /// <summary>签名者。</summary>
    public string? Signer { get; set; }

    /// <summary>签名指纹。</summary>
    public string? Fingerprint { get; set; }

    /// <summary>安装时间（UTC）。</summary>
    public DateTime InstalledAt { get; set; }

    /// <summary>大小（字节）。</summary>
    public long Length { get; set; }

    /// <summary>包内容。</summary>
    public required byte[] Content { get; set; }
}
