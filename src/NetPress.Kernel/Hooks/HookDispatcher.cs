using NetPress.Hooks;
using NetPress.Shells;

namespace NetPress.Kernel.Hooks;

/// <summary>
/// 请求 / 任务作用域里的 <see cref="IHooks"/>：把当前作用域的服务与 Shell 描述交给钩子表。
/// 同步 Filter 直接转发，不分配；异步钩子只在有处理器时才创建 <see cref="HookContext"/>。
/// </summary>
public sealed class HookDispatcher : IHooks
{
    private readonly HookTable _table;
    private readonly IServiceProvider _services;
    private readonly ShellDescriptor _shell;

    /// <summary>创建调度器。</summary>
    /// <param name="table">本 Shell 的钩子表。</param>
    /// <param name="services">当前作用域的服务提供者。</param>
    /// <param name="shell">当前 Shell 的描述。</param>
    public HookDispatcher(HookTable table, IServiceProvider services, ShellDescriptor shell)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(shell);
        _table = table;
        _services = services;
        _shell = shell;
    }

    /// <inheritdoc />
    public ValueTask DoAsync<TArgs>(ActionHook<TArgs> hook, TArgs args, CancellationToken cancellationToken = default) =>
        _table.DoAsync(hook, args, _services, _shell, cancellationToken);

    /// <inheritdoc />
    public TValue Apply<TValue, TArgs>(FilterHook<TValue, TArgs> hook, TValue value, TArgs args) =>
        _table.Apply(hook, value, args);

    /// <inheritdoc />
    public ValueTask<TValue> ApplyAsync<TValue, TArgs>(AsyncFilterHook<TValue, TArgs> hook, TValue value, TArgs args, CancellationToken cancellationToken = default) =>
        _table.ApplyAsync(hook, value, args, _services, _shell, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Takeover<TResult>> TakeoverAsync<TArgs, TResult>(TakeoverHook<TArgs, TResult> hook, TArgs args, CancellationToken cancellationToken = default) =>
        _table.TakeoverAsync(hook, args, _services, _shell, cancellationToken);

    /// <inheritdoc />
    public bool HasHandlers(HookKey hook) => _table.HasHandlers(hook);
}
