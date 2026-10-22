using NetPress.Hooks;
using NetPress.Routing;

namespace NetPress.Assets;

/// <summary>资源类型。</summary>
public enum AssetKind
{
    /// <summary>样式表：<c>&lt;link rel="stylesheet"&gt;</c>，总在 <c>&lt;head&gt;</c>。</summary>
    Style,

    /// <summary>经典脚本：<c>&lt;script src&gt;</c>，默认在页脚。</summary>
    Script,

    /// <summary>ES 模块：进 import map，排队的以 <c>&lt;script type="module"&gt;</c> 输出，只作依赖的以 <c>modulepreload</c> 预载。</summary>
    Module,
}

/// <summary>一条登记过的资源（相当于 <c>wp_register_style</c> / <c>wp_register_script</c> 的结果）。</summary>
public sealed record AssetDefinition
{
    /// <summary>句柄：唯一名字，排队与依赖都用它。小写字母或数字开头，只能含小写字母、数字、点、连字符、下划线。</summary>
    public required string Handle { get; init; }

    /// <summary>类型。</summary>
    public required AssetKind Kind { get; init; }

    /// <summary>最终地址（不含版本参数）：站内路径或绝对 URL。</summary>
    public required string Url { get; init; }

    /// <summary>登记它的插件（主题的资源记在核心名下）。</summary>
    public required string PluginId { get; init; }

    /// <summary>版本：非空时作为 <c>?v=</c> 追加到地址上（带版本段的插件 / 主题资源地址本身已含版本，这里为空）。</summary>
    public string? Version { get; init; }

    /// <summary>依赖的句柄：先于本资源输出；任一依赖缺失则本资源不输出。</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = [];

    /// <summary>每页都排队（主题的主样式表、必带的脚本）。</summary>
    public bool Always { get; init; }

    /// <summary>经典脚本放在 <c>&lt;head&gt;</c> 而不是页脚。样式与模块忽略它。</summary>
    public bool InHead { get; init; }

    /// <summary>样式表的 <c>media</c>。</summary>
    public string? Media { get; init; }

    /// <summary>额外属性（<c>crossorigin</c>、<c>integrity</c>、<c>defer</c>、<c>data-*</c>……），原样输出；值为空字符串时只输出属性名。</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// 资源注册表：插件在 <c>Configure</c> 里登记样式、脚本、模块（带依赖与版本），冻结后只读。
/// 登记不等于输出：每页按需排队（<see cref="IAssetQueue"/>），<c>Always</c> 的除外。
/// </summary>
public interface IAssetRegistry : IRegistry
{
    /// <summary>全部登记，按登记顺序。</summary>
    IReadOnlyList<AssetDefinition> All { get; }

    /// <summary>按句柄找。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    AssetDefinition? Find(string handle);

    /// <summary>
    /// 登记样式表。<paramref name="source"/> 三种写法：<c>wwwroot/x.css</c>（插件目录下的文件，地址带插件版本段，长期缓存）、
    /// <c>/x.css</c>（站内路径，默认带 <c>?v=插件版本</c>）、<c>https://…</c>（外链，原样）。
    /// </summary>
    /// <param name="handle">句柄。</param>
    /// <param name="source">来源。</param>
    /// <param name="dependsOn">依赖的句柄。</param>
    /// <param name="version">版本参数；空为默认。</param>
    /// <param name="always">每页都排队。</param>
    /// <param name="media"><c>media</c> 属性。</param>
    /// <param name="attributes">额外属性。</param>
    void Style(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, string? media = null, IReadOnlyDictionary<string, string>? attributes = null);

    /// <summary>登记经典脚本（默认页脚）。来源写法同 <see cref="Style"/>。</summary>
    /// <param name="handle">句柄。</param>
    /// <param name="source">来源。</param>
    /// <param name="dependsOn">依赖的句柄。</param>
    /// <param name="version">版本参数；空为默认。</param>
    /// <param name="always">每页都排队。</param>
    /// <param name="inHead">放在 <c>&lt;head&gt;</c>。</param>
    /// <param name="attributes">额外属性，如 <c>defer</c>。</param>
    void Script(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, bool inHead = false, IReadOnlyDictionary<string, string>? attributes = null);

    /// <summary>登记 ES 模块：句柄就是 import map 里的裸说明符，模块之间可以 <c>import 'other-handle'</c>。来源写法同 <see cref="Style"/>。</summary>
    /// <param name="handle">句柄。</param>
    /// <param name="source">来源。</param>
    /// <param name="dependsOn">依赖的句柄（模块依赖进 import map 并预载，样式依赖正常输出）。</param>
    /// <param name="version">版本参数；空为默认。</param>
    /// <param name="always">每页都排队。</param>
    /// <param name="attributes">额外属性。</param>
    void Module(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, IReadOnlyDictionary<string, string>? attributes = null);
}

/// <summary>
/// 本次请求的资源队列（请求作用域）：排队的句柄与内联片段，由 <c>{% head %}</c> / <c>{% footer %}</c> 按依赖顺序输出。
/// 在 <see cref="AssetHooks.Enqueue"/>、<c>Request.Resolved</c> 或模板 <c>{% asset 'x' %}</c> 里排队；视图里排队的资源在布局的 <c>{% head %}</c> 里来得及输出。
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "就是一个队列：按排队顺序输出")]
public interface IAssetQueue
{
    /// <summary>本次请求的 CSP 随机数（128 位，十六进制，不含需要编码的字符）：内联的 <c>&lt;style&gt;</c> / <c>&lt;script&gt;</c>（令牌、import map、内联片段）都带 <c>nonce</c>；模板里是 <c>{{ csp_nonce }}</c>。</summary>
    string Nonce { get; }

    /// <summary>显式排队的句柄，按排队顺序。</summary>
    IReadOnlyList<string> Handles { get; }

    /// <summary>排队。句柄没登记过时记一条警告并忽略（不让页面 500）。</summary>
    /// <param name="handle">句柄。</param>
    void Enqueue(string handle);

    /// <summary>取消排队（<c>Always</c> 的也能取消）。</summary>
    /// <param name="handle">句柄。</param>
    void Dequeue(string handle);

    /// <summary>是否排了队（显式排队或 <c>Always</c> 且未取消）。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>是否排队。</returns>
    bool IsEnqueued(string handle);

    /// <summary>加一段内联样式，输出在 <c>&lt;head&gt;</c> 排队样式之后，带 nonce。</summary>
    /// <param name="css">CSS。</param>
    void AddInlineStyle(string css);

    /// <summary>加一段内联脚本（相当于 <c>wp_add_inline_script</c> / <c>wp_localize_script</c>），带 nonce；<c>&lt;/script</c> 会被转义。</summary>
    /// <param name="js">JavaScript。</param>
    /// <param name="inHead">放在 <c>&lt;head&gt;</c>（排队脚本之后）而不是页脚。</param>
    void AddInlineScript(string js, bool inHead = false);
}

/// <summary><c>Assets.Enqueue</c> 的参数。</summary>
/// <param name="Queue">本次请求的队列。</param>
/// <param name="Request">当前请求。</param>
public sealed record AssetEnqueueArgs(IAssetQueue Queue, IRequestContext Request);

/// <summary>资源钩子。</summary>
public static class AssetHooks
{
    /// <summary>页面渲染前，决定本页排哪些资源（相当于 <c>wp_enqueue_scripts</c>）。处理器按 <see cref="IRequestContext"/> 判断页面类型再 <see cref="IAssetQueue.Enqueue"/>。</summary>
    public static readonly ActionHook<AssetEnqueueArgs> Enqueue = new("assets.enqueue");
}
