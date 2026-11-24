using System.Globalization;
using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Parser;

namespace NetPress.Theming.Liquid;

/// <summary>将主题外壳的跳过链接绑定到实际渲染的正文地标。</summary>
internal static class MainContentLink
{
    private const string Marker = "data-np-skip-link";
    private const string TargetId = "np-skip-link-target";

    internal static string Bind(string html)
    {
        if (!html.Contains(Marker, StringComparison.Ordinal))
            return html;

        using var document = new HtmlParser(new HtmlParserOptions { IsKeepingSourceReferences = true }).ParseDocument(html);
        if (document.QuerySelector($"body > a[{Marker}]") is not { SourceReference: { } source } link)
            return html;

        if (document.QuerySelector("body main") is not { SourceReference: not null } main)
        {
            var start = source.Position.Index;
            var end = html.IndexOf("</a>", start, StringComparison.OrdinalIgnoreCase);
            return end < 0 ? html : html.Remove(start, end + 4 - start);
        }

        var id = main.Id;
        var oldFrame = id == "main" ? main.Closest("div#main.np-template-main, div#main[tabindex='-1']") : null;
        if (oldFrame is not null)
        {
            // 主题旧外框与作者的正文锚点同名时，把外框样式交给类名。
            oldFrame.RemoveAttribute("id");
            oldFrame.ClassList.Add("np-template-main");
        }

        if (string.IsNullOrEmpty(id) || document.GetElementById(id) != main)
        {
            id = TargetId;
            for (var suffix = 2; document.GetElementById(id) is not null; suffix++)
                id = TargetId + "-" + suffix.ToString(CultureInfo.InvariantCulture);
            main.Id = id;
        }

        if (!main.HasAttribute("tabindex"))
            main.SetAttribute("tabindex", "-1");
        link.SetAttribute("href", "#" + Uri.EscapeDataString(id));
        link.RemoveAttribute(Marker);

        // 从后往前改开标签，保留布局内的其他标记和原始文本。
        var rewrites = new List<AngleSharp.Dom.IElement>(3) { main, link };
        if (oldFrame?.SourceReference is not null)
            rewrites.Add(oldFrame);
        rewrites.Sort(static (a, b) => b.SourceReference!.Position.Index.CompareTo(a.SourceReference!.Position.Index));
        foreach (var element in rewrites)
            html = RewriteTag(html, element);
        return html;
    }

    private static string RewriteTag(string html, IElement element)
    {
        var start = element.SourceReference!.Position.Index;
        var quote = '\0';
        for (var end = start; end < html.Length; end++)
        {
            var character = html[end];
            if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
            }
            else if (character is '\'' or '"')
            {
                quote = character;
            }
            else if (character == '>')
            {
                return string.Concat(html.AsSpan(0, start), HtmlMarkupFormatter.Instance.OpenTag(element, false), html.AsSpan(end + 1));
            }
        }

        return html;
    }
}
