using System.Collections.Concurrent;

namespace NetPress.Hooks;

/// <summary>
/// 同步过滤钩子：值依次流过所有处理器。用于渲染路径（标题、正文、区块输出、CSS class、模板候选）
/// 和查询构造。处理器没有 <see cref="HookContext"/>——热点路径不该在这里解析服务或做 I/O。
/// </summary>
/// <typeparam name="TValue">被过滤的值。</typeparam>
/// <typeparam name="TArgs">附带参数，建议为 <see langword="readonly record struct"/>，调用时不分配。</typeparam>
public class FilterHook<TValue, TArgs> : HookKey
{
    /// <summary>声明一个同步过滤钩子。</summary>
    /// <param name="name">字符串名，如 <c>content.title</c>。</param>
    public FilterHook(string name)
        : base(name, null, null)
    {
    }

    private protected FilterHook(string name, HookKey parent, string key)
        : base(name, parent, key)
    {
    }
}

/// <summary>带键的同步过滤钩子。</summary>
/// <typeparam name="TValue">被过滤的值。</typeparam>
/// <typeparam name="TArgs">附带参数。</typeparam>
public sealed class KeyedFilterHook<TValue, TArgs> : FilterHook<TValue, TArgs>
{
    private readonly ConcurrentDictionary<string, FilterHook<TValue, TArgs>> _slots = new(StringComparer.Ordinal);

    /// <summary>声明一个带键的同步过滤钩子。</summary>
    /// <param name="name">字符串名。</param>
    public KeyedFilterHook(string name)
        : base(name)
    {
    }

    /// <summary>取得某个键的槽位。同一个键总是返回同一个实例。</summary>
    /// <param name="key">键。</param>
    /// <returns>该键的槽位。</returns>
    public FilterHook<TValue, TArgs> For(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetOrAdd(key, static (k, self) => new Slot(self, k), this);
    }

    /// <summary>只读解析：若该键已建立槽位则返回该槽位，否则直接返回整体钩子而不分配新序号。</summary>
    /// <param name="key">键。</param>
    /// <returns>已有槽位或整体钩子。</returns>
    public FilterHook<TValue, TArgs> Resolve(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _slots.GetValueOrDefault(key) ?? this;
    }

    private sealed class Slot(KeyedFilterHook<TValue, TArgs> parent, string key) : FilterHook<TValue, TArgs>(parent.Name, parent, key);
}
