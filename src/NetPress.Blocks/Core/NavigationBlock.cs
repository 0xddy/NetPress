using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Shells;
using NetPress.Sites;

namespace NetPress.Blocks;

/// <summary>内联导航菜单的容器；子区块按作者顺序生成列表项。</summary>
public sealed class NavigationBlock : BlockRenderer
{
    internal const string TargetLookupKey = "netpress.navigation.targetLookup";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        const string nested = "netpress.insideNavigation";
        if (context.Context.ContainsKey(nested))
            return Html.Empty;
        var childContext = new Dictionary<string, object?>(context.Context, StringComparer.Ordinal) { [nested] = true, [ListItems] = true };
        childContext[SubmenuVisibility] = context.Attrs.TryGetProperty("openSubmenusOnClick", out var legacy) && legacy.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? (legacy.GetBoolean() ? "click" : "hover") : context.Block.GetString("submenuVisibility") ?? "hover";
        childContext[SubmenuIcons] = context.Block.GetBoolean("showSubmenuIcon", fallback: true);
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

            await PreloadTargetsAsync(store, menu.Body.Blocks, childContext, context.CancellationToken).ConfigureAwait(false);
            items = await renderer.RenderAsync(menu.Body, context.Options with { Context = childContext }, context.CancellationToken).ConfigureAwait(false);
        }
        else if (context.Block.Children.Count == 0)
        {
            items = await NavigationFallback.RenderAsync(context, childContext).ConfigureAwait(false);
        }
        else
        {
            if (context.Services.GetService<IContentStore>() is { } store)
            {
                await PreloadTargetsAsync(store, context.Block.Children, childContext, context.CancellationToken).ConfigureAwait(false);
            }

            items = await context.RenderChildrenAsync(childContext).ConfigureAwait(false);
        }
        var label = context.Block.GetString("ariaLabel");
        var aria = string.IsNullOrWhiteSpace(label) ? "" : $" aria-label=\"{Html.Escape(label)}\"";
        var mode = context.Context.ContainsKey(OverlayContext) ? "never" :
            context.Block.GetString("overlayMenu") switch { "never" => "never", "always" => "always", _ => "mobile" };
        var overlay = mode != "never" && !context.Options.Preview ? await RenderOverlayAsync(context).ConfigureAwait(false) : "";
        if (items.Value.Length == 0 && overlay.Length == 0 && !context.Options.Preview)
            return Html.Empty;
        var controls = "";
        if (mode != "never" && context.Options.Preview && context.Context.GetValueOrDefault(BlockContextKeys.TemplatePartPreview) is true)
            controls = $"<span class=\"np-navigation__preview-trigger\" aria-hidden=\"true\">{MenuTrigger(context)}</span>";
        if (!context.Options.Preview && mode != "never")
        {
            context.Services.GetService<NavigationAssets>()?.Enqueue();
            var translator = PostData.Translator(context.Services);
            var open = Html.Escape(translator["NpText.OpenMenu"].Value);
            var close = Html.Escape(translator["Navigation.CloseMenu"].Value);
            var dialog = string.IsNullOrWhiteSpace(label) ? Html.Escape(translator["MenusPlugin.Menus"].Value) : Html.Escape(label);
            var customClose = false;
            if (overlay.Length > 0)
            {
                using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(overlay);
                customClose = document.QuerySelector("button.np-navigation__custom-close") is not null;
                foreach (var image in document.QuerySelectorAll("img"))
                    image.SetAttribute("fetchpriority", "low");
                overlay = $"<div class=\"np-navigation__overlay-content\">{document.Body?.InnerHtml}</div>";
            }
            var closeButton = customClose ? "" : $"<button type=\"button\" class=\"np-navigation__close\" aria-label=\"{close}\">{NavigationOverlayCloseBlock.Icon}</button>";
            var trigger = MenuTrigger(context);
            controls = $"<button type=\"button\" class=\"np-navigation__open\" hidden aria-label=\"{open}\" aria-haspopup=\"dialog\">{trigger}</button>"
                + $"<dialog class=\"np-navigation__dialog\" aria-label=\"{dialog}\" aria-modal=\"true\">{closeButton}{overlay}</dialog>";
        }
        var layout = BlockLayout.Build(context.Definition, context.Attrs);
        var listClass = "np-navigation__list" + (layout is null ? "" : " is-layout-" + layout.Mode + " " + layout.ClassName)
            + (BlockLayout.FlexClasses(context.Attrs) is { } flex ? " " + flex : "");
        var wrapper = context.WrapperAttributes;
        var colors = NavigationColors(context);
        if (colors.Length > 0)
            wrapper = wrapper with { Style = string.IsNullOrEmpty(wrapper.Style) ? colors : wrapper.Style.TrimEnd(';') + ";" + colors };
        var rootClass = layout is { Mode: "flex" } ? "np-navigation " + layout.ClassName : "np-navigation";
        return new Html($"<nav{wrapper.ToAttributes(rootClass)}{aria} data-np-overlay=\"{mode}\">{controls}<ul class=\"{listClass}\">{items.Value}</ul></nav>\n");
    }

    private static async Task PreloadTargetsAsync(IContentStore store, IReadOnlyList<Block> blocks, Dictionary<string, object?> childContext, CancellationToken cancellationToken)
    {
        var ids = new HashSet<long>();
        CollectTargetIds(blocks, ids, depth: 0);
        if (ids.Count == 0 || ids.Count > ContentQuery.MaxPageSize)
        {
            return;
        }

        var page = await store.QueryAsync(new ContentQuery { Ids = [.. ids], Statuses = [ContentStatus.Published], PageSize = ContentQuery.MaxPageSize }, cancellationToken).ConfigureAwait(false);
        childContext[TargetLookupKey] = page.Items.ToDictionary(static item => item.Id);
    }

    private static void CollectTargetIds(IReadOnlyList<Block> blocks, HashSet<long> ids, int depth)
    {
        if (depth >= 32)
        {
            return;
        }

        foreach (var block in blocks)
        {
            var kind = block.GetString("kind");
            var entityType = block.GetString("entityType");
            if ((kind == "post-type" || entityType is "post" or "page") &&
                block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
                attrs.TryGetProperty("targetId", out var target) &&
                target.ValueKind == JsonValueKind.Number &&
                target.TryGetInt64(out var id) && id > 0)
            {
                ids.Add(id);
            }

            if (block.Children.Count > 0)
            {
                CollectTargetIds(block.Children, ids, depth + 1);
            }
        }
    }

    private static string MenuTrigger(BlockRenderContext context)
    {
        if (context.Block.GetBoolean("hasIcon", true))
            return context.Block.GetString("icon") == "menu" ? MenuIcon : HandleIcon;
        var translator = PostData.Translator(context.Services);
        return Html.Escape(translator["Navigation.Menu"].Value);
    }

    private static string NavigationColors(BlockRenderContext context)
    {
        var block = context.Block;
        return Variable("--np-navigation-text", NavigationColor(block, "textColor", "customTextColor")) +
            Variable("--np-navigation-background", NavigationColor(block, "backgroundColor", "customBackgroundColor")) +
            Variable("--np-navigation-popup-text", NavigationColor(block, "overlayTextColor", "customOverlayTextColor")
                ?? context.Context.GetValueOrDefault(OverlayTextContext) as string) +
            Variable("--np-navigation-popup-background", NavigationColor(block, "overlayBackgroundColor", "customOverlayBackgroundColor")
                ?? context.Context.GetValueOrDefault(OverlayBackgroundContext) as string);

        static string Variable(string name, string? value) => value is null ? "" : name + ":" + value + ";";
    }

    private static string? NavigationColor(Block block, string preset, string custom) =>
        (block.GetString(preset) is { Length: > 0 } slug ? BlockBorder.Color("var:preset|color|" + slug) : null)
        ?? BlockBorder.Color(BlockElements.StoredColor(block.GetString(custom)));

    private const string OverlayContext = "netpress.insideNavigationOverlay";
    private const string OverlayTextContext = "netpress.navigationOverlayText";
    private const string OverlayBackgroundContext = "netpress.navigationOverlayBackground";
    internal const string ListItems = "netpress.navigation.listItems";
    internal const string SubmenuVisibility = "netpress.navigation.submenuVisibility";
    internal const string SubmenuIcons = "netpress.navigation.submenuIcons";

    // 响应式菜单移动同一棵列表。通用区块保留自身标记，外面补一个合法的列表项。
    internal static Html WrapListItem(string type, Html content, bool insideSubmenu)
    {
        if (content.Value.Length == 0)
            return content;
        var classes = type switch
        {
            "core/page-list" when !insideSubmenu => "np-navigation-item np-navigation-item--page-list",
            "core/buttons" or "core/search" or "core/social-links" or "core/spacer" or "core/icon" or
                "core/site-title" or "core/site-logo" or "core/loginout" => "np-navigation-item",
            _ => null,
        };
        return classes is null ? content : new Html($"<li class=\"{classes}\">{content.Value}</li>");
    }
    private const string HandleIcon = "<svg fill=\"currentColor\" aria-hidden=\"true\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><rect x=\"4\" y=\"7.5\" width=\"16\" height=\"1.5\"/><rect x=\"4\" y=\"15\" width=\"16\" height=\"1.5\"/></svg>";
    private const string MenuIcon = "<svg fill=\"currentColor\" aria-hidden=\"true\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"M5 5v1.5h14V5H5zm0 7.8h14v-1.5H5v1.5zM5 19h14v-1.5H5V19z\"/></svg>";

    private static async Task<string> RenderOverlayAsync(BlockRenderContext context)
    {
        var theme = context.Services.GetService<ShellDescriptor>()?.Theme;
        if (theme is null || NavigationOverlayTemplate.ResolveSlug(context.Block.GetString("overlay"), theme) is not { } slug ||
            context.Services.GetService<IContentStore>() is not { } store || context.Services.GetService<IBlockRenderer>() is not { } renderer)
        {
            return "";
        }
        var template = await store.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug(theme, slug), context.CancellationToken).ConfigureAwait(false);
        BlockTree? body;
        if (template is not null)
            context.AddCacheTag("content:" + template.Id.ToString(CultureInfo.InvariantCulture));
        if (template is not { Status: ContentStatus.Published, Password: null or "" })
        {
            body = context.Services.GetService<INavigationOverlayFiles>() is { } files
                ? await files.ReadAsync(theme, slug, context.CancellationToken).ConfigureAwait(false) : null;
        }
        else
        {
            if (!template.Fields.TryGetValue(NavigationOverlayTemplate.ThemeField, out var owner) || owner.ValueKind != JsonValueKind.String || owner.GetString() != theme ||
                !template.Fields.TryGetValue(NavigationOverlayTemplate.SlugField, out var name) || name.ValueKind != JsonValueKind.String || name.GetString() != slug)
            {
                return "";
            }
            body = template.Body;
        }
        if (body is null || body.IsEmpty)
            return "";
        var overlayContext = new Dictionary<string, object?>(context.Context, StringComparer.Ordinal)
        {
            [OverlayContext] = true,
            [OverlayTextContext] = NavigationColor(context.Block, "overlayTextColor", "customOverlayTextColor"),
            [OverlayBackgroundContext] = NavigationColor(context.Block, "overlayBackgroundColor", "customOverlayBackgroundColor"),
        };
        var result = await renderer.RenderAsync(body, context.Options with { Context = overlayContext }, context.CancellationToken).ConfigureAwait(false);
        return result.Value.Trim();
    }

}

