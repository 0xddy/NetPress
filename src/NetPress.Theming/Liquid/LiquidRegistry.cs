using System.Text.RegularExpressions;
using NetPress.Kernel.Shells;
using NetPress.Liquid;

namespace NetPress.Theming.Liquid;

/// <summary>核心的 Liquid 扩展注册表，每个 Shell 一份：插件与主题程序集登记过滤器与标签，主题运行时创建时一并注册进解析器。冻结后只读。</summary>
public sealed partial class LiquidRegistry : ILiquidRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    /// <summary>核心过滤器名（不能占用）。</summary>
    public static readonly IReadOnlySet<string> CoreFilters = new HashSet<string>(StringComparer.Ordinal)
    {
        "t", "slugify", "word_count", "reading_time", "json", "permalink", "excerpt", "asset_url", "image_url", "image_tag", "can",
    };

    /// <summary>核心标签与 Liquid 标准标签名（不能占用）。</summary>
    public static readonly IReadOnlySet<string> CoreTags = new HashSet<string>(StringComparer.Ordinal)
    {
        "head", "footer", "asset", "paginate", "menu", "region", "blocks", "csrf", "form", "query",
        "if", "unless", "elsif", "else", "endif", "endunless", "case", "when", "endcase", "for", "endfor", "break", "continue", "cycle", "tablerow", "endtablerow",
        "assign", "capture", "endcapture", "increment", "decrement", "include", "render", "layout", "renderbody", "section", "endsection", "comment", "endcomment", "raw", "endraw", "liquid", "echo",
    };

    private readonly List<LiquidFilterDefinition> _filters = [];
    private readonly List<LiquidTagDefinition> _tags = [];

    /// <inheritdoc />
    public string Name => "liquid";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<LiquidFilterDefinition> Filters => _filters;

    /// <inheritdoc />
    public IReadOnlyList<LiquidTagDefinition> Tags => _tags;

    /// <inheritdoc />
    public void Filter(string name, LiquidFilter filter) => AddFilter(RegistrySet.CorePluginId, name, filter);

    /// <inheritdoc />
    public void Tag(string name, LiquidTag tag) => AddTag(RegistrySet.CorePluginId, name, tag);

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void AddFilter(string pluginId, string name, LiquidFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        Check(name, "过滤器", CoreFilters);
        if (_filters.Find(f => f.Name == name) is { } existing)
        {
            throw new InvalidOperationException($"过滤器 {name} 已由 {existing.PluginId} 登记");
        }

        _filters.Add(new LiquidFilterDefinition(name, filter, pluginId));
    }

    private void AddTag(string pluginId, string name, LiquidTag tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        Check(name, "标签", CoreTags);
        if (_tags.Find(t => t.Name == name) is { } existing)
        {
            throw new InvalidOperationException($"标签 {name} 已由 {existing.PluginId} 登记");
        }

        _tags.Add(new LiquidTagDefinition(name, tag, pluginId));
    }

    private void Check(string name, string kind, IReadOnlySet<string> reserved)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (IsFrozen)
        {
            throw new InvalidOperationException("Liquid 注册表已冻结，只能在 Shell 构建期（Plugin.Configure / Theme.Configure）登记");
        }

        if (!NamePattern().IsMatch(name))
        {
            throw new ArgumentException($"{kind}名「{name}」不合法：小写字母或下划线开头，只能含小写字母、数字、下划线", nameof(name));
        }

        if (reserved.Contains(name))
        {
            throw new InvalidOperationException($"{kind}名「{name}」是核心的，不能占用");
        }
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]*$")]
    private static partial Regex NamePattern();

    private sealed class PluginView(LiquidRegistry core, string pluginId) : ILiquidRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<LiquidFilterDefinition> Filters => core.Filters;

        public IReadOnlyList<LiquidTagDefinition> Tags => core.Tags;

        public void Filter(string name, LiquidFilter filter) => core.AddFilter(pluginId, name, filter);

        public void Tag(string name, LiquidTag tag) => core.AddTag(pluginId, name, tag);
    }
}
