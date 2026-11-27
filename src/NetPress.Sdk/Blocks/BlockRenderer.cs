using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>
/// supports 包装属性：管线按定义的 <see cref="BlockSupports"/> 与区块属性算出来，渲染器把它放到根元素上
/// （C# 渲染器用 <see cref="BlockRenderContext.Wrapper(string?)"/>，Liquid 模板用 <c>{{ block.wrapper_attributes }}</c>）。
/// </summary>
/// <param name="Classes">class 列表（<c>alignwide</c>、<c>has-background</c>、<c>is-style-outline</c>、自定义类）。</param>
/// <param name="Id">锚点；没有为空。</param>
public sealed record BlockWrapperAttributes(IReadOnlyList<string> Classes, string? Id)
{
    /// <summary>什么都没有。</summary>
    public static BlockWrapperAttributes None { get; } = new([], null);

    /// <summary>按区块能力校验后的行内样式；没有为空。</summary>
    public string? Style { get; init; }

    /// <summary>是否为空。</summary>
    public bool IsEmpty => Classes.Count == 0 && Id is null && string.IsNullOrEmpty(Style);

    /// <summary>
    /// 输出成属性串，放在开标签里（以空格开头，如 <c> class="np-group alignwide" id="x"</c>）；
    /// 与渲染器自己的 class 合并。空时返回 <paramref name="className"/> 对应的 class 或空串。
    /// </summary>
    /// <param name="className">渲染器自己的 class（可空）。</param>
    /// <returns>属性串。</returns>
    public string ToAttributes(string? className = null)
    {
        var classes = string.IsNullOrEmpty(className) ? Classes : [className, .. Classes];
        var text = "";
        if (classes.Count > 0)
        {
            text += " class=\"" + Html.Escape(string.Join(' ', classes)) + "\"";
        }

        if (Id is not null)
        {
            text += " id=\"" + Html.Escape(Id) + "\"";
        }

        if (!string.IsNullOrEmpty(Style))
        {
            text += " style=\"" + Html.Escape(Style) + "\"";
        }

        return text;
    }
}

/// <summary>
/// 渲染一个区块时的上下文：区块本身、定义、已渲染好的子区块、父区块下传的上下文、supports 包装属性、请求作用域的服务。
/// 渲染器返回这一块的 HTML，并把 <see cref="Wrapper(string?)"/> 放到根元素上。
/// </summary>
public class BlockRenderContext
{
    /// <summary>创建上下文。</summary>
    /// <param name="block">区块。</param>
    /// <param name="definition">定义。</param>
    /// <param name="children">已渲染的子区块（按顺序）。</param>
    /// <param name="context">父区块下传的上下文。</param>
    /// <param name="services">请求作用域的服务。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="wrapper">supports 包装属性；空表示没有。</param>
    /// <param name="options">这次渲染的选项；空用缺省。</param>
    public BlockRenderContext(Block block, BlockDefinition definition, IReadOnlyList<Html> children, IReadOnlyDictionary<string, object?> context, IServiceProvider services, CancellationToken cancellationToken, BlockWrapperAttributes? wrapper = null, BlockRenderOptions? options = null)
    {
        Block = block ?? throw new ArgumentNullException(nameof(block));
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        Children = children ?? throw new ArgumentNullException(nameof(children));
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Services = services ?? throw new ArgumentNullException(nameof(services));
        CancellationToken = cancellationToken;
        WrapperAttributes = wrapper ?? BlockWrapperAttributes.None;
        Options = options ?? BlockRenderOptions.Default;
    }

    /// <summary>区块（属性已填缺省值、已迁移到当前版本、已过 <see cref="BlockHooks.Attributes"/>）。</summary>
    public Block Block { get; }

    /// <summary>定义。</summary>
    public BlockDefinition Definition { get; }

    /// <summary>属性（JSON 对象；没有属性时是空对象）。</summary>
    public JsonElement Attrs => Block.Attrs ?? EmptyObject;

    /// <summary>已渲染的子区块，按顺序。</summary>
    public IReadOnlyList<Html> Children { get; }

    /// <summary>子区块拼起来的 HTML。</summary>
    public Html ChildrenHtml => Children.Count == 0 ? Html.Empty : new Html(string.Concat(Children.Select(static child => child.Value)));

