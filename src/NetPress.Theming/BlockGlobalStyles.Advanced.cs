using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

internal sealed partial class BlockGlobalStyles
{
    // 原版设计工作区的控件覆盖，独立于正文编辑器的作者级 supports。
    private static readonly string[] ElementNames = ["link", "button", "heading", "h1", "h2", "h3", "h4", "h5", "h6"];
    private static readonly (string Suffix, string Path)[] ElementFields =
        [("Color", "color.text"), ("BackgroundColor", "color.background"), ("Gradient", "color.gradient")];

    private static readonly Dictionary<string, string> ElementPaths = ElementNames
        .SelectMany(target => ElementFields.Select(field => KeyValuePair.Create(target + field.Suffix, "elements." + target + "." + field.Path)))
        .Append(KeyValuePair.Create("linkHoverColor", "elements.link.:hover.color.text"))
        .ToDictionary(StringComparer.Ordinal);

    private static IEnumerable<string> ElementProperties(string name) =>
        ElementFields.Select(field => name + field.Suffix);

    private static IEnumerable<string> HeadingElementProperties() =>
        ElementNames.Skip(2).SelectMany(ElementProperties);

    private static Dictionary<string, List<string>> AdvancedCatalog()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        Add(TypeKeys.Where(static key => key != "color"), "buttons", "column", "columns");
        Add(["writingMode"],
            "button", "footnotes", "heading", "paragraph", "post-navigation-link", "site-tagline",
            "site-title", "verse");
        Add(["textAlign"],
            "button", "comment-author-name", "comment-content", "comment-date", "comment-edit-link", "comment-reply-link",
            "comments-title", "post-author-biography", "post-author-name", "post-comments-count", "post-comments-form", "post-comments-link",
            "post-date", "post-excerpt", "post-navigation-link", "post-terms", "post-time-to-read", "post-title",
            "query-title", "site-tagline", "site-title", "term-description", "term-name");
        Add(["textIndent", "textIndentAll"],
            "paragraph");
        Add(["textColumns"],
            "paragraph", "post-excerpt");
        Add(BackgroundKeys,
            "accordion", "group", "post-content", "pullquote", "quote", "verse");
        Add(["backgroundColor"],
            "buttons", "gallery", "list-item", "post-date", "post-excerpt", "post-title",
            "query-pagination", "read-more", "search", "site-tagline", "site-title");
        Add(["gradient"],
            "archives", "breadcrumbs", "buttons", "categories", "comment-author-name", "comment-content",
            "comment-date", "comment-edit-link", "comment-reply-link", "comments", "comments-pagination", "comments-pagination-next",
            "comments-pagination-numbers", "comments-pagination-previous", "comments-title", "gallery", "latest-comments", "latest-posts",
            "list-item", "loginout", "math", "media-text", "page-list", "playlist",
            "post-author-biography", "post-comments-count", "post-comments-form", "post-date", "post-excerpt", "post-terms",
            "post-time-to-read", "post-title", "query-pagination", "query-title", "read-more", "rss",
            "search", "site-tagline", "site-title", "term-count", "term-name", "term-template");
        Add(PaddingKeys,
            "audio", "buttons", "gallery", "post-date", "post-excerpt", "post-featured-image",
            "post-title", "read-more", "site-tagline", "site-title", "video");
        Add(MarginKeys,
            "buttons");
        Add(["blockGap"],
            "accordion", "accordion-item", "accordion-panel", "latest-posts", "post-content", "post-template",
            "tab-list", "tab-panel", "tabs", "term-template");
        Add(["width"],
            "icon");
        Add(["aspectRatio"],
            "cover");
        Add(["minHeight"],
            "verse");
        Add(["minWidth"],
            "group");
        Add(BorderCss.Keys.Where(static key => !key.EndsWith("Radius", StringComparison.Ordinal)),
            "archives", "avatar", "breadcrumbs", "buttons", "categories", "comment-author-name",
            "comment-content", "comment-date", "comment-edit-link", "comment-reply-link", "comment-template", "comments",
            "comments-title", "footnotes", "icon", "latest-posts", "list-item", "loginout",
            "math", "media-text", "page-list", "playlist", "post-author-biography", "post-comments-count",
            "post-comments-form", "post-comments-link", "post-date", "post-excerpt", "post-terms", "post-time-to-read",
            "post-title", "query-title", "read-more", "rss", "search", "site-tagline",
            "site-title", "social-links", "tag-cloud", "term-count", "term-description", "term-name",
            "term-template");
        Add(BorderCss.Keys.Where(static key => key.EndsWith("Radius", StringComparison.Ordinal)),
            "archives", "avatar", "breadcrumbs", "buttons", "categories", "comment-author-name",
            "comment-content", "comment-date", "comment-edit-link", "comment-reply-link", "comment-template", "comments",
            "comments-title", "footnotes", "icon", "latest-posts", "list-item", "loginout",
            "math", "media-text", "page-list", "post-author-biography", "post-comments-count", "post-comments-form",
            "post-comments-link", "post-date", "post-excerpt", "post-terms", "post-time-to-read", "post-title",
            "query-title", "read-more", "rss", "search", "site-tagline", "site-title",
            "social-links", "tag-cloud", "term-count", "term-description", "term-name", "term-template");
        Add(["shadow"],
            "column", "columns");
        Add(["linkColor", "linkHoverColor"],
            "archives", "breadcrumbs", "calendar", "categories", "column", "columns",
            "comment-author-name", "comment-content", "comment-date", "comment-edit-link", "comment-reply-link", "comments",
            "comments-pagination", "details", "file", "footnotes", "group", "heading",
            "latest-comments", "latest-posts", "list", "list-item", "loginout", "media-text",
            "page-list", "paragraph", "playlist", "post-author", "post-author-biography", "post-author-name",
            "post-comments-form", "post-comments-link", "post-content", "post-date", "post-excerpt", "post-navigation-link",
            "post-template", "post-terms", "post-title", "pullquote", "query-no-results", "query-pagination",
            "quote", "rss", "site-title", "tab-panels", "term-description", "term-name",
            "term-template", "verse");
        Add(ElementProperties("button"),
            "column", "columns", "group");
        Add(HeadingElementProperties(),
            "column", "columns", "comments", "cover", "group", "media-text",
            "post-comments-form", "post-content", "quote", "tab-panels");
        Add(["duotone"],
            "avatar", "cover", "image", "post-author", "post-featured-image", "site-logo");
        Add(["lightboxEnabled"],
            "image");
        return result;

