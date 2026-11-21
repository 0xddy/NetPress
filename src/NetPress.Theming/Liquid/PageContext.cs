using System.Security.Claims;
using System.Text;
using NetPress.Caching;
using NetPress.Routing;
using NetPress.Theming.Assets;
using NetPress.Theming.Views;
using NetPress.Users;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 每个请求一份：<c>{% head %}</c> / <c>{% footer %}</c> / <c>{% paginate %}</c> 要输出的东西。
/// 放在 <c>TemplateContext.AmbientValues</c> 里，模板本身看不到它。
/// </summary>
public sealed class PageContext
{
    private const int FragmentBudget = 512 * 1024;
    private List<(IPublicReadEntry Entry, byte[] Value)>? _fragments;
    private int _fragmentBytes;
    /// <summary>AmbientValues 里的键。</summary>
    public const string AmbientKey = "np.page";

    /// <summary>文档标题（已过 <c>Render.Title</c>）。</summary>
    public required string Title { get; init; }

    /// <summary>meta description。</summary>
    public string? Description { get; init; }

    /// <summary>canonical URL。</summary>
    public required string? Canonical { get; init; }

    /// <summary>令牌 CSS（<c>:root { --np-… }</c>）；没有为 <see langword="null"/>。</summary>
    public string? TokensCss { get; init; }

    /// <summary>本页排队的资源（样式、脚本、模块、内联片段）与 CSP 随机数。</summary>
    public required PageAssets Assets { get; init; }

    /// <summary>全局样式表地址（<c>/_themes/_styles/{hash}.css</c>）；没有样式为 <see langword="null"/>。</summary>
    public string? StylesHref { get; init; }

    /// <summary>仅用于当前预览请求的全局样式。</summary>
    public string? PreviewStylesCss { get; init; }

    /// <summary><c>Render.Head</c> 累积的 HTML。</summary>
    public required Html HeadHtml { get; init; }

    /// <summary><c>Render.Footer</c> 累积的 HTML。</summary>
    public required Html FooterHtml { get; init; }

    /// <summary>分页信息；非列表页为 <see langword="null"/>。</summary>
    public PaginationView? Pagination { get; init; }

    /// <summary>当前访客的身份，给 <c>can</c> 过滤器。</summary>
    public required ClaimsPrincipal Principal { get; init; }

    /// <summary>内容资源授权，给 <c>can</c> 过滤器。</summary>
    public IContentAuthorizer? Authorizer { get; init; }

    /// <summary>按位置解析好的菜单，给 <c>{% menu %}</c> 标签。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<MenuItemView>> Menus { get; init; } = new Dictionary<string, IReadOnlyList<MenuItemView>>(StringComparer.Ordinal);

    /// <summary>本次请求的服务作用域（标签里取存储、钩子）。</summary>
    public IServiceProvider? Services { get; init; }

    /// <summary>当前请求上下文。</summary>
    public IRequestContext? Request { get; init; }

    internal bool UseTemplateExamples { get; init; }

    /// <summary>防伪字段（<c>{% csrf %}</c> 与 <c>{% form %}</c> 输出）。</summary>
    public Html? CsrfField
    {
        get
        {
            MarkFragmentEffect();
            return field ?? DeferredCsrfField?.Value;
        }
        init;
    }

    internal Lazy<Html>? DeferredCsrfField { get; init; }
    internal Func<string?>? ReadCreatedCsrfToken { get; init; }

    internal bool CacheFragments { get; init; }
    internal IPageCacheFeature? DocumentCache { get; init; }
    internal long FragmentEffects { get; private set; }

    internal void MarkFragmentEffect() => FragmentEffects++;

    internal void StageFragment(IPublicReadEntry entry, string output)
    {
        var length = Encoding.UTF8.GetByteCount(output);
        if (length == 0 || length > FragmentBudget - _fragmentBytes)
            return;

        (_fragments ??= []).Add((entry, Encoding.UTF8.GetBytes(output)));
        _fragmentBytes += length;
    }

    internal async ValueTask PublishFragmentsAsync()
    {
        if (_fragments is not { } fragments)
            return;

        foreach (var (entry, value) in fragments)
            await entry.WriteAsync(value, CancellationToken);
    }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; init; }
}
