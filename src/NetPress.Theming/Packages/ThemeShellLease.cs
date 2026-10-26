namespace NetPress.Theming.Packages;

/// <summary>
/// 每个 Shell 一份的租约（Shell 容器里的单例，随容器释放）：主题安装器在换版本前从当前 Shell 取它，等它释放
/// （旧 Shell 回收完：运行时的文件提供者与监视器都关了、请求排空了）再卸载旧程序集上下文、删旧版本目录。
/// 本身不引用 Shell，拿着它不妨碍旧 Shell 被回收。
/// </summary>
public sealed class ThemeShellLease : IDisposable
{
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Shell 容器释放时完成。</summary>
    public Task Released => _released.Task;

    /// <inheritdoc />
    public void Dispose() => _released.TrySetResult();
}
