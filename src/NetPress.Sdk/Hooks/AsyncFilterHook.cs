using System.Collections.Concurrent;

namespace NetPress.Hooks;

/// <summary>
/// 异步过滤钩子：值依次流过所有处理器，处理器可以解析服务、做 I/O。
/// 用于数据路径（保存前改写草稿、API 响应）。
/// </summary>
/// <typeparam name="TValue">被过滤的值。</typeparam>
/// <typeparam name="TArgs">附带参数。</typeparam>
public class AsyncFilterHook<TValue, TArgs> : HookKey
{
    /// <summary>声明一个异步过滤钩子。</summary>
    /// <param name="name">字符串名，如 <c>content.normalize</c>。</param>
    public AsyncFilterHook(string name)
        : base(name, null, null)
    {
    }

    private protected AsyncFilterHook(string name, HookKey parent, string key)
        : base(name, parent, key)
    {
    }
}

/// <summary>带键的异步过滤钩子。</summary>
/// <typeparam name="TValue">被过滤的值。</typeparam>
/// <typeparam name="TArgs">附带参数。</typeparam>
public sealed class KeyedAsyncFilterHook<TValue, TArgs> : AsyncFilterHook<TValue, TArgs>
{
    private readonly ConcurrentDictionary<string, AsyncFilterHook<TValue, TArgs>> _slots = new(StringComparer.Ordinal);

    /// <summary>声明一个带键的异步过滤钩子。</summary>
    /// <param name="name">字符串名。</param>
    public KeyedAsyncFilterHook(string name)
        : base(name)
    {
    }

    /// <summary>取得某个键的槽位。同一个键总是返回同一个实例。</summary>
    /// <param name="key">键。</param>
    /// <returns>该键的槽位。</returns>
    public AsyncFilterHook<TValue, TArgs> For(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetOrAdd(key, static (k, self) => new Slot(self, k), this);
    }

    /// <summary>只读解析：若该键已建立槽位则返回该槽位，否则直接返回整体钩子而不分配新序号。</summary>
    /// <param name="key">键。</param>
    /// <returns>已有槽位或整体钩子。</returns>
    public AsyncFilterHook<TValue, TArgs> Resolve(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetValueOrDefault(key) ?? this;
    }

    private sealed class Slot(KeyedAsyncFilterHook<TValue, TArgs> parent, string key) : AsyncFilterHook<TValue, TArgs>(parent.Name, parent, key);
}