    /// <summary>管线给的「渲染子区块」：<see cref="BlockDefinition.RendersChildren"/> 的区块才有；参数是在当前上下文之上另加的键。</summary>
    public Func<IReadOnlyDictionary<string, object?>?, ValueTask<Html>>? ChildRenderer { get; init; }

    /// <summary>管线提供的动态正文渲染器；复用当前资源、样式与缓存标签收集器。</summary>
    public Func<BlockTree, IReadOnlyDictionary<string, object?>?, ValueTask<Html>>? ContentRenderer { get; init; }

    /// <summary>渲染实时取得的正文树，不重开渲染作用域，也不修改外层文章上下文。</summary>
    /// <param name="tree">正文。</param>
    /// <param name="context">附加上下文；只影响这次正文。</param>
    /// <returns>正文 HTML；无管线时为空。</returns>
    public ValueTask<Html> RenderContentAsync(BlockTree tree, IReadOnlyDictionary<string, object?>? context = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return ContentRenderer is { } render ? render(tree, context) : new(Html.Empty);
    }

    /// <summary>
    /// 渲染子区块：<see cref="BlockDefinition.RendersChildren"/> 的区块每调一次渲染一遍（可以另给上下文，如查询循环给每篇文章的
    /// <see cref="BlockContextKeys.ContentId"/>）；别的区块给已渲染好的 <see cref="ChildrenHtml"/>。
    /// </summary>
    /// <param name="context">在当前上下文之上另加的键；空为不加。</param>
    /// <returns>子区块的 HTML。</returns>
    public ValueTask<Html> RenderChildrenAsync(IReadOnlyDictionary<string, object?>? context = null)
        => ChildRenderer is { } render ? render(context) : new(ChildrenHtml);

    /// <summary>父区块下传的上下文（<c>contentId</c>、<c>contentType</c> 等）。</summary>
    public IReadOnlyDictionary<string, object?> Context { get; }

    /// <summary>supports 包装属性。</summary>
    public BlockWrapperAttributes WrapperAttributes { get; }

    /// <summary>这次渲染的选项。</summary>
    public BlockRenderOptions Options { get; }

    /// <summary>请求作用域的服务。</summary>
    public IServiceProvider Services { get; }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>这次渲染附加的缓存失效标签（在定义的 <see cref="BlockCache.Tags"/> 之外）。</summary>
    public ICollection<string> CacheTags { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>根元素的属性串：渲染器自己的 class 与 supports 包装合并（<c> class="np-group alignwide" id="x"</c>，没有就是空串或只有自己的 class）。</summary>
    /// <param name="className">渲染器自己的 class（可空）。</param>
    /// <returns>以空格开头的属性串，或空串。</returns>
    public string Wrapper(string? className = null) => WrapperAttributes.ToAttributes(className);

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
        : base((inner ?? throw new ArgumentNullException(nameof(inner))).Block, inner.Definition, inner.Children, inner.Context, inner.Services, inner.CancellationToken, inner.WrapperAttributes, inner.Options)
    {
        TypedAttrs = attrs;
        Inner = inner;
        ChildRenderer = inner.ChildRenderer;
    }

    /// <summary>属性。</summary>
    public TAttrs TypedAttrs { get; }

    /// <summary>无类型的上下文（缓存标签加在它上面才能被管线收到）。</summary>
    public BlockRenderContext Inner { get; }
}

/// <summary>C# 渲染器的基类（无类型）。插件一般继承 <see cref="BlockRenderer{TAttrs}"/>。从请求作用域解析，可以注入服务。</summary>
public abstract class BlockRenderer
{
    /// <summary>渲染一块。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>这一块的 HTML。</returns>
    public abstract ValueTask<Html> RenderAsync(BlockRenderContext context);

    /// <summary>属性的 JSON 选项：camelCase、大小写不敏感、数字可来自字符串（定义里的缺省值、变体、渲染器的属性都用它）。</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };

    /// <summary>渲染器反序列化属性用的严格选项：camelCase、大小写敏感、数字可来自字符串，防止大小写变体绕过清洗。</summary>
    internal static JsonSerializerOptions StrictJsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };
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
    public sealed override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.Attrs.ValueKind == JsonValueKind.Object ? context.Attrs.Deserialize<TAttrs>(StrictJsonOptions) : default;
        var typed = new BlockRenderContext<TAttrs>(context, attrs!);
        var html = await RenderAsync(typed).ConfigureAwait(false);
        foreach (var tag in typed.CacheTags)
        {
            context.AddCacheTag(tag);
        }

        return html;
    }
}
