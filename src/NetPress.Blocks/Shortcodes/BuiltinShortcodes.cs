using System.Globalization;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;

namespace NetPress.Blocks.Shortcodes;

/// <summary>原生七种默认标签复用现有媒体、嵌入、清洗和当前文章管线，不另建一套不带权限或资源的播放器。</summary>
internal static class BuiltinShortcodes
{
    private static readonly Lazy<ShortcodeRegistry> FallbackRegistry = new(() =>
    {
        var registry = CreateRegistry();
        registry.Freeze();
        return registry;
    });
    internal static IShortcodeRegistry Default => FallbackRegistry.Value;

    internal static ShortcodeRegistry CreateRegistry()
    {
        var registry = new ShortcodeRegistry();
        foreach (var tag in new[] { "wp_caption", "caption", "gallery", "playlist", "audio", "video", "embed" })
            registry.Add(tag, RenderAsync);
        return registry;
    }

    private static async ValueTask<Html> RenderAsync(string tag, IReadOnlyDictionary<string, string> attributes, IReadOnlyList<string> arguments, string? content, BlockRenderContext context)
    {
        if (tag is "caption" or "wp_caption")
            return await CaptionAsync(attributes, content, context).ConfigureAwait(false);
        if (tag == "embed")
        {
            var url = (content ?? (arguments.Count > 0 ? arguments[0] : "")).Trim();
            if (!InlineImage.IsSafeSource(url))
                return new Html(Html.Escape(url));
            return await RenderBlockAsync("embed", new Dictionary<string, object?> { ["url"] = url }, context).ConfigureAwait(false);
        }
        if (tag is "audio" or "video")
        {
            var source = attributes.GetValueOrDefault("src");
            if (string.IsNullOrEmpty(source))
            {
                foreach (var key in tag == "audio" ? new[] { "mp3", "m4a", "ogg", "wav", "wma" } : new[] { "mp4", "m4v", "webm", "ogv", "wmv", "flv" })
                {
                    if (attributes.GetValueOrDefault(key) is { Length: > 0 } candidate)
                    { source = candidate; break; }
                }
            }
            if (string.IsNullOrEmpty(source))
            {
                var attached = await MediaAsync(attributes, tag + "/", context, first: true).ConfigureAwait(false);
                source = attached.Count > 0 ? attached[0].Url : null;
            }
            if (string.IsNullOrEmpty(source))
                return Html.Empty;
            var attrs = new Dictionary<string, object?>
            {
                ["src"] = source,
                ["autoplay"] = Flag(attributes, "autoplay", false),
                ["loop"] = Flag(attributes, "loop", false),
                ["preload"] = attributes.GetValueOrDefault("preload", tag == "audio" ? "none" : "metadata"),
            };
            if (tag == "video")
            {
                attrs["controls"] = true;
                attrs["poster"] = attributes.GetValueOrDefault("poster");
                attrs["width"] = Positive(attributes.GetValueOrDefault("width"));
                attrs["height"] = Positive(attributes.GetValueOrDefault("height"));
            }
            return (context.Services.GetService<LegacyMedia>() ?? new LegacyMedia(context.Services)).Single(tag, source, attrs);
        }
        var video = tag == "playlist" && attributes.GetValueOrDefault("type") == "video";
        var media = await MediaAsync(attributes, tag == "gallery" ? "image/" : video ? "video/" : "audio/", context).ConfigureAwait(false);
        if (media.Count == 0)
            return Html.Empty;
        if (tag == "gallery")
        {
            var children = media.Select(item => Make("image", new Dictionary<string, object?>
            {
                ["media"] = item.Id,
                ["src"] = item.Url,
                ["alt"] = item.Alt,
                ["caption"] = item.Caption,
                ["size"] = attributes.GetValueOrDefault("size", "thumbnail"),
                ["linkTo"] = attributes.GetValueOrDefault("link") switch { "file" => "media", "none" => "none", _ => "attachment" },
            })).ToArray();
            return await context.RenderContentAsync(new BlockTree
            {
                Blocks = [Make("gallery", new Dictionary<string, object?>
            {
                ["columns"] = Math.Clamp(Positive(attributes.GetValueOrDefault("columns")) ?? 3, 1, 8),
                ["randomOrder"] = attributes.GetValueOrDefault("orderby") == "rand",
            }, children)]
            }).ConfigureAwait(false);
        }
        return (context.Services.GetService<LegacyMedia>() ?? new LegacyMedia(context.Services)).Playlist(video, media, attributes, context);
    }

