using System.Reflection;
using System.Text.RegularExpressions;
using NetPress.Hooks;
using NetPress.Kernel.Reflection;

namespace NetPress.Kernel.Hooks;

/// <summary>钩子目录里的一条：一个声明出来的钩子（带键钩子是一条，键的含义写在说明里）。</summary>
public sealed record HookDescriptor
{
    /// <summary>字符串名，如 <c>content.saved</c>。</summary>
    public required string Name { get; init; }

    /// <summary>种类。</summary>
    public required HookKind Kind { get; init; }

    /// <summary>是否带键（<c>.For(key)</c> 取槽位，如按内容类型）。</summary>
    public bool Keyed { get; init; }

    /// <summary>过滤的值类型；事件、接管没有。</summary>
    public string? Value { get; init; }

    /// <summary>参数类型（事件的参数、过滤的附带参数、接管的参数）。</summary>
    public required string Args { get; init; }

    /// <summary>接管的结果类型；别的没有。</summary>
    public string? Result { get; init; }

    /// <summary>声明它的静态类，如 <c>ContentHooks</c>。</summary>
    public required string Owner { get; init; }

    /// <summary>声明它的静态类的命名空间。</summary>
    public required string Namespace { get; init; }

    /// <summary>字段名，如 <c>Saved</c>；代码里写 <c>ContentHooks.Saved</c>。</summary>
    public required string Field { get; init; }

    /// <summary>声明它的程序集（SDK、插件或主题程序集）。</summary>
    public required string Assembly { get; init; }

    /// <summary>XML 注释的 <c>summary</c>，一行；代码用反引号包着。</summary>
    public string Summary { get; init; } = "";

    /// <summary>说明里「相当于 …」「近似 …」写出的 WordPress 钩子名。</summary>
    public IReadOnlyList<string> WordPress { get; init; } = [];

    /// <summary>钩子对象本身（查订阅用；不进 JSON）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HookKey? Key { get; init; }
}

/// <summary>
/// 钩子目录（14「钩子目录」）：扫描程序集里公开的钩子静态字段，读 XML 注释，给出全部钩子——不管有没有人订阅。
/// 诊断页、<c>GET /api/v1/admin/diagnostics/hook-catalog</c>、命令行 <c>docs reference</c> 生成的钩子参考都读它。
/// </summary>
public static partial class HookCatalog
{
    /// <summary>扫描这些程序集（同一程序集只扫一次），按名字排序。</summary>
    /// <param name="assemblies">程序集；一般是 SDK 加当前 Shell 里插件与主题的程序集。</param>
    /// <returns>目录。</returns>
    public static IReadOnlyList<HookDescriptor> Scan(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var result = new List<HookDescriptor>();
        foreach (var assembly in assemblies.Distinct())
        {
            Type[] types;
            try
            {
                types = assembly.GetExportedTypes();
            }
            catch (Exception ex) when (ex is ReflectionTypeLoadException or FileNotFoundException or NotSupportedException)
            {
                continue;
            }

            foreach (var type in types)
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    if (!typeof(HookKey).IsAssignableFrom(field.FieldType) || field.GetValue(null) is not HookKey hook || hook.IsKeyed)
                    {
                        continue;
                    }

                    if (Describe(hook, field) is { } descriptor)
                    {
                        result.Add(descriptor);
                    }
                }
            }
        }

        return [.. result.OrderBy(static d => d.Name, StringComparer.Ordinal).ThenBy(static d => d.Owner, StringComparer.Ordinal)];
    }

    /// <summary>SDK 里声明的全部钩子。</summary>
    /// <returns>目录。</returns>
    public static IReadOnlyList<HookDescriptor> Sdk() => Scan([typeof(HookKey).Assembly]);

    /// <summary>某个 Shell 看得到的钩子：SDK 加它启用的插件程序集里声明的，各带订阅数（带键钩子把各个槽位上的处理器也算进来，被移除的不算）。</summary>
    /// <param name="shell">Shell。</param>
    /// <returns>目录与订阅数，按名字排序。</returns>
    public static IReadOnlyList<(HookDescriptor Hook, int Handlers)> ForShell(Shells.ShellContext shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        var hooks = Scan([typeof(HookKey).Assembly, .. shell.Plugins.Select(static p => p.Instance.GetType().Assembly)]);
        var counts = shell.Hooks.Handlers
            .Where(static h => !h.IsRemoved)
            .GroupBy(static h => (h.Hook.Parent ?? h.Hook).Name, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.Ordinal);
        return [.. hooks.Select(h => (h, counts.GetValueOrDefault(h.Name)))];
    }

    private static HookDescriptor? Describe(HookKey hook, FieldInfo field)
    {
        // 沿基类链找到四种钩子之一的泛型定义；带键的是它们的子类
        HookKind? kind = null;
        Type[] arguments = [];
        var keyed = false;
        for (var current = hook.GetType(); current is not null && current != typeof(HookKey); current = current.BaseType)
        {
            if (!current.IsGenericType)
            {
                continue;
            }

            var definition = current.GetGenericTypeDefinition();
            if (definition == typeof(KeyedActionHook<>) || definition == typeof(KeyedFilterHook<,>) || definition == typeof(KeyedAsyncFilterHook<,>) || definition == typeof(KeyedTakeoverHook<,>))
            {
                keyed = true;
                continue;
            }

            kind = definition == typeof(ActionHook<>) ? HookKind.Action
                : definition == typeof(FilterHook<,>) ? HookKind.Filter
                : definition == typeof(AsyncFilterHook<,>) ? HookKind.AsyncFilter
                : definition == typeof(TakeoverHook<,>) ? HookKind.Takeover
                : null;
            if (kind is not null)
            {
                arguments = current.GetGenericArguments();
                break;
            }
        }

        if (kind is null)
        {
            return null;
        }

        var owner = field.DeclaringType!;
        var summary = XmlDocs.Summary(field);
        return new HookDescriptor
        {
            Name = hook.Name,
            Kind = kind.Value,
            Keyed = keyed,
            Value = kind is HookKind.Filter or HookKind.AsyncFilter ? TypeNames.Of(arguments[0]) : null,
            Args = TypeNames.Of(kind is HookKind.Filter or HookKind.AsyncFilter ? arguments[1] : arguments[0]),
            Result = kind == HookKind.Takeover ? TypeNames.Of(arguments[1]) : null,
            Owner = TypeNames.Of(owner),
            Namespace = owner.Namespace ?? "",
            Field = field.Name,
            Assembly = owner.Assembly.GetName().Name ?? "",
            Summary = summary,
            WordPress = WordPressNames(summary),
            Key = hook,
        };
    }

    /// <summary>「相当于 `parse_request`」「相当于 WordPress 的 `the_content`」「近似 `wp_loaded`」：取这一句里反引号包着的名字。</summary>
    private static string[] WordPressNames(string summary)
    {
        var at = summary.IndexOf("相当于", StringComparison.Ordinal);
        if (at < 0)
        {
            at = summary.IndexOf("近似", StringComparison.Ordinal);
        }

        if (at < 0)
        {
            return [];
        }

        var sentence = summary[at..];
        var end = sentence.IndexOfAny(['。', '；', ';']);
        if (end > 0)
        {
            sentence = sentence[..end];
        }

        return [.. Backticked().Matches(sentence).Select(static m => m.Groups[1].Value).Where(static n => n.Length > 0 && !n.Contains(' ', StringComparison.Ordinal)).Distinct()];
    }

    [GeneratedRegex("`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex Backticked();
}