/// <summary>导航链接和子菜单共用作者属性、地址清洗和内容可见性检查。</summary>
public sealed class NavigationItemBlock : BlockRenderer
{
    internal const string InsideSubmenu = "netpress.navigation.insideSubmenu";
    private static readonly IReadOnlyDictionary<string, object?> SubmenuContext = new Dictionary<string, object?>
    {
        [InsideSubmenu] = true,
        [NavigationBlock.ListItems] = true,
    };

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var home = block.Type == "core/home-link";
        var label = block.GetString("label") ?? "";
        if (home && string.IsNullOrWhiteSpace(label))
            label = PostData.Translator(context.Services)["ThemeDesign.Home"].Value;
        if (!context.Options.Preview && label is "" or "0")
            return Html.Empty;
        var kind = block.GetString("kind");
        var entityType = block.GetString("entityType");
        var postLink = kind == "post-type" || entityType is "post" or "page";
        var rawUrl = home ? context.Services.GetService<ISiteInfo>()?.Current.Absolute("/") ?? "/" : block.GetString("url");
        var request = context.Services.GetService<IRequestContext>();
        var current = home && !context.Options.Preview && request?.IsFrontPage == true;
        if (postLink && context.Attrs.TryGetProperty("targetId", out var target) && target.ValueKind == JsonValueKind.Number && target.TryGetInt64(out var id))
        {
            context.AddCacheTag("content:" + id.ToString(CultureInfo.InvariantCulture));
            var followPermalink = kind == "post-type" && !string.IsNullOrEmpty(entityType) && block.Bindings?.ContainsKey("url") != true;
            if (!context.Context.TryGetValue(NavigationFallback.PublishedTargets, out var targets) || targets is not HashSet<long> known || !known.Contains(id))
            {
                Content? content = null;
                if (context.Context.TryGetValue(NavigationBlock.TargetLookupKey, out var lookupObj) && lookupObj is IReadOnlyDictionary<long, Content> lookup)
                {
                    if (!lookup.TryGetValue(id, out content))
                        return Html.Empty;
                }
                else
                {
                    var store = context.Services.GetService<IContentStore>();
                    if (store is null || await store.GetAsync(id, context.CancellationToken).ConfigureAwait(false) is not { Status: ContentStatus.Published } loaded)
                        return Html.Empty;
                    content = loaded;
                }

                if (followPermalink && entityType == content.Type && context.Services.GetService<IPermalinkRouter>()?.PermalinkFor(content) is { } permalink)
                    rawUrl = permalink;
            }
            var currentId = context.Options.Preview || request is not { IsResolved: true }
                ? PostData.ContentId(context.Context)
                : request.IsPostsPage ? request.Route.ContentId : request.Content?.Id;
            current = currentId == id;
        }

