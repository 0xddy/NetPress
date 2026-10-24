using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>
/// 渲染一个区块时的上下文：区块本身、定义、已渲染好的子区块、父区块下传的上下文、Shell 服务。
/// 渲染器返回这一块的 HTML（不含 supports 包装——管线按定义自动包上 class / style）。
/// </summary>
public class BlockRenderContext
{
    /// <summary>创建上下文。</summary>
    /// <param name="block">区块。</param>
    /// <param name="definition">定义。</param>
    /// <param name="children">已渲染的子区块（按顺序）。</param>
    /// <param name="context">父区块下传的上下文。</param>
    /// <param name="services">Shell 的请求作用域服务。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public BlockRenderContext(Block block, BlockDefinition definition, IReadOnlyList<Html> children, IReadOnlyDictionary<string, object?> context, IServiceProvider services, CancellationToken cancellationToken)
    {
        Block = block ?? throw new ArgumentNullException(nameof(block));
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        Children = children ?? throw new ArgumentNullException(nameof(children));
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Services = services ?? throw new ArgumentNullException(nameof(services));
        CancellationToken = cancellationToken;
    }

    /// <summary>区块（属性已填缺省值、已迁移到当前版本）。</summary>
    public Block Block { get; }

    /// <summary>定义。</summary>
    public BlockDefinition Definition { get; }

    /// <summary>属性（JSON 对象；没有属性时是空对象）。</summary>
    public JsonElement Attrs => Block.Attrs ?? EmptyObject;

    /// <summary>已渲染的子区块，按顺序。</summary>
    public IReadOnlyList<Html> Children { get; }

    /// <summary>子区块拼起来的 HTML。</summary>
    public Html ChildrenHtml => Children.Count == 0 ? Html.Empty : new Html(string.Concat(Children.Select(static child => child.Value)));

    /// <summary>父区块下传的上下文（<c>contentId</c>、<c>contentType</c> 等）。</summary>
    public IReadOnlyDictionary<string, object?> Context { get; }

    /// <summary>Shell 的请求作用域服务。</summary>
    public IServiceProvider Services { get; }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>这次渲染附加的缓存失效标签（在定义的 <see cref="BlockCache.Tags"/> 之外）。</summary>
    public ICollection<string> CacheTags { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>给这块输出加一个缓存失效标签（如 <c>content:42</c>）。</summary>
    /// <param name="tag">标签。</param>
    public void AddCacheTag(string tag)
    {
        if (!string.IsNullOrWhiteSpace(tag))
        {
            CacheTags.Add(tag);
        }
    }

    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();
}

/// <summary>带类型属性的渲染上下文。</summary>
/// <typeparam name="TAttrs">属性类型（record，按 camelCase JSON 反序列化）。</typeparam>
public sealed class BlockRenderContext<TAttrs> : BlockRenderContext
{
    /// <summary>创建上下文。</summary>
    /// <param name="inner">无类型的上下文。</param>
    /// <param name="attrs">反序列化后的属性。</param>
    public BlockRenderContext(BlockRenderContext inner, TAttrs attrs)
        : base((inner ?? throw new ArgumentNullException(nameof(inner))).Block, inner.Definition, inner.Children, inner.Context, inner.Services, inner.CancellationToken)
    {
        TypedAttrs = attrs;
    }

    /// <summary>属性。</summary>
    public TAttrs TypedAttrs { get; }
}

/// <summary>C# 渲染器的基类（无类型）。插件一般继承 <see cref="BlockRenderer{TAttrs}"/>。从 Shell 容器解析，可以注入服务。</summary>
public abstract class BlockRenderer
{
    /// <summary>渲染一块。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>这一块的 HTML。</returns>
    public abstract ValueTask<Html> RenderAsync(BlockRenderContext context);

    /// <summary>属性的 JSON 选项：camelCase、大小写不敏感、数字可来自字符串（定义里的缺省值、变体、渲染器的属性都用它）。</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };
}

/// <summary>带类型属性的 C# 渲染器：属性按 camelCase 从 JSON 反序列化成 <typeparamref name="TAttrs"/>。</summary>
/// <typeparam name="TAttrs">属性类型（record，用 <c>init</c> 或构造函数）。</typeparam>
public abstract class BlockRenderer<TAttrs> : BlockRenderer
{
    /// <summary>渲染一块。</summary>
    /// <param name="context">带类型属性的上下文。</param>
    /// <returns>这一块的 HTML。</returns>
    public abstract ValueTask<Html> RenderAsync(BlockRenderContext<TAttrs> context);

    /// <inheritdoc />
    public sealed override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.Attrs.ValueKind == JsonValueKind.Object ? context.Attrs.Deserialize<TAttrs>(JsonOptions) : default;
        return RenderAsync(new BlockRenderContext<TAttrs>(context, attrs!));
    }

}
