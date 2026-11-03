using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;

namespace NetPress.Blocks;

/// <summary>内联导航菜单的容器；子区块按作者顺序生成列表项。</summary>
public sealed class NavigationBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        const string nested = "netpress.insideNavigation";
        if (context.Context.ContainsKey(nested))
            return Html.Empty;
        var childContext = new Dictionary<string, object?>(context.Context, StringComparer.Ordinal) { [nested] = true };
        Html items;
        if (context.Attrs.TryGetProperty("ref", out var reference) && reference.ValueKind == JsonValueKind.Number)
        {
            if (!reference.TryGetInt64(out var id) || id <= 0)
                return Html.Empty;
            context.AddCacheTag("content:" + id.ToString(CultureInfo.InvariantCulture));
            var store = context.Services.GetService<IContentStore>();
            var renderer = context.Services.GetService<IBlockRenderer>();
            if (store is null || renderer is null || await store.GetAsync(id, context.CancellationToken).ConfigureAwait(false)
                is not { Type: NavigationContent.Type, Status: ContentStatus.Published, Password: null or "" } menu)
            {
                return Html.Empty;
            }
            items = await renderer.RenderAsync(menu.Body, context.Options with { Context = childContext }, context.CancellationToken).ConfigureAwait(false);
        }
        else if (context.Block.Children.Count == 0)
        {
            items = await NavigationFallback.RenderAsync(context, childContext).ConfigureAwait(false);
        }
        else
        {
            items = await context.RenderChildrenAsync(childContext).ConfigureAwait(false);
        }
        if (items.Value.Length == 0 && !context.Options.Preview)
            return Html.Empty;
        var label = context.Block.GetString("ariaLabel");
        var aria = string.IsNullOrWhiteSpace(label) ? "" : $" aria-label=\"{Html.Escape(label)}\"";
        var mode = context.Block.GetString("overlayMenu") switch { "never" => "never", "always" => "always", _ => "mobile" };
        var controls = "";
        if (!context.Options.Preview && mode != "never")
        {
            context.Services.GetService<NavigationAssets>()?.Enqueue();
            var translator = PostData.Translator(context.Services);
            var open = Html.Escape(translator["NpText.OpenMenu"].Value);
            var close = Html.Escape(translator["Navigation.CloseMenu"].Value);
            var dialog = string.IsNullOrWhiteSpace(label) ? Html.Escape(translator["MenusPlugin.Menus"].Value) : Html.Escape(label);
            controls = $"<button type=\"button\" class=\"np-navigation__open\" hidden aria-label=\"{open}\" aria-haspopup=\"dialog\"><svg aria-hidden=\"true\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"M3 7h18v1.5H3zm0 8h18v1.5H3z\" fill=\"currentColor\"/></svg></button>"
                + $"<dialog class=\"np-navigation__dialog\" aria-label=\"{dialog}\" aria-modal=\"true\"><button type=\"button\" class=\"np-navigation__close\" aria-label=\"{close}\"><svg aria-hidden=\"true\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"m5 5 14 14m0-14L5 19\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.5\"/></svg></button></dialog>";
        }
        return new Html($"<nav{context.Wrapper("np-navigation")}{aria} data-np-overlay=\"{mode}\">{controls}<ul class=\"np-navigation__list\">{items.Value}</ul></nav>\n");
    }
}

/// <summary>导航链接和子菜单共用作者属性、地址清洗和内容可见性检查。</summary>
public sealed class NavigationItemBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var label = block.GetString("label") ?? "";
        if (!context.Options.Preview && label is "" or "0")
            return Html.Empty;
        var kind = block.GetString("kind");
        var postLink = kind == "post-type" || block.GetString("entityType") is "post" or "page";
        var current = false;
        if (postLink && context.Attrs.TryGetProperty("targetId", out var target) && target.ValueKind == JsonValueKind.Number && target.TryGetInt64(out var id))
        {
            context.AddCacheTag("content:" + id.ToString(CultureInfo.InvariantCulture));
            if (!context.Context.TryGetValue(NavigationFallback.PublishedTargets, out var targets) || targets is not HashSet<long> known || !known.Contains(id))
            {
                var store = context.Services.GetService<IContentStore>();
                if (store is null || await store.GetAsync(id, context.CancellationToken).ConfigureAwait(false) is not { Status: ContentStatus.Published })
                    return Html.Empty;
            }
            current = PostData.ContentId(context.Context) == id;
        }

        var description = block.GetString("description");
        var rawUrl = block.GetString("url");
        var url = rawUrl == "" ? "" : BlockSchema.NavigationUrl(rawUrl);
        var submenu = block.Type == "core/navigation-submenu";
        var css = submenu ? "np-navigation-item np-navigation-submenu" : "np-navigation-item";
        var html = new StringBuilder("<li").Append(context.Wrapper(current ? css + " current-menu-item" : css)).Append('>');
        html.Append("<a class=\"np-navigation-item__content\"");
        if (url is not null)
            html.Append(" href=\"").Append(Html.Escape(url)).Append('"');
        if (current)
            html.Append(" aria-current=\"page\"");
        var rel = block.GetString("rel");
        if (block.GetBoolean("opensInNewTab"))
        {
            html.Append(" target=\"_blank\"");
            rel = BlockSchema.BlankTargetRel(rel);
        }
        if (!string.IsNullOrWhiteSpace(rel))
            html.Append(" rel=\"").Append(Html.Escape(rel)).Append('"');
        if (block.GetString("title") is { } title)
            html.Append(" title=\"").Append(Html.Escape(title)).Append('"');
        var sanitizer = context.Services.GetService<IRichTextSanitizer>();
        html.Append("><span class=\"np-navigation-item__label\">").Append(sanitizer?.SanitizeBlockInline(label) ?? Html.Escape(label)).Append("</span>");
        if (!string.IsNullOrEmpty(description))
            html.Append("<span class=\"np-navigation-item__description\">").Append(sanitizer?.SanitizeBlockInline(description) ?? Html.Escape(description)).Append("</span>");
        html.Append("</a>");
        if (submenu && context.ChildrenHtml.Value.Length > 0)
        {
            if (!context.Options.Preview)
                context.Services.GetService<NavigationAssets>()?.Enqueue();
            using var labelDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(label);
            var plain = labelDocument.Body?.TextContent ?? "";
            var translator = PostData.Translator(context.Services);
            var toggle = translator["Navigation.ToggleSubmenu", plain].Value;
            html.Append("<button type=\"button\" class=\"np-navigation__toggle\" hidden aria-expanded=\"false\" aria-label=\"")
                .Append(Html.Escape(toggle)).Append("\"><span aria-hidden=\"true\">⌄</span></button><ul class=\"np-navigation__submenu-list\">")
                .Append(context.ChildrenHtml.Value).Append("</ul>");
        }
        return new Html(html.Append("</li>\n").ToString());
    }
}
