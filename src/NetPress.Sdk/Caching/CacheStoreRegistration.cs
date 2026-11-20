namespace NetPress.Caching;

/// <summary>公布一个具名缓存存储。对象后端可参与默认选择，输出存储可供设置页列出。</summary>
/// <typeparam name="TStore">已在 Shell 中按同名登记的存储契约。</typeparam>
/// <param name="name">具名服务键。</param>
/// <param name="isConfigured">可选的本地配置状态。连接健康由调用存储的操作确定。</param>
public sealed class CacheStoreRegistration<TStore>(string name, Func<bool>? isConfigured = null) where TStore : class
{
    /// <summary>用于解析具名服务的键。</summary>
    public string Name { get; } = name;

    /// <summary>当前节点是否已有此存储的配置。</summary>
    public bool IsConfigured => isConfigured?.Invoke() ?? true;
}
