namespace NetPress.Hooks;

/// <summary>
/// 钩子注册器。只在 Shell 构建期（<see cref="Plugin.Configure"/>）可用，之后钩子表冻结。
/// 处理器 ID 自动加上插件前缀：<c>{插件ID}.{名字}</c>；没给 ID 的处理器会生成一个，但别人无法引用它。
/// </summary>
public interface IHookRegistrar
{
    /// <summary>订阅事件。</summary>
    /// <typeparam name="TArgs">事件参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="handler">处理器。</param>
    /// <param name="priority">优先级，越小越早。</param>
    /// <param name="id">处理器名字，对外有意义的行为都应该起名。</param>
    /// <param name="before">必须排在这些处理器（完整 ID）之前。</param>
    /// <param name="after">必须排在这些处理器（完整 ID）之后。</param>
    void On<TArgs>(
        ActionHook<TArgs> hook,
        ActionHandler<TArgs> handler,
        int priority = HookPriority.Default,
        string? id = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null);

    /// <summary>以处理器类订阅事件；处理器从当前作用域解析，可以注入服务。</summary>
    /// <typeparam name="TArgs">事件参数。</typeparam>
    /// <typeparam name="THandler">处理器类型。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="priority">优先级。</param>
    /// <param name="id">处理器名字；默认为类型名。</param>
    /// <param name="before">必须排在这些处理器之前。</param>
    /// <param name="after">必须排在这些处理器之后。</param>
    void On<TArgs, THandler>(
        ActionHook<TArgs> hook,
        int priority = HookPriority.Default,
        string? id = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null)
        where THandler : class, IActionHandler<TArgs>;

    /// <summary>注册同步过滤器。</summary>
    /// <typeparam name="TValue">被过滤的值。</typeparam>
    /// <typeparam name="TArgs">附带参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="handler">处理器。</param>
    /// <param name="priority">优先级。</param>
    /// <param name="id">处理器名字。</param>
    /// <param name="before">必须排在这些处理器之前。</param>
    /// <param name="after">必须排在这些处理器之后。</param>
    void Filter<TValue, TArgs>(
        FilterHook<TValue, TArgs> hook,
        FilterHandler<TValue, TArgs> handler,
        int priority = HookPriority.Default,
        string? id = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null);

    /// <summary>注册异步过滤器。</summary>
    /// <typeparam name="TValue">被过滤的值。</typeparam>
    /// <typeparam name="TArgs">附带参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="handler">处理器。</param>
    /// <param name="priority">优先级。</param>
    /// <param name="id">处理器名字。</param>
    /// <param name="before">必须排在这些处理器之前。</param>
    /// <param name="after">必须排在这些处理器之后。</param>
    void FilterAsync<TValue, TArgs>(
        AsyncFilterHook<TValue, TArgs> hook,
        AsyncFilterHandler<TValue, TArgs> handler,
        int priority = HookPriority.Default,
        string? id = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null);

    /// <summary>注册接管处理器。</summary>
    /// <typeparam name="TArgs">参数。</typeparam>
    /// <typeparam name="TResult">结果。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="handler">处理器。</param>
    /// <param name="priority">优先级。</param>
    /// <param name="id">处理器名字。</param>
    /// <param name="before">必须排在这些处理器之前。</param>
    /// <param name="after">必须排在这些处理器之后。</param>
    void Takeover<TArgs, TResult>(
        TakeoverHook<TArgs, TResult> hook,
        TakeoverHandler<TArgs, TResult> handler,
        int priority = HookPriority.Default,
        string? id = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null);

    /// <summary>
    /// 摘掉别人的处理器（包括核心的），在冻结前统一生效，与注册先后无关；目标不存在只告警。
    /// </summary>
    /// <param name="handlerId">完整处理器 ID，如 <c>netpress.posts.auto-excerpt</c>。</param>
    void Remove(string handlerId);
}
