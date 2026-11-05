using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Blocks;

/// <summary>区块注册表（<c>shell.Blocks</c>）：核心与插件在 <c>Configure</c> 里登记区块定义；同一个名字只能登记一次。冻结后只读。</summary>
public interface IBlockRegistry : IRegistry
{
    /// <summary>全部定义，按登记顺序。</summary>
    IReadOnlyList<BlockDefinition> All { get; }

    /// <summary>按名字找；没有为 <see langword="null"/>。</summary>
    /// <param name="name">区块名。</param>
    /// <returns>定义。</returns>
    BlockDefinition? Find(string name);

    /// <summary>登记一个定义。</summary>
    /// <param name="definition">定义（<see cref="BlockDefinition.PluginId"/> 由注册表按登记者填）。</param>
    void Add(BlockDefinition definition);

    /// <summary>移除一个定义（核心区块也能移除：主题或插件不想要某个区块时）。</summary>
    /// <param name="name">区块名。</param>
    /// <returns>是否存在并移除。</returns>
    bool Remove(string name);
}

/// <summary><see cref="IBlockRegistry"/> 的便捷写法。</summary>
public static class BlockRegistryExtensions
{
    /// <summary>用构建器登记一个区块。</summary>
    /// <param name="registry">注册表。</param>
    /// <param name="name">区块名（<c>命名空间/名字</c>）。</param>
    /// <param name="configure">声明。</param>
    public static void Add(this IBlockRegistry registry, string name, Action<BlockDefinitionBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new BlockDefinitionBuilder(name);
        configure(builder);
        registry.Add(builder.Build());
    }
}

/// <summary>区块定义的构建器。</summary>
public sealed class BlockDefinitionBuilder
{
    private readonly List<BlockAttributeDefinition> _attributes = [];
    private readonly List<BlockVariation> _variations = [];
    private BlockDefinition _definition;

    /// <summary>从名字开始。</summary>
    /// <param name="name">区块名。</param>
    public BlockDefinitionBuilder(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _definition = new BlockDefinition { Name = name, Title = name };
    }

    /// <summary>显示名。</summary>
    /// <param name="title">显示名。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Title(string title)
    {
        _definition = _definition with { Title = title };
        return this;
    }

    /// <summary>一句话说明。</summary>
    /// <param name="description">说明。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Description(string? description)
    {
        _definition = _definition with { Description = description };
        return this;
    }

    /// <summary>插入器分类。</summary>
    /// <param name="category">分类。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Category(string category)
    {
        _definition = _definition with { Category = category };
        return this;
    }

    /// <summary>图标。</summary>
    /// <param name="icon">图标名。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Icon(string icon)
    {
        _definition = _definition with { Icon = icon };
        return this;
    }

    /// <summary>搜索关键词。</summary>
    /// <param name="keywords">关键词。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Keywords(params IReadOnlyList<string> keywords)
    {
        _definition = _definition with { Keywords = keywords };
        return this;
    }

    /// <summary>属性结构版本。</summary>
    /// <param name="version">版本（≥ 1）。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Version(int version)
    {
        _definition = _definition with { Version = version };
        return this;
    }

