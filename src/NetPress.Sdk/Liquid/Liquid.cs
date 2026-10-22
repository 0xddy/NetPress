using NetPress.Routing;

namespace NetPress.Liquid;

/// <summary>过滤器或标签拿到的参数：位置参数与具名参数，值已经换成普通 CLR 值（字符串、数字、布尔、列表、字典、视图模型）。</summary>
public sealed class LiquidArguments
{
    /// <summary>没有参数。</summary>
    public static LiquidArguments Empty { get; } = new([], new Dictionary<string, object?>(StringComparer.Ordinal));

    /// <summary>创建。</summary>
    /// <param name="positional">位置参数。</param>
    /// <param name="named">具名参数。</param>
    public LiquidArguments(IReadOnlyList<object?> positional, IReadOnlyDictionary<string, object?> named)
    {
        ArgumentNullException.ThrowIfNull(positional);
        ArgumentNullException.ThrowIfNull(named);
        Positional = positional;
        Named = named;
    }

    /// <summary>位置参数，按书写顺序。</summary>
    public IReadOnlyList<object?> Positional { get; }

    /// <summary>具名参数（<c>name: value</c>）。</summary>
    public IReadOnlyDictionary<string, object?> Named { get; }

    /// <summary>第 <paramref name="index"/> 个位置参数；没有为 <see langword="null"/>。</summary>
    /// <param name="index">序号。</param>
    public object? this[int index] => index >= 0 && index < Positional.Count ? Positional[index] : null;

    /// <summary>具名参数；没有为 <see langword="null"/>。</summary>
    /// <param name="name">名字。</param>
    public object? this[string name] => Named.GetValueOrDefault(name);

    /// <summary>某个参数的字符串形式：先找具名，再按位置。</summary>
    /// <param name="name">名字。</param>
    /// <param name="index">位置。</param>
    /// <returns>字符串；没有为 <see langword="null"/>。</returns>
    public string? Text(string name, int index = -1) => (this[name] ?? this[index])?.ToString();

    /// <summary>某个整数参数：先找具名，再按位置；数字、数字字符串都认，没有或不是整数给 <paramref name="fallback"/>。</summary>
    /// <param name="name">名字。</param>
    /// <param name="fallback">缺省值。</param>
    /// <param name="index">位置。</param>
    /// <returns>整数。</returns>
    public int Number(string name, int fallback, int index = -1) => (this[name] ?? this[index]) switch
    {
        int value => value,
        long value when value is >= int.MinValue and <= int.MaxValue => (int)value,
        decimal value when value == Math.Truncate(value) && value is >= int.MinValue and <= int.MaxValue => (int)value,
        double value when value == Math.Truncate(value) && value is >= int.MinValue and <= int.MaxValue => (int)value,
        string text when int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) => value,
        _ => fallback,
    };
}

/// <summary>过滤器与标签执行时能拿到的环境。</summary>
public sealed class LiquidContext
{
    /// <summary>本次请求的服务作用域；不在请求里渲染（命令行、测试直接渲染字符串）时为 <see langword="null"/>。</summary>
    public IServiceProvider? Services { get; init; }

    /// <summary>当前请求；没有为 <see langword="null"/>。</summary>
    public IRequestContext? Request { get; init; }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>读模板变量（支持 <c>content.title</c> 这样的路径），值已换成普通 CLR 值；没有为 <see langword="null"/>。</summary>
    public required Func<string, ValueTask<object?>> GetValueAsync { get; init; }
}

/// <summary>
/// 自定义过滤器：<c>{{ input | name: a, b, key: v }}</c>。返回普通 CLR 值（字符串、数字、布尔、<see cref="Html"/>、列表、字典）；
/// 返回的对象只有登记过的视图模型成员能在模板里访问（沙箱）。
/// </summary>
/// <param name="input">管道左边的值。</param>
/// <param name="arguments">参数。</param>
/// <param name="context">环境。</param>
/// <returns>结果。</returns>
public delegate ValueTask<object?> LiquidFilter(object? input, LiquidArguments arguments, LiquidContext context);

/// <summary>自定义标签：<c>{% name a, key: v %}</c>。返回的 HTML 原样写进页面（自己负责转义）。</summary>
/// <param name="arguments">参数。</param>
/// <param name="context">环境。</param>
/// <returns>HTML。</returns>
public delegate ValueTask<string> LiquidTag(LiquidArguments arguments, LiquidContext context);

/// <summary>登记过的过滤器。</summary>
/// <param name="Name">名字。</param>
/// <param name="Filter">实现。</param>
/// <param name="PluginId">登记者（插件或主题 ID）。</param>
public sealed record LiquidFilterDefinition(string Name, LiquidFilter Filter, string PluginId);

/// <summary>登记过的标签。</summary>
/// <param name="Name">名字。</param>
/// <param name="Tag">实现。</param>
/// <param name="PluginId">登记者（插件或主题 ID）。</param>
public sealed record LiquidTagDefinition(string Name, LiquidTag Tag, string PluginId);

/// <summary>Liquid 扩展注册表：插件在 <c>Configure</c>、主题程序集在 <c>Theme.Configure</c> 里登记过滤器与标签；冻结后只读。</summary>
public interface ILiquidRegistry : IRegistry
{
    /// <summary>全部过滤器。</summary>
    IReadOnlyList<LiquidFilterDefinition> Filters { get; }

    /// <summary>全部标签。</summary>
    IReadOnlyList<LiquidTagDefinition> Tags { get; }

    /// <summary>登记过滤器。名字：小写字母或下划线开头，只能含小写字母、数字、下划线；核心已有的名字不能占用，重名抛异常。</summary>
    /// <param name="name">名字。</param>
    /// <param name="filter">实现。</param>
    void Filter(string name, LiquidFilter filter);

    /// <summary>登记标签。名字规则同过滤器；Liquid 标准标签与核心标签的名字不能占用。</summary>
    /// <param name="name">名字。</param>
    /// <param name="tag">实现。</param>
    void Tag(string name, LiquidTag tag);
}
