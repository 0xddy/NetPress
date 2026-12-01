namespace NetPress.Kernel.Plugins;

/// <summary>共享存储里的一个插件包（多实例部署：包存一份在数据库，各节点同步到本地安装目录）。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Version">版本（规范化字符串）。</param>
/// <param name="Sha256">包文件的 SHA-256（小写十六进制）。</param>
/// <param name="Source">来源（上传或插件源名）。</param>
/// <param name="Signer">签名者主题。</param>
/// <param name="Fingerprint">签名证书指纹。</param>
/// <param name="InstalledAt">安装时间。</param>
/// <param name="Length">包大小（字节）。</param>
public sealed record StoredPackageInfo(string Id, string Version, string Sha256, string Source, string? Signer, string? Fingerprint, DateTimeOffset InstalledAt, long Length);

/// <summary>插件包的共享存储端口（内核定义、数据层实现）。没有实现时就是单实例：包只在本地目录。</summary>
public interface IPluginPackageStore
{
    /// <summary>列出存着的包。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包的元数据。</returns>
    Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>读一个包的内容；没有返回 <see langword="null"/>。调用方负责释放流。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包内容。</returns>
    Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default);

    /// <summary>存一个包（同 ID 同版本覆盖）。</summary>
    /// <param name="info">元数据。</param>
    /// <param name="content">包内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default);

    /// <summary>删掉一个包（<paramref name="version"/> 为空删全部版本）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否删掉了至少一个。</returns>
    Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default);

    /// <summary>更新已存包的来源字段（用于管理员将历史 <c>upload</c> 包显式认领到命名源）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="source">新的命名源名称。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否更新到对应行。</returns>
    Task<bool> UpdateSourceAsync(string pluginId, string version, string source, CancellationToken cancellationToken = default) => Task.FromResult(false);
}

/// <summary>多节点共享插件包的代次历史（防止备份恢复误删本地包，并在覆盖包明确移除后触发其他节点清理收敛）。</summary>
public interface IPluginPackageSyncHistory
{
    /// <summary>确认共享库当前存在指定插件版本及摘要，返回其活动代次标识；不存在返回 <see langword="null"/>。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">规范化版本号。</param>
    /// <param name="sha256">包文件 SHA-256。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>活动代次标识。</returns>
    Task<Guid?> ObservePluginAsync(string pluginId, string version, string sha256, CancellationToken cancellationToken = default);

    /// <summary>确认指定代次已在当前共享库被明确移除，且该版本当前已不再存在于共享库中。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">规范化版本号。</param>
    /// <param name="generation">本地标记记录的代次标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>确认已移除时为 <see langword="true"/>。</returns>
    Task<bool> WasPluginRemovedAsync(string pluginId, string version, Guid generation, CancellationToken cancellationToken = default);

    /// <summary>返回共享插件包代次表的确定性变更令牌（用于 <c>ShellDescriptorWatcher</c> 独立检测包增删变化）；尚未建表时返回 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>确定性令牌。</returns>
    Task<string?> GetPluginGenerationTokenAsync(CancellationToken cancellationToken = default);
}
