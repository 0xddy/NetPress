namespace NetPress.Hooks;

/// <summary>事件钩子处理器。</summary>
/// <typeparam name="TArgs">事件参数。</typeparam>
/// <param name="args">事件参数。</param>
/// <param name="context">执行上下文。</param>
/// <returns>完成任务。</returns>
public delegate ValueTask ActionHandler<in TArgs>(TArgs args, HookContext context);

/// <summary>同步过滤钩子处理器：收到上一个处理器给出的值，返回新值。</summary>
/// <typeparam name="TValue">被过滤的值。</typeparam>
/// <typeparam name="TArgs">附带参数。</typeparam>
/// <param name="value">当前值。</param>
/// <param name="args">附带参数。</param>
/// <returns>过滤后的值。</returns>
public delegate TValue FilterHandler<TValue, in TArgs>(TValue value, TArgs args);

/// <summary>异步过滤钩子处理器：比同步版多一个 <see cref="HookContext"/>，可以解析服务、做 I/O。</summary>
/// <typeparam name="TValue">被过滤的值。</typeparam>
/// <typeparam name="TArgs">附带参数。</typeparam>
/// <param name="value">当前值。</param>
/// <param name="args">附带参数。</param>
/// <param name="context">执行上下文。</param>
/// <returns>过滤后的值。</returns>
public delegate ValueTask<TValue> AsyncFilterHandler<TValue, in TArgs>(TValue value, TArgs args, HookContext context);

/// <summary>接管钩子处理器：返回 <see cref="Takeover.Handled{TResult}"/> 即接管，其余处理器与核心默认实现被跳过。</summary>
/// <typeparam name="TArgs">参数。</typeparam>
/// <typeparam name="TResult">结果。</typeparam>
/// <param name="args">参数。</param>
/// <param name="context">执行上下文。</param>
/// <returns>接管结果。</returns>
public delegate ValueTask<Takeover<TResult>> TakeoverHandler<in TArgs, TResult>(TArgs args, HookContext context);

/// <summary>以类的形式实现的事件处理器，从当前作用域解析，可以注入服务。</summary>
/// <typeparam name="TArgs">事件参数。</typeparam>
public interface IActionHandler<in TArgs>
{
    /// <summary>处理事件。</summary>
    /// <param name="args">事件参数。</param>
    /// <param name="context">执行上下文。</param>
    /// <returns>完成任务。</returns>
    ValueTask HandleAsync(TArgs args, HookContext context);
}
