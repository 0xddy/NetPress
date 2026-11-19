using System.Text.Json;
namespace NetPress.Blocks;

/// <summary>一次渲染的选项。</summary>
public sealed record BlockRenderOptions
{
    // 静态初始化按文本顺序：空字典要排在 Default 前面，否则 Default 的 Context 是 null
    private static readonly IReadOnlyDictionary<string, object?> EmptyContext = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>缺省选项：没有上下文、不是预览。</summary>
    public static BlockRenderOptions Default { get; } = new();

    /// <summary>顶层上下文，下传给每个区块（<c>contentId</c>、<c>contentType</c>……）；区块再按 <see cref="BlockDefinition.ProvidesContext"/> 往下加。</summary>
    public IReadOnlyDictionary<string, object?> Context { get; init; } = EmptyContext;

    /// <summary>编辑器预览：不走区块缓存、不排队资源。</summary>
    public bool Preview { get; init; }

    /// <summary>无内容上下文的只读模板画布使用示例。权限和资源仍按页面渲染规则处理。</summary>
    public bool UseTemplateExamples { get; init; }

    /// <summary>文档完成后执行已登记简码；迁移保存外壳应关闭。编辑器区块预览不执行文档末尾的简码阶段。</summary>
    public bool ProcessShortcodes { get; init; } = true;

    /// <summary>
    /// 这棵树是哪个区块的内容（区块钩子用）：渲染文章正文时是 <see cref="BlockHookAnchors.PostContent"/>，钩在它上面的区块插到树的开头或末尾；
    /// <see langword="null"/> 表示树的根不是任何锚点（区域、样板、单块预览）。
    /// </summary>
    public string? HookAnchor { get; init; }

    /// <summary>宿主页面的上下文（主题子系统渲染页面时放进来，模板渲染器用它接 <c>{% asset %}</c> / <c>{% csrf %}</c>）；区块渲染器与插件别读它。</summary>
    public object? Page { get; init; }
}

/// <summary>
/// 把区块树渲染成 HTML。核心实现是七步管线：解析 → 属性（缺省值、迁移、<see cref="BlockHooks.Attributes"/>）→ 上下文 → 缓存 / <see cref="BlockHooks.Takeover"/> →
/// 渲染（C# 渲染器或 Liquid 模板）→ supports 包装 + <see cref="BlockHooks.Rendered"/> → 资源。
/// </summary>
public interface IBlockRenderer
{
    /// <summary>有渲染方式的区块类型名（<c>core/paragraph</c>……）。</summary>
    IReadOnlyList<string> SupportedTypes { get; }

    /// <summary>同步渲染：只在所有区块都同步完成时可用（核心区块都是）；遇到真异步的渲染器抛出。模板与过滤器请用 <see cref="RenderAsync"/>。</summary>
    /// <param name="tree">区块树。</param>
    /// <returns>HTML。</returns>
    Html Render(BlockTree tree);

    /// <summary>异步渲染整棵树。</summary>
    /// <param name="tree">区块树。</param>
    /// <param name="options">选项；空用缺省。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTML。</returns>
    ValueTask<Html> RenderAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default) => new(Render(tree));

    /// <summary>渲染整棵树，同时返回布局样式与缓存标签，供服务端预览使用。</summary>
    /// <param name="tree">区块树。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTML、动态样式和缓存标签。</returns>
    async ValueTask<BlockRenderResult> RenderDocumentAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        new(await RenderAsync(tree, options, cancellationToken).ConfigureAwait(false), []);

    /// <summary>渲染一个区块（编辑器的服务端预览用）。</summary>
    /// <param name="block">区块。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTML 与这块渲染附带的缓存标签。</returns>
    ValueTask<BlockRenderResult> RenderBlockAsync(Block block, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        return new(new BlockRenderResult(Render(new BlockTree { Blocks = [block] }), []));
    }
}

/// <summary>渲染一个区块的结果。</summary>
/// <param name="Html">HTML。</param>
/// <param name="CacheTags">这块输出的缓存失效标签。</param>
public sealed record BlockRenderResult(Html Html, IReadOnlyList<string> CacheTags)
{
    /// <summary>仅预览返回的显式绑定字段值快照：数组项含 blockId、contentId、termId 与 values；不包含未绑定或不允许绑定的属性。</summary>
    public JsonElement? BindingValues { get; init; }
    /// <summary>该次渲染所需的动态 CSS；布局与 HTML 一起缓存，页面请求同时排入资源队列。</summary>
    public IReadOnlyList<string> Styles { get; init; } = [];
}