    /// <summary>加一个属性（按调用顺序排列）。</summary>
    /// <param name="attribute">属性 schema。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Attribute(BlockAttributeDefinition attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        _attributes.Add(attribute);
        return this;
    }

    /// <summary>内容模型。</summary>
    /// <param name="content">内容模型。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Content(BlockContent content)
    {
        _definition = _definition with { Content = content };
        return this;
    }

    /// <summary>通用能力。</summary>
    /// <param name="supports">能力声明。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Supports(BlockSupports supports)
    {
        _definition = _definition with { Supports = supports };
        return this;
    }

    /// <summary>只能出现在这些父区块里。</summary>
    /// <param name="parents">父区块名。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Parent(params IReadOnlyList<string> parents)
    {
        _definition = _definition with { Parent = parents };
        return this;
    }

    /// <summary>限制可放置的祖先，允许中间嵌套其它容器。</summary>
    /// <param name="ancestors">祖先区块名。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Ancestor(params IReadOnlyList<string> ancestors)
    {
        _definition = _definition with { Ancestor = ancestors };
        return this;
    }

    /// <summary>向子区块提供的上下文键。</summary>
    /// <param name="keys">键。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder ProvidesContext(params IReadOnlyList<string> keys)
    {
        _definition = _definition with { ProvidesContext = keys };
        return this;
    }

    /// <summary>从父区块取的上下文键。</summary>
    /// <param name="keys">键。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder UsesContext(params IReadOnlyList<string> keys)
    {
        _definition = _definition with { UsesContext = keys };
        return this;
    }

    /// <summary>渲染器自己渲染子区块（见 <see cref="BlockDefinition.RendersChildren"/>）。</summary>
    /// <param name="renders">是否。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder RendersChildren(bool renders = true)
    {
        _definition = _definition with { RendersChildren = renders };
        return this;
    }

    /// <summary>缓存声明。</summary>
    /// <param name="cache">声明。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Cache(BlockCache cache)
    {
        _definition = _definition with { Cache = cache };
        return this;
    }

    /// <summary>用 C# 渲染器渲染。</summary>
    /// <typeparam name="TRenderer">渲染器类型。</typeparam>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder RenderWith<TRenderer>() where TRenderer : BlockRenderer
    {
        _definition = _definition with { Render = BlockRender.With<TRenderer>() };
        return this;
    }

    /// <summary>用 Liquid 模板渲染。</summary>
    /// <param name="template">模板路径。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder RenderLiquid(string template)
    {
        _definition = _definition with { Render = BlockRender.Liquid(template) };
        return this;
    }

    /// <summary>编辑模块（相对插件 <c>wwwroot</c>）。</summary>
    /// <param name="module">模块路径。</param>
    /// <param name="style">编辑器里的样式表。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Editor(string module, string? style = null)
    {
        _definition = _definition with { Editor = module, EditorStyle = style };
        return this;
    }

    /// <summary>前台样式表与交互模块（相对插件 <c>wwwroot</c>）。</summary>
    /// <param name="style">样式表。</param>
    /// <param name="viewModule">交互模块。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Assets(string? style, string? viewModule = null)
    {
        _definition = _definition with { Style = style, ViewModule = viewModule };
        return this;
    }

    /// <summary>加一个变体。</summary>
    /// <param name="name">变体名。</param>
    /// <param name="title">显示名。</param>
    /// <param name="attributes">预设属性（匿名对象或字典，按 camelCase 序列化）。</param>
    /// <param name="icon">图标。</param>
    /// <param name="description">说明。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Variation(string name, string title, object attributes, string? icon = null, string? description = null) =>
        AddVariation(name, title, attributes, icon, description, isDefault: false);

    /// <summary>加一个可设为默认插入入口的变体；保留原重载供现有插件使用。</summary>
    /// <param name="name">变体名。</param>
    /// <param name="title">显示名。</param>
    /// <param name="attributes">预设属性。</param>
    /// <param name="icon">图标。</param>
    /// <param name="description">说明。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder DefaultVariation(string name, string title, object attributes, string? icon = null, string? description = null) =>
        AddVariation(name, title, attributes, icon, description, isDefault: true);

    private BlockDefinitionBuilder AddVariation(string name, string title, object attributes, string? icon, string? description, bool isDefault)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        _variations.Add(new BlockVariation(name, title, JsonSerializer.SerializeToElement(attributes, BlockRenderer.JsonOptions), icon, description) { IsDefault = isDefault });
        return this;
    }

    /// <summary>区块钩子：渲染时自动插到 <paramref name="anchor"/> 区块的某个位置（见 <see cref="BlockDefinition.BlockHooks"/>）。</summary>
    /// <param name="anchor">锚点区块名；整篇正文用 <see cref="BlockHookAnchors.PostContent"/>。</param>
    /// <param name="position">位置。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Hook(string anchor, BlockHookPosition position)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(anchor);
        var hooks = new Dictionary<string, BlockHookPosition>(_definition.BlockHooks, StringComparer.Ordinal) { [anchor] = position };
        _definition = _definition with { BlockHooks = hooks };
        return this;
    }

    /// <summary>属性迁移。</summary>
    /// <param name="migrate">迁移函数（属性对象、存储里的版本 → 升级后的属性对象）。</param>
    /// <returns>构建器。</returns>
    public BlockDefinitionBuilder Migrate(Func<JsonObject, int, JsonObject> migrate)
    {
        _definition = _definition with { Migrate = migrate };
        return this;
    }

    /// <summary>生成定义。</summary>
    /// <returns>定义。</returns>
    public BlockDefinition Build() => _definition with { Attributes = [.. _attributes], Variations = [.. _variations] };
}
