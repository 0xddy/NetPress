using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using NetPress.Assets;

namespace NetPress.Plugins.TotalCache;

/// <summary>仅改写涉及公开资源的开标签。保留主题其余 HTML、CSP 标记和脚本字节。</summary>
internal sealed class ResourceDocumentTransform(ResourceDeliverySettingsStore settings, DeliveryAddress addresses, IAssetRegistry assets, IAssetQueue queue,
    CdnPublication publication)
    : IPublicDocumentTransform
{
    internal const string BackgroundHandle = "netpress.total-cache.lazy-background";
    private const string BackgroundAttribute = "data-np-deferred-background";
    private const string Elements = "img, source, link[href], script[src], video[poster], audio[src], [style]";

    public async ValueTask<string?> TransformAsync(HttpContext http, string html, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.EncodesImages && !config.LazyImages && !config.LazyBackgrounds && !config.CdnEnabled)
            return null;
        var published = await publication.PublishedAsync(config, cancellationToken);

        using var document = new HtmlParser(new HtmlParserOptions { IsKeepingSourceReferences = true, IsScripting = true }).ParseDocument(html);
        var usesOwnOrigin = document.QuerySelector("base[href]")?.GetAttribute("href") is not { } baseAddress ||
            Uri.TryCreate(baseAddress, UriKind.Relative, out _) && !baseAddress.StartsWith("//", StringComparison.Ordinal) ||
            addresses.IsSameOrigin(baseAddress);
        var backgroundScript = config.LazyBackgrounds ? assets.Find(BackgroundHandle) : null;
        var imageIndex = 0;
        var backgrounds = false;
        var edits = new List<MarkupEdit>();
        foreach (var element in document.QuerySelectorAll(Elements))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.SourceReference is not { } source || TagEnd(html, source.Position.Index) is not { } end)
                continue;

            var before = HtmlMarkupFormatter.Instance.OpenTag(element, false);
            var excluded = Excluded(element, config);
            if (config.LazyImages && element.LocalName == "img" &&
                (element.HasAttribute("src") || element.HasAttribute("srcset")))
            {
                if (!excluded)
                    element.SetAttribute("loading", imageIndex < config.LazyEagerCount ? "eager" : "lazy");
                imageIndex++;
            }

            string? Rewrite(string url) => usesOwnOrigin ? addresses.Rewrite(url, config, published) : null;
            RewriteAsset(element, Rewrite);
            if (element.GetAttribute("style") is { } style && (backgroundScript is not null || usesOwnOrigin && config.CdnEnabled) &&
                InlineBackground.TryRewrite(style, Rewrite, backgroundScript is not null && !excluded) is { } background)
            {
                element.SetAttribute("style", background.Style);
                if (background.Deferred)
                {
                    element.SetAttribute(BackgroundAttribute, "");
                    backgrounds = true;
                }
            }
            var after = HtmlMarkupFormatter.Instance.OpenTag(element, false);
            if (!string.Equals(before, after, StringComparison.Ordinal))
                edits.Add(new MarkupEdit(source.Position.Index, end, after));
        }

        if (backgrounds && backgroundScript is not null)
        {
            var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (end < 0)
                end = html.Length;
            var nonce = WebUtility.HtmlEncode(queue.Nonce);
            var script = WebUtility.HtmlEncode(backgroundScript.Url);
            edits.Add(new MarkupEdit(end, end,
                $"<script src=\"{script}\" nonce=\"{nonce}\" defer></script>" +
                $"<noscript><style nonce=\"{nonce}\">[{BackgroundAttribute}]{{background-image:var(--np-deferred-background)!important}}</style></noscript>"));
        }
        return edits.Count == 0 ? null : Apply(html, edits);
    }

    private static bool Excluded(IElement element, ResourceDeliverySettings config)
    {
        if (string.Equals(element.GetAttribute("loading"), "eager", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(element.GetAttribute("fetchpriority"), "high", StringComparison.OrdinalIgnoreCase) ||
            element.HasAttribute("data-no-lazy") || element.ClassList.Contains("no-lazy"))
        {
            return true;
        }
        if (config.LazyExclusions.Length == 0)
            return false;
        return element.Attributes.Any(attribute => attribute.Name is "src" or "srcset" or "style" or "class" or "id" &&
            config.LazyExclusions.Any(rule => attribute.Value.Contains(rule, StringComparison.OrdinalIgnoreCase)));
    }

    private static void RewriteAsset(IElement element, Func<string, string?> rewrite)
    {
        switch (element.LocalName)
        {
            case "img":
            case "source":
                RewriteAttribute(element, "src", rewrite);
                RewriteAttribute(element, "srcset", value => RewriteCandidates(value, rewrite));
                break;
            case "audio":
                RewriteAttribute(element, "src", rewrite);
                break;
            case "video":
                RewriteAttribute(element, "poster", rewrite);
                RewriteAttribute(element, "src", rewrite);
                break;
            case "script" when !element.HasAttribute("integrity") && ClassicScript(element.GetAttribute("type")):
                RewriteAttribute(element, "src", rewrite);
                break;
            case "link" when !element.HasAttribute("integrity") && element.GetAttribute("rel") is { } relation:
                if (string.Equals(relation, "stylesheet", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(relation, "preload", StringComparison.OrdinalIgnoreCase) &&
                    element.GetAttribute("as")?.ToLowerInvariant() is ("style" or "script" or "image" or "font" or "video" or "audio"))
                {
                    RewriteAttribute(element, "href", rewrite);
                    RewriteAttribute(element, "imagesrcset", value => RewriteCandidates(value, rewrite));
                }
                break;
        }
    }

    private static bool ClassicScript(string? type) =>
        string.IsNullOrWhiteSpace(type) || string.Equals(type, "text/javascript", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(type, "application/javascript", StringComparison.OrdinalIgnoreCase);

    private static void RewriteAttribute(IElement element, string attribute, Func<string, string?> rewrite)
    {
        if (element.GetAttribute(attribute) is { Length: > 0 } value && rewrite(value) is { } result)
            element.SetAttribute(attribute, result);
    }

    /// <summary>逐候选处理 URL，原样保留 data URL 中的逗号、描述符及空白。</summary>
    private static string? RewriteCandidates(string value, Func<string, string?> rewrite)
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
            if (end > start && rewrite(value[start..end]) is { } result)
                edits.Add(new MarkupEdit(start, end, result));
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
        return edits.Count == 0 ? null : Apply(value, edits);
    }

    private static bool IsSpace(char value) => value is ' ' or '\t' or '\r' or '\n' or '\f';

    private static int? TagEnd(string html, int start)
    {
        if (start < 0 || start >= html.Length || html[start] != '<')
            return null;
        var quote = '\0';
        for (var pos = start + 1; pos < html.Length; pos++)
        {
            var ch = html[pos];
            if (quote != '\0')
            {
                if (quote == ch)
                    quote = '\0';
            }
            else if (ch is '\'' or '"')
            {
                quote = ch;
            }
            else if (ch == '>')
            {
                return pos + 1;
            }
        }
        return null;
    }

    private static string Apply(string source, IEnumerable<MarkupEdit> changes)
    {
        var result = new StringBuilder(source.Length);
        var cursor = 0;
        foreach (var change in changes.OrderBy(static edit => edit.Start))
        {
            if (change.Start < cursor)
                continue;
            result.Append(source, cursor, change.Start - cursor).Append(change.Replacement);
            cursor = change.End;
        }
        return result.Append(source, cursor, source.Length - cursor).ToString();
    }

    private sealed record MarkupEdit(int Start, int End, string Replacement);
}
