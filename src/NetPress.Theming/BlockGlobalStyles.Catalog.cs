using System.Collections.Frozen;
using NetPress.Blocks;

namespace NetPress.Theming;

internal sealed partial class BlockGlobalStyles
{
    // 原版全局样式目录与实际区块定义的交集。新块要先确认主题和画布的渲染目标再加入。
    private static readonly FrozenSet<string> ExpandedBlocks = new[]
    {
        "core/accordion", "core/accordion-item", "core/accordion-heading", "core/accordion-panel",
        "core/tabs", "core/tab-list", "core/tab-panels", "core/tab-panel", "core/spacer",
        "core/embed", "core/file", "core/math", "core/media-text", "core/playlist", "core/footnotes", "core/icon",
        "core/archives", "core/calendar", "core/categories", "core/latest-comments", "core/latest-posts", "core/page-list", "core/rss", "core/tag-cloud",
        "core/navigation-submenu", "core/home-link", "core/navigation-overlay-close", "core/site-logo", "core/avatar", "core/loginout", "core/breadcrumbs",
        "core/post-content", "core/post-author", "core/post-author-name", "core/post-author-biography",
        "core/post-comments-count", "core/post-comments-link", "core/post-terms", "core/post-navigation-link",
        "core/post-template", "core/post-time-to-read", "core/query-title", "core/query-no-results", "core/query-total",
        "core/query-pagination-next", "core/query-pagination-numbers", "core/query-pagination-previous",
        "core/term-count", "core/term-description", "core/term-name", "core/term-template",
        "core/comments", "core/comment-template", "core/comment-author-name", "core/comment-content", "core/comment-date",
        "core/comment-edit-link", "core/comment-reply-link", "core/comments-title", "core/post-comments-form",
        "core/comments-pagination", "core/comments-pagination-next", "core/comments-pagination-numbers", "core/comments-pagination-previous",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static Dictionary<string, IReadOnlyList<string>> BuildCatalog(IBlockRegistry registry, IBlockStyleRegistry variants)
    {
        var catalog = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var advanced = AdvancedCatalog();
        foreach (var (type, keys) in Supported)
            catalog[type] = PropertiesFor(type, keys);
        foreach (var type in ExpandedBlocks)
        {
            if (registry.Find(type) is not { Render.Kind: not BlockRenderKind.None } definition)
                continue;
            var keys = AuthoringProperties(definition).ToArray();
            if (keys.Length != 0)
                catalog[type] = PropertiesFor(type, keys);
        }
        return catalog;

        IReadOnlyList<string> PropertiesFor(string type, IEnumerable<string> keys) =>
            Array.AsReadOnly(ScopedProperties(type, [.. keys.Concat(advanced.GetValueOrDefault(type) ?? []).Append("css").Distinct(StringComparer.Ordinal)], variants));
    }

    private static IEnumerable<string> AuthoringProperties(BlockDefinition definition)
    {
        var supports = definition.Supports;
        if (supports.TextColor)
            yield return "color";
        if (supports.BackgroundColor)
            yield return "backgroundColor";
        if (supports.Gradients)
            yield return "gradient";
        if (supports.FontFamily)
            yield return "fontFamily";
        if (supports.FontSize)
            yield return "fontSize";
        if (supports.FontWeight)
            yield return "fontWeight";
        if (supports.FontStyle)
            yield return "fontStyle";
        if (supports.LineHeight)
            yield return "lineHeight";
        if (supports.LetterSpacing)
            yield return "letterSpacing";
        if (supports.TextDecoration)
            yield return "textDecoration";
        if (supports.TextTransform)
            yield return "textTransform";
        if (supports.MinHeight)
            yield return "minHeight";
        if (supports.Shadow)
            yield return "shadow";
        if (supports.Padding)
        {
            foreach (var key in PaddingKeys)
                yield return key;
        }
        foreach (var key in MarginKeys)
        {
            if (supports.Margin.Contains(key[6..].ToLowerInvariant(), StringComparer.Ordinal))
                yield return key;
        }
        foreach (var key in BorderCss.Keys)
        {
            var control = key.EndsWith("Radius", StringComparison.Ordinal) ? "radius"
                : key.EndsWith("Color", StringComparison.Ordinal) ? "color"
                : key.EndsWith("Style", StringComparison.Ordinal) ? "style" : "width";
            if (supports.BorderControls.Contains(control, StringComparer.Ordinal))
                yield return key;
        }
        if (supports.ElementColors.Contains("link", StringComparer.Ordinal))
            yield return "linkColor";
        if (supports.ElementColors.Contains("heading", StringComparer.Ordinal))
            yield return "headingColor";
    }

    internal static string? ExpandedSelector(string type)
    {
        if (!ExpandedBlocks.Contains(type))
            return null;
        var slug = type["core/".Length..];
        return $":is(.np-block-{slug},.wp-block-{slug},.np-{slug})";
    }

}
