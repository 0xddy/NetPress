using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>更多边界在完整正文中只提供跳转锚点，摘要截取由整篇正文投影负责。</summary>
public sealed class MoreBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context) =>
        ValueTask.FromResult(PostData.ContentId(context.Context) is { } id
            ? new Html("<span id=\"more-" + id.ToString(CultureInfo.InvariantCulture) + "\"></span>")
            : Html.Empty);
}

/// <summary>分页边界不产生可见内容，由整篇正文投影切页。</summary>
public sealed class NextPageBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context) => ValueTask.FromResult(Html.Empty);
}

/// <summary>只在明确的文章正文入口执行切页与更多链接，普通模板树和编辑器预览保持完整。</summary>
internal sealed record ContentBodyProjection(BlockTree Tree, string Suffix)
{
    internal static async ValueTask<ContentBodyProjection> CreateAsync(BlockTree tree, BlockRenderOptions options, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (options.Preview || options.HookAnchor != BlockHookAnchors.PostContent || !tree.Blocks.Any(static block => block.Type is "core/more" or "core/nextpage"))
            return new(tree, "");
        var content = await PostData.CurrentAsync(options.Context, services, cancellationToken).ConfigureAwait(false);
        // 同步样板继承文章上下文，但它自己的树不是完整文章，不能再次按文章页码切片。
        if (content is not null && !tree.Equals(content.Body))
            return new(tree, "");
        var request = services.GetService<IRequestContext>();
        var id = PostData.ContentId(options.Context);
        var singular = request is null || request.IsSingular && request.Content?.Id == id;
        var count = BlockContentPagination.CountPages(tree);
        var page = singular ? Math.Clamp(request?.Page ?? 1, 1, count) : 1;
        var selected = BlockContentPagination.GetPage(tree, page);
        var more = selected.Blocks.ToList().FindIndex(static block => block.Type == "core/more");
        var permalink = content is null ? null : PostData.Permalink(services, content);
        if (singular && request?.IsFrontPage == true && services.GetService<IPermalinkRouter>() is { } router)
            permalink = router.FrontPage();
        var translator = PostData.Translator(services);
        var suffix = new StringBuilder();
        if (more >= 0)
        {
            var boundary = selected.Blocks[more];
            if (singular)
            {
                var hideTeaser = page == 1 && tree.Blocks.Any(static block => block.Type == "core/more" && block.GetBoolean("noTeaser") == true);
                if (hideTeaser)
                    selected.Blocks = selected.Blocks.Skip(more).ToArray();
                selected.Blocks = selected.Blocks.Where((block, index) => block.Type != "core/more" || index == (hideTeaser ? 0 : more)).ToArray();
            }
            else
            {
                selected.Blocks = selected.Blocks.Take(more).ToArray();
                if (permalink is not null && id is { } contentId)
                {
                    var label = boundary.GetString("customText");
                    if (string.IsNullOrEmpty(label))
                        label = translator["ContentBoundary.ReadMore"].Value;
                    suffix.Append(" <a class=\"more-link\" href=\"").Append(Html.Escape(permalink + "#more-" + contentId.ToString(CultureInfo.InvariantCulture)))
                        .Append("\">").Append(Html.Escape(label)).Append("</a>");
                }
            }
        }
        if (count > 1 && permalink is not null)
        {
            suffix.Append("<nav class=\"page-links post-nav-links\" aria-label=\"").Append(Html.Escape(translator["ContentBoundary.Pages"].Value)).Append("\">")
                .Append(Html.Escape(translator["ContentBoundary.PageLinks"].Value));
            for (var number = 1; number <= count; number++)
            {
                suffix.Append(' ');
                var text = number.ToString(CultureInfo.InvariantCulture);
                if (number == page)
                {
                    suffix.Append("<span aria-current=\"page\" class=\"post-page-numbers current\">").Append(text).Append("</span>");
                }
                else
                {
                    suffix.Append("<a class=\"post-page-numbers\" href=\"").Append(Html.Escape(number == 1 ? permalink : QueryHelpers.AddQueryString(permalink, "page", text)))
                        .Append("\">").Append(text).Append("</a>");
                }
            }
            suffix.Append("</nav>");
        }
        return new(selected, suffix.ToString());
    }
}
