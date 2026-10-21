namespace NetPress.Hooks;

/// <summary>触发钩子。运行期无锁读取冻结后的钩子表；没有处理器时调用接近零开销。</summary>
public interface IHooks
{
    /// <summary>触发事件。</summary>
    /// <typeparam name="TArgs">事件参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。带键槽位会依次调用整体订阅者与该键的订阅者。</param>
    /// <param name="args">事件参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask DoAsync<TArgs>(ActionHook<TArgs> hook, TArgs args, CancellationToken cancellationToken = default);

    /// <summary>应用同步过滤器。</summary>
    /// <typeparam name="TValue">被过滤的值。</typeparam>
    /// <typeparam name="TArgs">附带参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="value">初始值。</param>
    /// <param name="args">附带参数。</param>
    /// <returns>过滤后的值；没有处理器时原样返回。</returns>
    TValue Apply<TValue, TArgs>(FilterHook<TValue, TArgs> hook, TValue value, TArgs args);

    /// <summary>应用异步过滤器。</summary>
    /// <typeparam name="TValue">被过滤的值。</typeparam>
    /// <typeparam name="TArgs">附带参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="value">初始值。</param>
    /// <param name="args">附带参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>过滤后的值。</returns>
    ValueTask<TValue> ApplyAsync<TValue, TArgs>(AsyncFilterHook<TValue, TArgs> hook, TValue value, TArgs args, CancellationToken cancellationToken = default);

    /// <summary>尝试接管。</summary>
    /// <typeparam name="TArgs">参数。</typeparam>
    /// <typeparam name="TResult">结果。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="args">参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>第一个接管者的结果；没有接管者时 <see cref="Takeover{TResult}.Handled"/> 为 <see langword="false"/>。</returns>
    ValueTask<Takeover<TResult>> TakeoverAsync<TArgs, TResult>(TakeoverHook<TArgs, TResult> hook, TArgs args, CancellationToken cancellationToken = default);

    /// <summary>是否有处理器。参数构造很贵时先判断。</summary>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <returns>有任何处理器时为 <see langword="true"/>。</returns>
    bool HasHandlers(HookKey hook);
}
