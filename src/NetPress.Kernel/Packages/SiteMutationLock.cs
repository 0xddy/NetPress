using System.Runtime.CompilerServices;
using NetPress.Plugins;

namespace NetPress.Kernel.Packages;

/// <summary>
/// 由 <see cref="SiteMutationLock"/> 签发的活动写锁凭据：
/// 仅在 <see cref="SiteMutationLock.ExecuteAsync"/> 作用域生命周期内有效，释放后立即失效，防止外部伪造或越界调用锁内同步方法。
/// </summary>
public sealed class SiteMutationLease
{
    private volatile bool _active = true;

    internal SiteMutationLease(SiteMutationLock owner)
    {
        Owner = owner;
    }

    internal SiteMutationLock Owner { get; }

    /// <summary>校验凭据是否属于期望的锁实例且仍在活动窗口内。</summary>
    /// <param name="expectedOwner">期望持锁者。</param>
    public void ThrowIfInvalid(SiteMutationLock expectedOwner)
    {
        ArgumentNullException.ThrowIfNull(expectedOwner);
        if (!_active || !ReferenceEquals(Owner, expectedOwner))
        {
            throw new InvalidOperationException("站点写锁凭据无效或已释放，不能调用需要持锁的内部同步操作。");
        }
    }

    internal void Deactivate() => _active = false;
}

/// <summary>
/// 单站点写协调锁（宿主单例）：先取进程内局部互斥信号量（保证每节点最多仅占用一条数据库连接排队等待分布式锁），
/// 再获取跨节点分布式写锁 <c>netpress:site-mutation</c>；同时提供回调重入快速拒绝，避免钩子或事件内嵌套自锁。
/// </summary>
public sealed class SiteMutationLock : IDisposable
{
    /// <summary>跨节点共享的站点写锁名称。</summary>
    public const string LockName = "netpress:site-mutation";

    /// <summary>获取站点写锁的默认总等待上限，防止低连接池或慢操作下无限排队。</summary>
    public static readonly TimeSpan DefaultAcquireTimeout = TimeSpan.FromSeconds(60);

    private static readonly ConditionalWeakTable<IDistributedLock, SiteMutationLock> SharedByDistributedLock = new();
    private static readonly AsyncLocal<GuardState?> ReloadCallbackGuard = new();

    private readonly AsyncLocal<GuardState?> _mutationGuard = new();
    private readonly SemaphoreSlim _local = new(1, 1);
    private readonly IDistributedLock _distributed;
    private readonly TimeSpan _acquireTimeout;
    private int _disposed;

    /// <summary>创建站点写锁协调器。</summary>
    /// <param name="distributed">底层分布式锁。</param>
    /// <param name="acquireTimeout">单次获取锁（进程内队列 + 分布式咨询锁）的最大等待时长。</param>
    public SiteMutationLock(IDistributedLock distributed, TimeSpan? acquireTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(distributed);
        if (acquireTimeout is { } timeout)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        }

        _distributed = distributed;
        _acquireTimeout = acquireTimeout ?? DefaultAcquireTimeout;
    }

    /// <summary>为仅传入 <see cref="IDistributedLock"/> 的兼容旧构造函数复用同一进程内协调器。</summary>
    internal static SiteMutationLock For(IDistributedLock distributed)
    {
        ArgumentNullException.ThrowIfNull(distributed);
        return SharedByDistributedLock.GetValue(distributed, static d => new SiteMutationLock(d));
    }

    /// <summary>在站点写锁保护下执行临界区变更，并返回结果；若当前异步链路正处于站点写锁或 Shell 重建回调内，立即拒绝。</summary>
    /// <typeparam name="T">返回值类型。</typeparam>
    /// <param name="operation">操作名称（用于异常诊断）。</param>
    /// <param name="action">持锁期间执行的异步操作。</param>
    /// <param name="cancellationToken">取消等待或前置校验的令牌。</param>
    /// <returns>操作结果。</returns>
    public async Task<T> ExecuteAsync<T>(
        string operation,
        Func<SiteMutationLease, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ThrowIfReentrant(operation);

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(_acquireTimeout);

        var localAcquired = false;
        IAsyncDisposable? remote = null;
        try
        {
            await _local.WaitAsync(waitCts.Token).ConfigureAwait(false);
            localAcquired = true;
            remote = await _distributed.AcquireAsync(LockName, waitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (waitCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            if (localAcquired)
            {
                _local.Release();
            }

            throw new TimeoutException($"等待站点写锁超时（超过 {_acquireTimeout.TotalSeconds:0.#} 秒），未能执行「{operation}」。", ex);
        }
        catch
        {
            if (localAcquired)
            {
                _local.Release();
            }

            throw;
        }

        var lease = new SiteMutationLease(this);
        var previous = _mutationGuard.Value;
        var guard = new GuardState(operation, this);
        _mutationGuard.Value = guard;
        try
        {
            return await action(lease, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lease.Deactivate();
            guard.Deactivate();
            _mutationGuard.Value = previous;
            try
            {
                if (remote is not null)
                {
                    await remote.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _local.Release();
            }
        }
    }

    /// <summary>在站点写锁保护下执行无返回值临界区变更。</summary>
    /// <param name="operation">操作名称。</param>
    /// <param name="action">持锁期间执行的异步操作。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task ExecuteAsync(
        string operation,
        Func<SiteMutationLease, CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return ExecuteAsync<bool>(
            operation,
            async (lease, ct) =>
            {
                await action(lease, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken);
    }

    /// <summary>在隔离执行上下文下调度脱离当前回调调用链的后台任务，避免误继承外层重入守卫。</summary>
    /// <param name="work">后台异步任务。</param>
    /// <returns>任务句柄。</returns>
    public static Task RunDetached(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(work);
        }
    }

    /// <summary>标记当前异步调用链正持有 Shell 重建锁并在执行构建/生命周期/通知回调，禁止在回调内重入任何站点写锁。</summary>
    internal static IDisposable EnterReloadCallbackGuard(string operation)
    {
        var previous = ReloadCallbackGuard.Value;
        var guard = new GuardState(operation, owner: null);
        ReloadCallbackGuard.Value = guard;
        return new GuardScope(guard, previous);
    }

    private void ThrowIfReentrant(string operation)
    {
        if (_mutationGuard.Value is { Active: true } activeMutation && ReferenceEquals(activeMutation.Owner, this))
        {
            throw new InvalidOperationException($"当前异步上下文已持有站点写锁（{activeMutation.Operation}），不能在回调或钩子内嵌套执行「{operation}」。");
        }

        if (ReloadCallbackGuard.Value is { Active: true } activeReload)
        {
            throw new InvalidOperationException($"当前异步上下文正在执行 Shell 重建回调（{activeReload.Operation}），不能嵌套执行「{operation}」。");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _local.Dispose();
    }

    private sealed class GuardState(string operation, SiteMutationLock? owner)
    {
        private volatile bool _active = true;

        public string Operation { get; } = operation;

        public SiteMutationLock? Owner { get; } = owner;

        public bool Active => _active;

        public void Deactivate() => _active = false;
    }

    private sealed class GuardScope(GuardState current, GuardState? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            current.Deactivate();
            ReloadCallbackGuard.Value = previous;
        }
    }
}