        var description = block.GetString("description");
        var url = rawUrl == "" ? "" : BlockSchema.NavigationUrl(rawUrl);
        var submenu = block.Type == "core/navigation-submenu";
        var visibility = context.Context.GetValueOrDefault(NavigationBlock.SubmenuVisibility) as string;
        var css = submenu ? "np-navigation-item np-navigation-submenu" + (visibility == "always" ? " np-navigation-submenu--always" : "")
            : home ? "np-navigation-item np-block-home-link wp-block-home-link" : "np-navigation-item";
        var html = new StringBuilder("<li").Append(context.Wrapper(current ? css + " current-menu-item" : css)).Append('>');
        html.Append(home ? "<a class=\"np-navigation-item__content wp-block-home-link__content\"" : "<a class=\"np-navigation-item__content\"");
        if (url is not null)
            html.Append(" href=\"").Append(Html.Escape(url)).Append('"');
        if (current)
            html.Append(" aria-current=\"page\"");
        var rel = home ? "home" : block.GetString("rel");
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
        var safeLabel = sanitizer?.SanitizeBlockInline(label) ?? Html.Escape(label);
        html.Append("><span class=\"np-navigation-item__label\">").Append(safeLabel).Append("</span>");
        if (!string.IsNullOrEmpty(description))
            html.Append("<span class=\"np-navigation-item__description\">").Append(sanitizer?.SanitizeBlockInline(description) ?? Html.Escape(description)).Append("</span>");
        html.Append("</a>");
        var children = submenu ? await context.RenderChildrenAsync(SubmenuContext).ConfigureAwait(false) : Html.Empty;
        if (children.Value.Length > 0)
        {
            if (visibility != "always")
            {
                using var labelDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(safeLabel);
                var plain = labelDocument.Body?.TextContent ?? "";
                AppendToggle(html, context, plain, safeLabel, visibility);
            }
            else
            {
                AppendAlwaysIndicator(html, context);
            }
            html.Append("<ul class=\"np-navigation__submenu-list\">").Append(children.Value).Append("</ul>");
        }
        return new Html(html.Append("</li>\n").ToString());
    }

    private const string SubmenuIcon = "<svg width=\"12\" height=\"12\" viewBox=\"0 0 12 12\" fill=\"none\" focusable=\"false\"><path d=\"M1.50002 4L6.00002 8L10.5 4\" stroke=\"currentColor\" stroke-width=\"1.5\"/></svg>";

    internal static void AppendAlwaysIndicator(StringBuilder html, BlockRenderContext context)
    {
        if (context.Context.GetValueOrDefault(NavigationBlock.SubmenuIcons) is not false)
            html.Append("<span class=\"np-navigation__indicator np-navigation__always-indicator\" aria-hidden=\"true\">").Append(SubmenuIcon).Append("</span>");
    }

    internal static void AppendToggle(StringBuilder html, BlockRenderContext context, string plain, string safeLabel, string? visibility)
    {
        if (!context.Options.Preview)
            context.Services.GetService<NavigationAssets>()?.Enqueue();
        var translator = PostData.Translator(context.Services);
        var toggle = translator["Navigation.ToggleSubmenu", plain].Value;
        html.Append("<button type=\"button\" class=\"np-navigation__toggle\" hidden aria-expanded=\"false\" aria-label=\"").Append(Html.Escape(toggle)).Append('"');
        if (visibility == "click")
            html.Append(" data-trigger=\"click\"");
        if (context.Context.GetValueOrDefault(NavigationBlock.SubmenuIcons) is false)
            html.Append(" data-indicator=\"none\"");
        html.Append('>');
        if (visibility == "click")
            html.Append("<span class=\"np-navigation-item__label\">").Append(safeLabel).Append("</span>");
        html.Append("<span class=\"np-navigation__indicator\" aria-hidden=\"true\">").Append(SubmenuIcon).Append("</span></button>");
    }
}

/// <summary>覆盖层模板可自行放置关闭按钮，支持图标、文字及两者组合。</summary>
public sealed class NavigationOverlayCloseBlock : BlockRenderer
{
    internal const string Icon = "<svg aria-hidden=\"true\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"m5 5 14 14m0-14L5 19\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.5\"/></svg>";

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var translator = PostData.Translator(context.Services);
        var text = context.Block.GetString("text") is { Length: > 0 } label ? label : translator["Common.Close"].Value;
        var mode = context.Block.GetString("displayMode");
        var markup = context.Services.GetService<IRichTextSanitizer>()?.SanitizeBlockInline(text) ?? Html.Escape(text);
        var aria = "";
        var content = mode == "text" ? "" : Icon;
        if (mode is "text" or "both")
        {
            content += $"<span>{markup}</span>";
        }
        else
        {
            var name = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup).Body?.TextContent;
            aria = $" aria-label=\"{Html.Escape(string.IsNullOrWhiteSpace(name) ? translator["Common.Close"].Value : name)}\"";
        }
        return ValueTask.FromResult(new Html($"<button type=\"button\"{context.Wrapper("np-navigation__custom-close")}{aria}>{content}</button>\n"));
    }
}
