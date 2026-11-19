using System.Text.Json;
using System.Text.Json.Serialization;
using NetPress.Hooks;

namespace NetPress.Blocks;

/// <summary>
/// 区块属性的一条绑定（区块树里 <see cref="Block.Bindings"/> 的值，相当于 WordPress 的 <c>metadata.bindings</c>）：
/// <c>"bindings": { "text": { "source": "core/field", "args": { "key": "venue" } } }</c>——渲染时 <c>text</c> 换成数据源给的值。
/// </summary>
/// <remarks>反序列化 DTO，属性用 <c>set</c>。</remarks>
public sealed class BlockBinding
{
    /// <summary>数据源名（<see cref="BlockBindingSource.Name"/>）。</summary>
    [JsonRequired]
    public string Source { get; set; } = "";

    /// <summary>给数据源的参数（JSON 对象）；没有为 <see langword="null"/>。</summary>
    public JsonElement? Args { get; set; }

    /// <summary>读一个字符串参数。</summary>
    /// <param name="name">参数名。</param>
    /// <returns>值；没有或不是字符串时为 <see langword="null"/>。</returns>
    public string? Arg(string name) =>
        Args is { ValueKind: JsonValueKind.Object } args && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>数据源给的值。</summary>
/// <param name="Value">值（JSON）：绑到文字类属性时要是字符串，数字、布尔照属性类型。</param>
/// <param name="IsHtml">字符串是不是已经清洗过的 HTML；不是的话绑到富文本属性时会先编码。</param>
public sealed record BlockBindingValue(JsonElement Value, bool IsHtml = false)
{
    /// <summary>一段纯文本。</summary>
    /// <param name="text">文本。</param>
    /// <returns>值。</returns>
    public static BlockBindingValue Text(string text) => new(JsonSerializer.SerializeToElement(text ?? "", BlockTreeJsonContext.Default.String));

    /// <summary>一段已经清洗过的 HTML。</summary>
    /// <param name="html">HTML。</param>
    /// <returns>值。</returns>
    public static BlockBindingValue Markup(string html) => new(JsonSerializer.SerializeToElement(html ?? "", BlockTreeJsonContext.Default.String), IsHtml: true);
}

/// <summary>数据源取值时拿到的东西：区块、绑的属性、绑定本身、区块的上下文、请求作用域的服务。</summary>
/// <param name="Block">区块。</param>
/// <param name="Attribute">绑的属性名。</param>
/// <param name="Binding">绑定。</param>
/// <param name="Context">区块的上下文（<see cref="BlockContextKeys"/>）。</param>
/// <param name="Services">请求作用域的服务。</param>
/// <param name="CancellationToken">取消令牌。</param>
public sealed record BlockBindingContext(Block Block, string Attribute, BlockBinding Binding, IReadOnlyDictionary<string, object?> Context, IServiceProvider Services, CancellationToken CancellationToken)
{
    /// <summary>可选的依赖登记器。数据源应在读取外部值前登记其键，包括当前尚无值的键。</summary>
    public Action<string>? TrackDependency { get; init; }

    /// <summary>当前内容的 ID（上下文的 <see cref="BlockContextKeys.ContentId"/>）；没有为 <see langword="null"/>。</summary>
    public long? ContentId => Context.TryGetValue(BlockContextKeys.ContentId, out var value) ? value switch
    {
        long id => id,
        int id => id,
        _ => null,
    }
    : null;

    /// <summary>读一个字符串参数（<see cref="BlockBinding.Arg"/>）。</summary>
    /// <param name="name">参数名。</param>
    /// <returns>值。</returns>
    public string? Arg(string name) => Binding.Arg(name);
}

/// <summary>
/// 一个绑定数据源。相当于 WordPress 的 <c>register_block_bindings_source</c>：名字、显示名、要用的上下文、取值回调。
/// 回调返回 <see langword="null"/> 表示没有值，属性保持区块里存的原值。
/// </summary>
public sealed record BlockBindingSource
{
    /// <summary>名字：<c>命名空间/名字</c>，如 <c>core/field</c>、<c>acme/weather</c>。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>可选的画布编辑 ES 模块。插件相对路径从其 wwwroot 解析，前台取值仍由 GetValue 提供。</summary>
    public string? Editor { get; init; }

    /// <summary>要用的上下文键（声明用，同 <see cref="BlockDefinition.UsesContext"/>）。</summary>
    public IReadOnlyList<string> UsesContext { get; init; } = [];

