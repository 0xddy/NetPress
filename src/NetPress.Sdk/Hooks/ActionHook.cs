using System.Collections.Concurrent;

namespace NetPress.Hooks;

/// <summary>事件钩子：某事发生了。处理器异步执行，一个处理器出错不影响其他处理器。</summary>
/// <typeparam name="TArgs">事件参数，建议为 <see langword="record"/>。</typeparam>
public class ActionHook<TArgs> : HookKey
{
    /// <summary>声明一个事件钩子。</summary>
    /// <param name="name">字符串名，如 <c>content.saved</c>。</param>
    public ActionHook(string name)
        : base(name, null, null)
    {
    }

    private protected ActionHook(string name, HookKey parent, string key)
        : base(name, parent, key)
    {
    }
}

/// <summary>
/// 带键的事件钩子，对应 WordPress 的 <c>save_post_{type}</c> 这类动态钩子名。
/// 既能整体订阅，也能按键订阅；触发方只触发一次，调度器依次调用整体订阅者与该键的订阅者。
/// </summary>
/// <typeparam name="TArgs">事件参数。</typeparam>
public sealed class KeyedActionHook<TArgs> : ActionHook<TArgs>
{
    private readonly ConcurrentDictionary<string, ActionHook<TArgs>> _slots = new(StringComparer.Ordinal);

    /// <summary>声明一个带键的事件钩子。</summary>
    /// <param name="name">字符串名。</param>
    public KeyedActionHook(string name)
        : base(name)
    {
    }

    /// <summary>取得某个键的槽位。同一个键总是返回同一个实例，可安全缓存。</summary>
    /// <param name="key">键，如内容类型。</param>
    /// <returns>该键的槽位，可用于订阅和触发。</returns>
    public ActionHook<TArgs> For(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetOrAdd(key, static (k, self) => new Slot(self, k), this);
    }

    /// <summary>只读解析：若该键已建立槽位则返该槽位，否则直接返回整体钩子而不分配新序号。</summary>
    /// <param name="key">键，如设置名或内容类型。</param>
    /// <returns>已有槽位或整体钩子。</returns>
    public ActionHook<TArgs> Resolve(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetValueOrDefault(key) ?? this;
    }

    private sealed class Slot(KeyedActionHook<TArgs> parent, string key) : ActionHook<TArgs>(parent.Name, parent, key);
}
