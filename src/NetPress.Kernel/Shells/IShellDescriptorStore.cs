using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>站点描述的持久化。数据层实现；候选构建成功后先写库再切换，其他实例靠版本号轮询跟上。</summary>
public interface IShellDescriptorStore
{
    /// <summary>读取站点描述；还没有（尚未安装）时为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>描述。</returns>
    Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>只读版本号，轮询用；没有描述时为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本号。</returns>
    Task<long?> GetVersionAsync(CancellationToken cancellationToken = default);

    /// <summary>保存描述。<see cref="ShellDescriptor.Version"/> 必须恰好是当前版本 + 1（没有描述时为 1），否则视为并发冲突。</summary>
    /// <param name="descriptor">描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    /// <exception cref="ShellDescriptorConflictException">版本号不连续：别人先改了。</exception>
    Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default);

    /// <summary>是否支持在同一数据库事务内原子提交站点描述与插件更新状态变更（观察期/坏版本抑制）。</summary>
    bool SupportsAtomicPluginStateMutation => false;

    /// <summary>保存站点描述并（在支持时）同事务提交插件观察期/坏版本抑制状态变更。</summary>
    /// <param name="descriptor">描述。</param>
    /// <param name="updateMutation">可选的插件更新状态变更。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task SaveAsync(ShellDescriptor descriptor, Plugins.PluginUpdateStateMutation? updateMutation, CancellationToken cancellationToken = default) =>
        SaveAsync(descriptor, cancellationToken);
}

/// <summary>保存站点描述时版本号不连续：另一个进程或实例先改了，调用方应重新读取再改。</summary>
public sealed class ShellDescriptorConflictException : Exception
{
    /// <summary>创建异常。</summary>
    public ShellDescriptorConflictException()
        : base("站点描述已被别人修改，请重新读取后再改")
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public ShellDescriptorConflictException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ShellDescriptorConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下版本。</summary>
    /// <param name="expected">期望的当前版本。</param>
    /// <param name="actual">实际的当前版本。</param>
    public ShellDescriptorConflictException(long expected, long? actual)
        : base($"站点描述的当前版本是 {actual?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "（无）"}，不是期望的 {expected}；请重新读取后再改")
    {
        Expected = expected;
        Actual = actual;
    }

    /// <summary>期望的当前版本。</summary>
    public long Expected { get; }

    /// <summary>实际的当前版本。</summary>
    public long? Actual { get; }
}
