using System.Collections.Concurrent;

namespace NetPress.Hooks;

/// <summary>
/// 接管钩子：第一个声明「我处理了」的处理器给出结果，其余处理器和核心默认实现都被跳过。
/// 对应 WordPress 的 <c>pre_*</c> 短路过滤器，但是独立的钩子类型，语义明确。
/// 用于发邮件、外部 HTTP、请求拦截、读设置。
/// </summary>
/// <typeparam name="TArgs">参数。</typeparam>
/// <typeparam name="TResult">结果。</typeparam>
public class TakeoverHook<TArgs, TResult> : HookKey
{
    /// <summary>声明一个接管钩子。</summary>
    /// <param name="name">字符串名，如 <c>mail.send</c>。</param>
    public TakeoverHook(string name)
        : base(name, null, null)
    {
    }

    private protected TakeoverHook(string name, HookKey parent, string key)
        : base(name, parent, key)
    {
    }
}

/// <summary>带键的接管钩子。</summary>
/// <typeparam name="TArgs">参数。</typeparam>
/// <typeparam name="TResult">结果。</typeparam>
public sealed class KeyedTakeoverHook<TArgs, TResult> : TakeoverHook<TArgs, TResult>
{
    private readonly ConcurrentDictionary<string, TakeoverHook<TArgs, TResult>> _slots = new(StringComparer.Ordinal);

    /// <summary>声明一个带键的接管钩子。</summary>
    /// <param name="name">字符串名。</param>
    public KeyedTakeoverHook(string name)
        : base(name)
    {
    }

    /// <summary>取得某个键的槽位。同一个键总是返回同一个实例。</summary>
    /// <param name="key">键。</param>
    /// <returns>该键的槽位。</returns>
    public TakeoverHook<TArgs, TResult> For(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetOrAdd(key, static (k, self) => new Slot(self, k), this);
    }

    /// <summary>只读解析：若该键已建立槽位则返回该槽位，否则直接返回整体钩子而不分配新序号。</summary>
    /// <param name="key">键。</param>
    /// <returns>已有槽位或整体钩子。</returns>
    public TakeoverHook<TArgs, TResult> Resolve(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetValueOrDefault(key) ?? this;
    }

    private sealed class Slot(KeyedTakeoverHook<TArgs, TResult> parent, string key) : TakeoverHook<TArgs, TResult>(parent.Name, parent, key);
}
