using System.Text.Json.Nodes;
using NetPress.Hooks;

namespace NetPress.Blocks;

/// <summary>渲染一个区块时钩子收到的参数。</summary>
/// <param name="Block">区块（属性已补缺省值、已迁移）。</param>
/// <param name="Definition">定义。</param>
/// <param name="Context">父区块下传的上下文（<c>contentId</c>、<c>contentType</c>…）。</param>
/// <param name="Options">这次渲染的选项。</param>
public readonly record struct BlockHookArgs(Block Block, BlockDefinition Definition, IReadOnlyDictionary<string, object?> Context, BlockRenderOptions Options);

/// <summary>遇到没有定义的区块类型时钩子收到的参数。</summary>
/// <param name="Block">区块。</param>
/// <param name="Options">这次渲染的选项。</param>
public readonly record struct BlockUnknownArgs(Block Block, BlockRenderOptions Options);

/// <summary>决定某个锚点上插哪些钩子区块时，<see cref="BlockHooks.Hooked"/> 收到的参数。</summary>
/// <param name="Position">位置。</param>
/// <param name="AnchorType">锚点区块名（整篇正文是 <see cref="BlockHookAnchors.PostContent"/>）。</param>
/// <param name="Anchor">锚点区块；整篇正文为 <see langword="null"/>。</param>
/// <param name="Options">这次渲染的选项（上下文里有当前内容）。</param>
public readonly record struct BlockHookedArgs(BlockHookPosition Position, string AnchorType, Block? Anchor, BlockRenderOptions Options);

/// <summary>
/// 区块渲染管线的钩子（18「渲染管线」）：解析 → <see cref="Attributes"/> → 上下文 → 缓存 / <see cref="Takeover"/> → 渲染 → 包装 → <see cref="Rendered"/> → 资源。
/// </summary>
public static class BlockHooks
{
    /// <summary>
    /// 属性（按区块类型分键）：缺省值已补、版本已迁移之后、渲染之前，插件可改属性（如给图片补尺寸、按站点设置改默认对齐）。
    /// 值是可写的 JSON 对象；返回同一个对象或新对象都行。
    /// 相当于 WordPress 的 <c>render_block_data</c>。
    /// </summary>
    public static readonly KeyedAsyncFilterHook<JsonObject, BlockHookArgs> Attributes = new("blocks.attributes");

    /// <summary>
    /// 接管（按区块类型分键）：第一个声明「我处理了」的处理器给出整块 HTML，渲染器、supports 包装与缓存都跳过；<see cref="Rendered"/> 仍会过。
    /// 用于插件替换某个核心区块的输出、或把外部服务的结果直接放进来。
    /// 相当于 WordPress 的 <c>pre_render_block</c>。
    /// </summary>
    public static readonly KeyedTakeoverHook<BlockHookArgs, Html> Takeover = new("blocks.takeover");

    /// <summary>渲染后（按区块类型分键）：改这一块的 HTML（加包装、加追踪属性）。同步、热路径，别在这里做 I/O。相当于 WordPress 的 <c>render_block</c>。</summary>
    public static readonly KeyedFilterHook<Html, BlockHookArgs> Rendered = new("blocks.rendered");

    /// <summary>
    /// 钩子区块：某个锚点的某个位置上要自动插的区块名（来自各定义的 <see cref="BlockDefinition.BlockHooks"/>，已去掉锚点忽略表里的）；
    /// 插件可以按上下文增删（只在某类内容里插、某些页面不插）。同步、热路径。相当于 WordPress 的 <c>hooked_block_types</c>。
    /// </summary>
    public static readonly FilterHook<IReadOnlyList<string>, BlockHookedArgs> Hooked = new("blocks.hooked");

    /// <summary>没有定义的区块类型：缺省使用已保存子区块的正常渲染结果；插件可替换、清空或按旧格式渲染，未知属性不直接作为 HTML 执行。</summary>
    public static readonly FilterHook<Html, BlockUnknownArgs> Unknown = new("blocks.unknown");
}
