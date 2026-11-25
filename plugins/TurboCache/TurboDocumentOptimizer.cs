using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Sites;
using NUglify;
using NUglify.Html;

namespace NetPress.Plugins.TurboCache;

/// <summary>
/// 公开文档 Core Web Vitals 统一优化管线：
/// 单次 DOM 解析完成 Auto-LCP 首屏提速 + 103 Early Hints + 智能懒加载 + 静态 CDN 重写，
/// 再按需执行 HTML 精简并注入 Speculation Rules 瞬开脚本。
/// </summary>
internal sealed class TurboDocumentOptimizer(
    TurboSettingsStore settings,
    IAssetRegistry assets,
    IAssetQueue queue,
    ISiteInfo site,
    IConfiguration configuration) : IPublicDocumentTransform
{
    internal const string LazyBackgroundHandle = "netpress.turbo-cache.lazy-background";
    private const string BackgroundAttribute = "data-np-deferred-background";
    private const string Elements = "img, source, link[href], script[src], video[poster], audio[src], [style]";
    private readonly PathString _mediaPath = new((configuration["Media:PublicPath"] ?? "/media").TrimEnd('/'));

    public async ValueTask<string?> TransformAsync(HttpContext http, string html, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled)
            return null;

        var needsDom = config.AutoLcpBoost || config.EarlyHints || config.LazyImages || config.LazyBackgrounds
            || (config.CdnEnabled && !string.IsNullOrWhiteSpace(config.CdnOrigin));
        var needsMinify = config.MinifyHtml || config.MinifyInlineCss || config.MinifyInlineJs;
        var hasSpeculation = config.SpeculationMode is "prefetch" or "prerender";
        if (!needsDom && !needsMinify && !hasSpeculation)
            return null;

        var pageCache = http.Features.Get<IPageCacheFeature>();
        string? lcpPreloadTag = null;
        var hintsCount = 0;

        if (needsDom)
        {
            using var document = new AngleSharp.Html.Parser.HtmlParser(new HtmlParserOptions { IsKeepingSourceReferences = true, IsScripting = true })
                .ParseDocument(html);
            var cdnBase = config.CdnEnabled ? config.CdnOrigin.TrimEnd('/') : null;
            var backgroundScript = config.LazyBackgrounds ? assets.Find(LazyBackgroundHandle) : null;
            var imageIndex = 0;
            var backgrounds = false;
            var edits = new List<MarkupEdit>();

            foreach (var element in document.QuerySelectorAll(Elements))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (element.SourceReference is not { } source || TagEnd(html, source.Position.Index) is not { } end)
                    continue;

                var before = HtmlMarkupFormatter.Instance.OpenTag(element, false);
                if (element.LocalName == "link"
                    && string.Equals(element.GetAttribute("rel"), "stylesheet", StringComparison.OrdinalIgnoreCase)
                    && element.GetAttribute("href") is { Length: > 0 } styleHref
                    && config.EarlyHints && hintsCount < 3)
                {
                    var hinted = RewriteCdnUrl(styleHref, config, cdnBase) ?? styleHref;
                    pageCache?.AddEarlyHint($"<{hinted}>; rel=preload; as=style");
                    hintsCount++;
                }

                var excluded = IsLazyExcluded(element, config);
                if (element.LocalName == "img" && (element.HasAttribute("src") || element.HasAttribute("srcset")))
                {
                    if (imageIndex == 0 && config.AutoLcpBoost)
                    {
                        element.SetAttribute("loading", "eager");
                        element.SetAttribute("fetchpriority", "high");
                        if (!element.HasAttribute("decoding"))
                            element.SetAttribute("decoding", "async");

                        var heroSrc = element.GetAttribute("src");
                        if (!string.IsNullOrWhiteSpace(heroSrc) && !heroSrc.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        {
                            var finalHero = RewriteCdnUrl(heroSrc, config, cdnBase) ?? heroSrc;
                            lcpPreloadTag = $"<link rel=\"preload\" as=\"image\" href=\"{WebUtility.HtmlEncode(finalHero)}\" fetchpriority=\"high\">";
                            if (config.EarlyHints)
                            {
                                pageCache?.AddEarlyHint($"<{finalHero}>; rel=preload; as=image; fetchpriority=high");
                            }
                        }
                    }
                    else if (config.LazyImages && !excluded)
                    {
                        var eagerLimit = config.AutoLcpBoost ? Math.Max(1, config.LazyEagerCount) : config.LazyEagerCount;
                        element.SetAttribute("loading", imageIndex < eagerLimit ? "eager" : "lazy");
                        if (!element.HasAttribute("decoding"))
                            element.SetAttribute("decoding", "async");
                    }

                    imageIndex++;
                }

                if (!string.IsNullOrEmpty(cdnBase))
                {
                    RewriteElementAssets(element, url => RewriteCdnUrl(url, config, cdnBase));
                }

                if (element.GetAttribute("style") is { } style && (backgroundScript is not null || !string.IsNullOrEmpty(cdnBase))
                    && InlineBackground.TryRewrite(style, url => RewriteCdnUrl(url, config, cdnBase) ?? url, backgroundScript is not null && !excluded) is { } bg)
                {
                    element.SetAttribute("style", bg.Style);
                    if (bg.Deferred)
                    {
                        element.SetAttribute(BackgroundAttribute, "");
                        backgrounds = true;
                    }
                }

                var after = HtmlMarkupFormatter.Instance.OpenTag(element, false);
                if (!string.Equals(before, after, StringComparison.Ordinal))
                    edits.Add(new MarkupEdit(source.Position.Index, end, after));
            }

            if (lcpPreloadTag is not null)
            {
                var headEnd = FindClosingTag(html, "/head");
                if (headEnd >= 0)
                    edits.Add(new MarkupEdit(headEnd, headEnd, lcpPreloadTag));
            }

            if (backgrounds && backgroundScript is not null)
            {
                var bodyEnd = FindClosingTag(html, "/body");
                var insertAt = bodyEnd >= 0 ? bodyEnd : html.Length;
                var nonce = WebUtility.HtmlEncode(queue.Nonce);
                var script = WebUtility.HtmlEncode(backgroundScript.Url);
                edits.Add(new MarkupEdit(insertAt, insertAt,
                    $"<script src=\"{script}\" nonce=\"{nonce}\" defer></script>" +
                    $"<noscript><style nonce=\"{nonce}\">[{BackgroundAttribute}]{{background-image:var(--np-deferred-background)!important}}</style></noscript>"));
            }

            if (edits.Count > 0)
                html = ApplyEdits(html, edits);
        }

        if (needsMinify)
        {
            html = MinifyHtmlDocument(html, config);
        }

        if (hasSpeculation)
        {
            var bodyEnd = FindClosingTag(html, "/body");
            if (bodyEnd >= 0)
            {
                var mode = config.SpeculationMode == "prerender" ? "prerender" : "prefetch";
                var eagerness = mode == "prerender" ? "conservative" : "moderate";
                var nonce = WebUtility.HtmlEncode(queue.Nonce);
                var snippet =
                    $"<script type=\"speculationrules\" nonce=\"{nonce}\">" +
                    "{\"" + mode + "\":[{\"where\":{\"and\":[{\"href_matches\":\"/*\"}," +
                    "{\"not\":{\"href_matches\":[\"/admin/*\",\"/account/*\",\"/api/*\",\"*logout*\"]}}," +
                    "{\"not\":{\"selector_matches\":\".no-prerender,[data-no-prerender]\"}}]},\"eagerness\":\"" + eagerness + "\"}]}</script>";
                html = html.Insert(bodyEnd, snippet);
            }
        }

        return html;
    }

    private string? RewriteCdnUrl(string url, TurboConfiguration config, string? cdnBase)
    {
        if (string.IsNullOrWhiteSpace(cdnBase) || string.IsNullOrWhiteSpace(url)
            || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string relative;
        if (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal))
        {
            relative = url;
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var abs)
            && Uri.TryCreate(site.Current.Url, UriKind.Absolute, out var origin)
            && string.Equals(abs.Host, origin.Host, StringComparison.OrdinalIgnoreCase)
            && abs.Port == origin.Port)
        {
            relative = abs.PathAndQuery;
        }
        else
        {
            return null;
        }

        var path = new PathString(relative.Split('?', '#')[0]);
        var include = (config.CdnIncludeThemes && path.StartsWithSegments("/_themes", StringComparison.Ordinal))
            || (config.CdnIncludePlugins && (path.StartsWithSegments("/_plugins", StringComparison.Ordinal)
                || path.StartsWithSegments("/_content", StringComparison.Ordinal)))
            || (config.CdnIncludeMedia && path.StartsWithSegments(_mediaPath, StringComparison.Ordinal));
        if (!include)
            return null;

        return QueryHelpers.AddQueryString(cdnBase + relative, "_tcv", config.Generation.ToString("N")[..8]);
    }

    private static string MinifyHtmlDocument(string html, TurboConfiguration config)
    {
        var result = Uglify.Html(html, new HtmlSettings
        {
            CollapseWhitespaces = config.MinifyHtml,
            RemoveComments = false,
            RemoveOptionalTags = false,
            RemoveInvalidClosingTags = false,
            RemoveEmptyAttributes = false,
            RemoveAttributeQuotes = false,
            RemoveScriptStyleTypeAttribute = false,
            DecodeEntityCharacters = false,
            ShortBooleanAttribute = false,
            MinifyCss = config.MinifyInlineCss,
            MinifyJs = config.MinifyInlineJs,
            MinifyCssAttributes = false,
            MinifyJsAttributes = false,
            CssSettings = TurboAssetPolicy.CssOptions(),
            JsSettings = TurboAssetPolicy.ScriptOptions(),
        });
        return !result.HasErrors && !string.IsNullOrEmpty(result.Code) && result.Code.Length < html.Length
            ? result.Code
            : html;
    }

    private static bool IsLazyExcluded(IElement element, TurboConfiguration config)
    {
        if (string.Equals(element.GetAttribute("loading"), "eager", StringComparison.OrdinalIgnoreCase)
            || string.Equals(element.GetAttribute("fetchpriority"), "high", StringComparison.OrdinalIgnoreCase)
            || element.HasAttribute("data-no-lazy")
            || element.ClassList.Contains("no-lazy"))
        {
            return true;
        }

        if (config.LazyExclusions.Length == 0)
            return false;

        return element.Attributes.Any(attribute => attribute.Name is "src" or "srcset" or "style" or "class" or "id"
            && config.LazyExclusions.Any(rule => attribute.Value.Contains(rule, StringComparison.OrdinalIgnoreCase)));
    }

    private static void RewriteElementAssets(IElement element, Func<string, string?> rewrite)
    {
        switch (element.LocalName)
        {
            case "img":
            case "source":
                RewriteAttr(element, "src", rewrite);
                RewriteAttr(element, "srcset", value => RewriteSrcSet(value, rewrite));
                break;
            case "audio":
                RewriteAttr(element, "src", rewrite);
                break;
            case "video":
                RewriteAttr(element, "poster", rewrite);
                RewriteAttr(element, "src", rewrite);
                break;
            case "script" when !element.HasAttribute("integrity") && IsClassicScript(element.GetAttribute("type")):
                RewriteAttr(element, "src", rewrite);
                break;
            case "link" when !element.HasAttribute("integrity") && element.GetAttribute("rel") is { } rel:
                if (string.Equals(rel, "stylesheet", StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(rel, "preload", StringComparison.OrdinalIgnoreCase)
                        && element.GetAttribute("as")?.ToLowerInvariant() is "style" or "script" or "image" or "font" or "video" or "audio"))
                {
                    RewriteAttr(element, "href", rewrite);
                    RewriteAttr(element, "imagesrcset", value => RewriteSrcSet(value, rewrite));
                }
                break;
        }
    }

    private static bool IsClassicScript(string? type) =>
        string.IsNullOrWhiteSpace(type)
        || string.Equals(type, "text/javascript", StringComparison.OrdinalIgnoreCase)
        || string.Equals(type, "application/javascript", StringComparison.OrdinalIgnoreCase);

    private static void RewriteAttr(IElement element, string attribute, Func<string, string?> rewrite)
    {
        if (element.GetAttribute(attribute) is { Length: > 0 } value && rewrite(value) is { } updated)
            element.SetAttribute(attribute, updated);
    }

    private static string? RewriteSrcSet(string value, Func<string, string?> rewrite)
    {
        var edits = new List<MarkupEdit>();
        var cursor = 0;
        while (cursor < value.Length)
        {
            while (cursor < value.Length && (IsSpace(value[cursor]) || value[cursor] == ','))
                cursor++;
            var start = cursor;
            while (cursor < value.Length && !IsSpace(value[cursor]))
                cursor++;
            var end = cursor;
            while (end > start && value[end - 1] == ',')
                end--;
            if (end > start && rewrite(value[start..end]) is { } updated)
                edits.Add(new MarkupEdit(start, end, updated));
            if (end != cursor)
                continue;

            var depth = 0;
            for (; cursor < value.Length; cursor++)
            {
                if (value[cursor] == '(')
                    depth++;
                else if (value[cursor] == ')' && depth > 0)
                    depth--;
                else if (value[cursor] == ',' && depth == 0)
                    break;
            }
        }
        return edits.Count == 0 ? null : ApplyEdits(value, edits);
    }

    private static int FindClosingTag(string html, string closingTag)
    {
        var lastIndex = -1;
        var pos = 0;
        while (pos < html.Length)
        {
            var lt = html.IndexOf('<', pos);
            if (lt < 0)
                break;
            var remaining = html.AsSpan(lt);
            if (remaining.StartsWith("<!--", StringComparison.Ordinal))
            {
                var close = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                if (close < 0)
                    break;
                pos = close + 3;
                continue;
            }
            if (StartsWithTagName(remaining, closingTag) is { } tagLen && TrySkipTagEnd(html, lt + tagLen, out var after))
            {
                lastIndex = lt;
                pos = after;
                continue;
            }
            if (MatchRawTextTag(remaining) is { } rawTag)
            {
                var openEnd = TagEnd(html, lt);
                if (openEnd is null)
                    break;
                var endMarker = "</" + rawTag;
                var closePos = openEnd.Value;
                while (true)
                {
                    var close = html.IndexOf(endMarker, closePos, StringComparison.OrdinalIgnoreCase);
                    if (close < 0)
                    {
                        closePos = html.Length;
                        break;
                    }
                    if (TrySkipTagEnd(html, close + endMarker.Length, out var afterClose))
                    {
                        closePos = afterClose;
                        break;
                    }
                    closePos = close + endMarker.Length;
                }
                pos = closePos;
                continue;
            }
            pos = TagEnd(html, lt) ?? (lt + 1);
        }
        return lastIndex;
    }

    private static readonly string[] RawTextTags = ["script", "style", "textarea", "title", "xmp"];

    private static string? MatchRawTextTag(ReadOnlySpan<char> span)
    {
        foreach (var tag in RawTextTags)
        {
            if (StartsWithTagName(span, tag) is not null)
                return tag;
        }
        return null;
    }

    private static int? StartsWithTagName(ReadOnlySpan<char> span, string tag)
    {
        var expected = tag.Length + 1;
        if (span.Length <= expected || span[0] != '<' || !span.Slice(1, tag.Length).Equals(tag, StringComparison.OrdinalIgnoreCase))
            return null;
        var next = span[expected];
        return next is '>' or '/' || IsSpace(next) ? expected : null;
    }

    private static bool TrySkipTagEnd(string html, int pos, out int after)
    {
        while (pos < html.Length && IsSpace(html[pos]))
            pos++;
        if (pos < html.Length && html[pos] == '>')
        {
            after = pos + 1;
            return true;
        }
        after = 0;
        return false;
    }

    private static int? TagEnd(string html, int start)
    {
        var quote = '\0';
        for (var i = start; i < html.Length; i++)
        {
            var c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c is '\'' or '"')
                quote = c;
            else if (c == '>')
                return i + 1;
        }
        return null;
    }

    private static bool IsSpace(char value) => value is ' ' or '\t' or '\r' or '\n' or '\f';

    private static string ApplyEdits(string text, List<MarkupEdit> edits)
    {
        edits.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var output = new StringBuilder(text.Length + 256);
        var pos = 0;
        foreach (var edit in edits)
        {
            if (edit.Start < pos)
                continue;
            output.Append(text, pos, edit.Start - pos).Append(edit.Replacement);
            pos = edit.End;
        }
        return output.Append(text, pos, text.Length - pos).ToString();
    }

    private readonly record struct MarkupEdit(int Start, int End, string Replacement);
}
