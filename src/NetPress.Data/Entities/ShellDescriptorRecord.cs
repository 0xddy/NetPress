namespace NetPress.Data.Entities;

/// <summary>
/// 站点描述的持久化形式：启用的插件及版本、当前主题、描述版本号。只有一行（<see cref="SingletonId"/>）。
/// 相当于 WordPress 的 <c>active_plugins</c> 选项；多实例时各节点比较 <see cref="Version"/> 决定是否重建 Shell。
/// </summary>
public sealed class ShellDescriptorRecord : ITimestamped
{
    /// <summary>唯一一行的主键值。</summary>
    public const int SingletonId = 1;

    /// <summary>主键，始终为 <see cref="SingletonId"/>。</summary>
    public int Id { get; set; } = SingletonId;

    /// <summary>描述版本号，每次变更递增。</summary>
    public long Version { get; set; }

    /// <summary>启用的插件及版本，JSON 数组：<c>[{"id":"netpress.posts","version":"0.1.0"}]</c>。</summary>
    public required string Plugins { get; set; }

    /// <summary>当前主题 ID；无头模式为 <see langword="null"/>。</summary>
    public string? Theme { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }
}