    private static async ValueTask<IReadOnlyList<MediaItem>> MediaAsync(IReadOnlyDictionary<string, string> attrs, string prefix, BlockRenderContext context, bool first = false)
    {
        if (context.Services.GetService<IMediaLibrary>() is not { } library)
            return [];
        var ids = Ids(attrs.GetValueOrDefault("ids") ?? attrs.GetValueOrDefault("include"));
        var excluded = Ids(attrs.GetValueOrDefault("exclude")).ToHashSet();
        var found = new List<MediaItem>();
        if (ids.Length > 0)
        {
            var items = await library.ForIdsAsync(ids, context.CancellationToken).ConfigureAwait(false);
            foreach (var id in ids)
            {
                if (items.TryGetValue(id, out var item) && item.MimeType.StartsWith(prefix, StringComparison.Ordinal) && !excluded.Contains(id))
                    found.Add(item);
            }
            if (first && found.Count > 0)
            {
                context.AddCacheTag("media:" + found[0].Id.ToString(CultureInfo.InvariantCulture));
                return [found[0]];
            }
            return found;
        }
        if (attrs.ContainsKey("ids") || attrs.ContainsKey("include"))
            return [];
        var owner = long.TryParse(attrs.GetValueOrDefault("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var explicitOwner) && explicitOwner > 0
            ? explicitOwner : (await PostData.CurrentAsync(context).ConfigureAwait(false))?.Id;
        if (attrs.ContainsKey("id") && explicitOwner <= 0)
            return [];
        if (owner is null)
            return [];
        context.AddCacheTag("contents");
        var orderBy = attrs.GetValueOrDefault("orderby", "menu_order ID").Trim().ToLowerInvariant();
        for (var page = 1; ; page++)
        {
            var response = await library.QueryAsync(new MediaQuery
            {
                AttachedTo = owner,
                MimePrefix = prefix,
                Page = page,
                PageSize = first && excluded.Count == 0 ? 1 : MediaQuery.MaxPageSize,
                OrderByTitle = orderBy == "title",
                OrderBySortOrder = orderBy is "menu_order id" or "menu_order",
                Ascending = attrs.GetValueOrDefault("order")?.Equals("DESC", StringComparison.OrdinalIgnoreCase) != true
            }, context.CancellationToken).ConfigureAwait(false);
            found.AddRange(response.Items.Where(item => !excluded.Contains(item.Id)));
            if (first && found.Count > 0)
            {
                context.AddCacheTag("media:" + found[0].Id.ToString(CultureInfo.InvariantCulture));
                return [found[0]];
            }
            if ((long)page * response.PageSize >= response.Total || response.Items.Count == 0)
                break;
        }
        return found;
    }

    private static async ValueTask<Html> CaptionAsync(IReadOnlyDictionary<string, string> attrs, string? content, BlockRenderContext context)
    {
        if (Positive(attrs.GetValueOrDefault("width")) is not { } width)
            return new Html(content ?? "");
        var runtime = context.Services.GetService<IShortcodeRuntime>() ?? new ShortcodeRuntime(Default);
        var inner = (await runtime.RenderAsync(content ?? "", context).ConfigureAwait(false)).Value;
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        using var document = new HtmlParser().ParseDocument(sanitizer.SanitizeBlock(inner));
        var image = document.QuerySelector("img");
        var imageElement = image?.ParentElement is { LocalName: "a" } link ? link : image;
        var caption = attrs.GetValueOrDefault("caption");
        if (caption is null && imageElement is not null)
        {
            imageElement.Remove();
            caption = document.Body!.InnerHtml.Trim();
        }
        if (string.IsNullOrEmpty(caption))
            return new Html(inner);
        var align = attrs.GetValueOrDefault("align") is ("alignleft" or "aligncenter" or "alignright") and var alignment ? alignment : "alignnone";
        var id = attrs.GetValueOrDefault("id");
        var classes = "wp-caption " + align + " " + string.Concat((attrs.GetValueOrDefault("class") ?? "").Where(static value => char.IsAsciiLetterOrDigit(value) || value is '-' or '_' or ' '));
        return new Html("<figure" + (string.IsNullOrEmpty(id) ? "" : " id=\"" + Html.Escape(id) + "\"") + " class=\"" + Html.Escape(classes.Trim()) + "\" style=\"width:" + width.ToString(CultureInfo.InvariantCulture) + "px\">" +
            (imageElement?.OuterHtml ?? sanitizer.SanitizeBlock(inner)) + "<figcaption class=\"wp-caption-text\">" + sanitizer.SanitizeBlockInline(caption) + "</figcaption></figure>");
    }

    private static ValueTask<Html> RenderBlockAsync(string type, Dictionary<string, object?> attrs, BlockRenderContext context) =>
        context.RenderContentAsync(new BlockTree { Blocks = [Make(type, attrs)] });
    private static Block Make(string type, Dictionary<string, object?> attrs, IReadOnlyList<Block>? children = null) =>
        new() { Type = "core/" + type, Attrs = JsonSerializer.SerializeToElement(attrs), Children = children ?? [] };
    private static bool Flag(IReadOnlyDictionary<string, string> attrs, string key, bool fallback) => attrs.TryGetValue(key, out var value)
        ? value.Length > 0 && value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase) : fallback;
    private static int? Positive(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
    private static long[] Ids(string? value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(static text => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : 0).Where(static id => id > 0).Distinct().ToArray();
}