    /// <summary>取值。</summary>
    public required Func<BlockBindingContext, ValueTask<BlockBindingValue?>> GetValue { get; init; }

    /// <summary>编辑器可选的字段；没有回调时，已有绑定仍可渲染，但编辑器不提供新建选项。</summary>
    public Func<BlockBindingFieldsContext, ValueTask<IReadOnlyList<BlockBindingField>>>? GetFields { get; init; }

    /// <summary>登记它的插件（注册表填）。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>编辑器列出字段时的上下文；预览入口已检查当前内容的编辑权限。</summary>
/// <param name="Block">正在配置的区块。</param>
/// <param name="Context">当前内容的渲染上下文。</param>
/// <param name="Services">请求作用域的服务。</param>
/// <param name="CancellationToken">取消令牌。</param>
public sealed record BlockBindingFieldsContext(Block Block, IReadOnlyDictionary<string, object?> Context, IServiceProvider Services, CancellationToken CancellationToken);

/// <summary>绑定数据源在编辑器里提供的一个字段；参数原样存进 <see cref="BlockBinding.Args"/>。</summary>
public sealed record BlockBindingField
{
    /// <summary>源内唯一的字段名。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>字段值的类型，编辑器据此匹配区块属性。</summary>
    public required BlockAttributeType Type { get; init; }

    /// <summary>选中后保存的绑定参数。</summary>
    public JsonElement? Args { get; init; }

    /// <summary>当前值，仅供选项中的预览；没有值时为 <see langword="null"/>。</summary>
    public JsonElement? Value { get; init; }
}

/// <summary>绑定数据源注册表（<c>shell.Bindings</c>）：同名只能登记一次。冻结后只读。</summary>
public interface IBlockBindingRegistry : IRegistry
{
    /// <summary>全部数据源，按登记顺序。</summary>
    IReadOnlyList<BlockBindingSource> All { get; }

    /// <summary>按名字找。</summary>
    /// <param name="name">名字。</param>
    /// <returns>数据源；没有为 <see langword="null"/>。</returns>
    BlockBindingSource? Find(string name);

    /// <summary>登记一个数据源。相当于 WordPress 的 <c>register_block_bindings_source</c>。</summary>
    /// <param name="source">数据源（<see cref="BlockBindingSource.PluginId"/> 由注册表按登记者填）。</param>
    void Add(BlockBindingSource source);

    /// <summary>移除一个数据源。相当于 WordPress 的 <c>unregister_block_bindings_source</c>。</summary>
    /// <param name="name">名字。</param>
    /// <returns>是否存在并移除。</returns>
    bool Remove(string name);
}

/// <summary>核心数据源的名字。</summary>
public static class BlockBindingSources
{
    /// <summary>当前内容的字段（<c>args.key</c> 是字段名；WordPress 的 <c>core/post-meta</c>）。</summary>
    public const string Field = "core/field";

    /// <summary>当前内容本身（<c>args.key</c>：<c>title</c>、<c>excerpt</c>、<c>url</c>、<c>date</c>、<c>modified</c>；WordPress 的 <c>core/post-data</c>）。</summary>
    public const string Content = "core/content";

    /// <summary>站点信息（<c>args.key</c>：<c>title</c>、<c>tagline</c>、<c>url</c>）。</summary>
    public const string Site = "core/site";
}

/// <summary>已经提交的区块绑定数据变更。</summary>
/// <param name="Source">数据源名。</param>
/// <param name="Dependency">通过 <see cref="BlockBindingContext.TrackDependency"/> 登记的键；空值代表整个数据源。</param>
public sealed record BlockBindingChanged(string Source, string? Dependency = null);

/// <summary>区块绑定数据的变更通知。</summary>
public static class BlockBindingHooks
{
    /// <summary>外部值提交后触发，使公开输出和评估更新。核心内容字段仍由内容保存通知负责。</summary>
    public static readonly ActionHook<BlockBindingChanged> Changed = new("block-binding.changed");

    /// <summary>渲染依赖与变更通知共用的标签。</summary>
    /// <param name="source">数据源名。</param>
    /// <param name="dependency">源内的键，省略时代表整个源。</param>
    /// <returns>依赖标签。</returns>
    public static string TagFor(string source, string? dependency = null) =>
        dependency is null ? "block-binding:" + source : "block-binding:" + source + ":" + dependency;
}