        void Add(IEnumerable<string> properties, params string[] blocks)
        {
            foreach (var slug in blocks)
            {
                var type = "core/" + slug;
                if (!result.TryGetValue(type, out var fields))
                    result[type] = fields = [];
                fields.AddRange(properties);
            }
        }
    }

    private static string[] LightboxPath(string type, string? variant) => variant is null
        ? ["blocks", type, "lightbox", "enabled"]
        : ["blocks", type, "variations", variant, "lightbox", "enabled"];

    private static string? ElementPath(string key) => ElementPaths.GetValueOrDefault(key);

    private static string? ReadField(JsonElement block, string key)
    {
        if (ElementPath(key) is { } path)
        {
            var color = TextValue(StyleMerge.Get(block, path));
            if (color is null)
                return null;
            if (!key.EndsWith("Gradient", StringComparison.Ordinal))
            {
                const string wp = "var(--wp--preset--color--";
                if (color.StartsWith(wp, StringComparison.Ordinal) && color.EndsWith(')'))
                    color = "var:preset|color|" + color[wp.Length..^1];
                return BlockBorder.Color(color);
            }
            const string preset = "var:preset|gradient|";
            return color.StartsWith(preset, StringComparison.Ordinal) ? "var(--wp--preset--gradient--" + color[preset.Length..] + ")" : color;
        }
        if (key == "duotone")
            return DuotoneSlug(TextValue(StyleMerge.Get(block, "filter.duotone")));
        if (BackgroundKeys.Contains(key, StringComparer.Ordinal))
            return (StyleMerge.Get(block, key) ?? StyleMerge.Get(block, "background." + key)) is { } value ? BlockBackground.Read(key, value) : null;
        var native = NativeFieldPath(key);
        var direct = StyleMerge.Get(block, key) ?? (native is null ? null : StyleMerge.Get(block, string.Join('.', native)));
        return NormalizePreset(key, TextValue(direct));
    }

    private static string[]? NativeFieldPath(string key)
    {
        if (key is "fontFamily" or "fontSize" or "fontStyle" or "fontWeight" or "lineHeight" or "letterSpacing" or
            "textAlign" or "textDecoration" or "textTransform" or "writingMode" or "textIndent" or "textColumns")
        {
            return ["typography", key];
        }
        if (key is "width" or "minHeight" or "minWidth" or "aspectRatio")
            return ["dimensions", key];
        if (key is "rowGap" or "columnGap")
            return ["spacing", "blockGap", key == "rowGap" ? "top" : "left"];
        if (key == "blockGap")
            return ["spacing", "blockGap"];
        foreach (var side in Sides)
        {
            if (key == "padding" + side)
                return ["spacing", "padding", side.ToLowerInvariant()];
            if (key == "margin" + side)
                return ["spacing", "margin", side.ToLowerInvariant()];
        }
        if (!BorderCss.TryGetValue(key, out var property))
            return null;
        if (key == "borderRadius")
            return ["border", "radius"];
        if (key.EndsWith("Radius", StringComparison.Ordinal))
            return ["border", "radius", char.ToLowerInvariant(key[6]) + key[7..^6]];
        return property.Split('-');
    }

    private static string? NormalizePreset(string key, string? value)
    {
        var kind = key switch
        {
            "fontFamily" => "font-family",
            "fontSize" => "font-size",
            _ when key.StartsWith("margin", StringComparison.Ordinal) || key.StartsWith("padding", StringComparison.Ordinal) ||
                key.EndsWith("Gap", StringComparison.Ordinal) => "spacing",
            _ when key.StartsWith("border", StringComparison.Ordinal) && key.EndsWith("Color", StringComparison.Ordinal) => "color",
            _ => null,
        };
        if (kind is null || value is null)
            return value;
        var term = $"var:preset|{kind}|";
        var variable = $"var(--wp--preset--{kind}--";
        if (value.StartsWith(term, StringComparison.Ordinal))
            return $"var(--np-{kind}-{value[term.Length..]})";
        if (value.StartsWith(variable, StringComparison.Ordinal) && value.EndsWith(')'))
            return $"var(--np-{kind}-{value[variable.Length..]}";
        return value;
    }

    private static string? TextValue(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String => value.Value.GetString(),
        JsonValueKind.Number => value.Value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    private static void WriteField(JsonObject scope, string key, string value)
    {
        if (ElementPath(key) is { } path)
        {
            var normalized = key.EndsWith("Gradient", StringComparison.Ordinal) ? value : BlockElements.StoredColor(value);
            WriteNested(scope, path.Split('.'), normalized is { Length: > 0 } ? JsonValue.Create(normalized) : null);
            return;
        }
        if (key == "duotone")
        {
            WriteNested(scope, ["filter", "duotone"], value.Length == 0 ? null : JsonValue.Create(value == "unset" ? value : "var:preset|duotone|" + value));
            return;
        }
        if (NativeFieldPath(key) is { } nativePath)
        {
            JsonObject? leaf = scope;
            foreach (var segment in nativePath.AsSpan(0, nativePath.Length - 1))
            {
                if (leaf?[segment] is not JsonObject next)
                {
                    leaf = null;
                    break;
                }
                leaf = next;
            }
            if (leaf?[nativePath[^1]] is JsonValue)
                WriteNested(scope, nativePath, null);
        }
        if (value.Length == 0)
        {
            scope.Remove(key);
            if (BackgroundKeys.Contains(key, StringComparer.Ordinal))
                WriteNested(scope, ["background", key], null);
            else if (key is "writingMode" or "textIndent" or "textColumns")
                WriteNested(scope, ["typography", key], null);
            return;
        }
        // 新控件默认仅缩进相邻段落，旧主题文件没有此标志时保留此前对所有段落的规则。
        if (key == "textIndent" && scope["textIndentAll"] is null)
            scope["textIndentAll"] = "false";
        scope[key] = key == "backgroundImage" ? JsonNode.Parse(ImageValue(value)!) : JsonValue.Create(value);
    }

    private static void WriteNested(JsonObject scope, string[] path, JsonNode? value)
    {
        var leaf = scope;
        foreach (var segment in path.AsSpan(0, path.Length - 1))
        {
            if (value is null)
            {
                if (leaf[segment] is not JsonObject next)
                    return;
                leaf = next;
            }
            else
            {
                leaf = Child(leaf, segment);
            }
        }
        if (value is not null)
        {
            leaf[path[^1]] = value;
        }
        else
        {
            leaf.Remove(path[^1]);
            RemoveEmptyParents(leaf, scope);
        }
    }

    private static void RemoveEmptyParents(JsonObject leaf, JsonObject scope)
    {
        while (leaf.Count == 0 && leaf != scope && leaf.Parent is JsonObject parent)
        {
            parent.Remove(leaf.GetPropertyName());
            leaf = parent;
        }
    }

    internal static string? DuotoneSlug(string? value)
    {
        if (value is null || value == "unset")
            return value;
        const string native = "var:preset|duotone|";
        const string css = "var(--wp--preset--duotone--";
        var slug = value.StartsWith(native, StringComparison.Ordinal) ? value[native.Length..]
            : value.StartsWith(css, StringComparison.Ordinal) && value.EndsWith(')') ? value[css.Length..^1] : value;
        return TokenCss.IsSlug(slug) ? slug : null;
    }

    internal static bool IsAspectRatio(string value)
    {
        var parts = value.Split('/', StringSplitOptions.TrimEntries);
        return parts.Length is 1 or 2 && parts.All(static part =>
            decimal.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number > 0);
    }

    internal static bool IsScopedCss(string css)
    {
        if (css.IndexOfAny(['<', '\0']) >= 0 || string.IsNullOrWhiteSpace(css))
            return false;
        var brackets = new Stack<char>();
        var quote = '\0';
        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (c == '\\')
            {
                if (++i == css.Length)
                    return false;
                continue;
            }
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else if (c is '\r' or '\n' or '\f')
                    return false;
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                var close = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0)
                    return false;
                i = close + 1;
            }
            else if (c is '{' or '(' or '[')
            {
                brackets.Push(c);
            }
            else if (c is '}' or ')' or ']')
            {
                var expected = c switch { '}' => '{', ')' => '(', _ => '[' };
                if (!brackets.TryPop(out var opening) || opening != expected)
                    return false;
            }
        }
        return brackets.Count == 0 && quote == '\0';
    }
}
