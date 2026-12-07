using NetPress.Hooks;
using NetPress.Routing;

namespace NetPress.Rendering;

/// <summary>选模板时的附带信息。</summary>
/// <param name="Request">请求上下文。</param>
/// <param name="Candidates">候选名列表（过滤后的）。</param>
public sealed record TemplateSelectedArgs(IRequestContext Request, IReadOnlyList<string> Candidates);

/// <summary>模板解析钩子（16「模板层级」）。</summary>
public static class TemplateHooks
{
    /// <summary>候选模板名列表，按优先顺序，不含 <c>templates/</c> 前缀与 <c>.liquid</c> 后缀。插件可增删，比如给自定义路由加 <c>shop-cart</c>。相当于 WordPress 的 <c>{type}_template_hierarchy</c>。</summary>
    public static readonly FilterHook<IReadOnlyList<string>, IRequestContext> Candidates = new("template.candidates");

    /// <summary>最终选中的模板路径（如 <c>templates/single-post.liquid</c>），可改。相当于 WordPress 的 <c>template_include</c>。</summary>
    public static readonly FilterHook<string, TemplateSelectedArgs> Selected = new("template.selected");
}

/// <summary>渲染钩子。<c>{% head %}</c> 与 <c>{% footer %}</c> 输出这两个过滤器累积的 HTML（相当于 <c>wp_head</c> / <c>wp_footer</c>）。</summary>
public static class RenderHooks
{
    /// <summary>在元数据接管前异步微调主题默认 <see cref="PageMetadata.Title"/>、<see cref="PageMetadata.Description"/> 与 <see cref="PageMetadata.Canonical"/>，不阻断后续 <see cref="Metadata"/> 接管。</summary>
    public static readonly AsyncFilterHook<PageMetadata, IRequestContext> MetadataDefaults = new("render.metadata-defaults");

    /// <summary>生成整个页面 SEO 元数据。可在默认 SEO 生成器之前接管，避免输出重复标签。</summary>
    public static readonly TakeoverHook<PageMetadataArgs, PageMetadata> Metadata = new("render.metadata");

    /// <summary>追加到 <c>&lt;head&gt;</c> 末尾的 HTML：meta、结构化数据、feed 链接。处理器把自己的片段接在传入值后面；异步、带 <c>HookContext</c>（能查媒体、作者、设置）。相当于 WordPress 的 <c>wp_head</c>。</summary>
    public static readonly AsyncFilterHook<Html, IRequestContext> Head = new("render.head");

    /// <summary>追加到 <c>&lt;/body&gt;</c> 前的 HTML：脚本、统计代码。异步、带 <c>HookContext</c>。相当于 WordPress 的 <c>wp_footer</c>。</summary>
    public static readonly AsyncFilterHook<Html, IRequestContext> Footer = new("render.footer");

    /// <summary>文档标题（<c>&lt;title&gt;</c>）。相当于 WordPress 的 <c>pre_get_document_title</c>。</summary>
    public static readonly FilterHook<string, IRequestContext> Title = new("render.title");

    /// <summary><c>&lt;body&gt;</c> 的 class 列表（空格分隔）。相当于 WordPress 的 <c>body_class</c>。</summary>
    public static readonly FilterHook<string, IRequestContext> BodyClass = new("render.body-class");

    /// <summary>区域的输出（以区域名为键）：值是用户放置的区块渲染结果，插件可往区域里加东西（相当于 WordPress 的小工具与 <c>dynamic_sidebar</c>）。</summary>
    public static readonly KeyedFilterHook<Html, RegionArgs> Region = new("render.region");
}

/// <summary>主题输出的 SEO 元数据。普通文本由主题编码，附加 HTML 由生成方编码。</summary>
/// <param name="Title">文档标题。</param>
/// <param name="Description">描述，空时省略。</param>
/// <param name="Canonical">规范地址，空时省略。</param>
/// <param name="Extra">robots、分享卡片或结构化数据等附加标签。</param>
public sealed record PageMetadata(string Title, string? Description, string? Canonical, Html Extra);

/// <summary>生成元数据的参数。</summary>
/// <param name="Request">已解析的页面请求。</param>
/// <param name="Defaults">主题提供的标题、描述与规范地址。</param>
public sealed record PageMetadataArgs(IRequestContext Request, PageMetadata Defaults);

/// <summary><c>Render.Region</c> 的参数。</summary>
/// <param name="Region">区域名。</param>
/// <param name="Request">当前请求。</param>
public sealed record RegionArgs(string Region, IRequestContext Request);
