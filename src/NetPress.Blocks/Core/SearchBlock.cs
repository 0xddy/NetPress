using System.Globalization;
using System.Text;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Routing;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>原生搜索表单；样式投射到内部控件，提交复用站点搜索路由。</summary>
public sealed class SearchBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var translator = PostData.Translator(context.Services);
        var fallback = translator["SearchBlock.Title"].Value;
        var label = block.GetString("label");
        var buttonText = block.GetString("buttonText") ?? fallback;
        var position = block.GetString("buttonPosition") ?? "button-outside";
        var inside = position == "button-inside";
        var noButton = position == "no-button";
        var expandable = position == "button-only";
        var icon = block.GetBoolean("buttonUseIcon");
        var showLabel = block.GetBoolean("showLabel", true) && label is not "" and not "0";
        var typography = BlockTypography.Build(context.Definition.Supports, context.Attrs, context.Services.GetService<IThemePalette>());
        var colors = new List<string>();
        var colorStyle = BlockColors.Build(context.Definition, context.Attrs, colors);
        var border = BlockBorder.Declarations(context.Attrs);
        var borderClasses = new List<string>();
        if (border.TryGetValue("border-color", out var borderColor))
        {
            borderClasses.Add("has-border-color");
            if (borderColor.StartsWith("var(--np-color-", StringComparison.Ordinal))
                borderClasses.Add("has-" + borderColor[15..^1] + "-border-color");
        }
        var declarations = (context.WrapperAttributes.Style ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        // 只搬走 supports 生成的那一次声明；作者 customCss 的后续覆盖仍属于外层。
        foreach (var declaration in (typography + ";" + colorStyle + ";" + Join(border)).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = declarations.IndexOf(declaration);
            if (index >= 0)
                declarations.RemoveAt(index);
        }
        var authoredClasses = new HashSet<string>((block.GetString("className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        var outer = context.WrapperAttributes with
        {
            Classes = [.. context.WrapperAttributes.Classes.Where(value => authoredClasses.Contains(value) || !colors.Contains(value, StringComparer.Ordinal) && !borderClasses.Contains(value, StringComparer.Ordinal))],
            Style = string.Join(';', declarations),
        };
        var inputBorder = Join(border.Where(pair => !inside || pair.Key.EndsWith("radius", StringComparison.Ordinal)));
        var wrapperBorder = inside ? Join(border.Select(pair => pair.Key.EndsWith("radius", StringComparison.Ordinal) && pair.Value != "0" && pair.Value != "0px"
            ? new KeyValuePair<string, string>(pair.Key, "calc(" + pair.Value + " + 4px)") : pair)) : null;
        var inputTypography = string.Join(';', (typography ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Where(value => !value.StartsWith("text-decoration:", StringComparison.Ordinal)));
        var id = "np-search-" + Guid.NewGuid().ToString("N");
        // 搜索路径和查询名沿站点路由，避免生成会落入首页的 WordPress /?s= 表单。
        var action = context.Services.GetRequiredService<IPermalinkRouter>().PageFor(new RouteValues { Kind = RouteKind.Search, Path = "/search" }, 1).Split('?', 2)[0];
        var classes = "np-block-search wp-block-search__" + (position is "button-inside" or "button-only" or "no-button" ? position : "button-outside")
            + " wp-block-search__" + (icon ? "icon-button" : "text-button") + (expandable ? " wp-block-search__searchfield-hidden" : "");
        var semantic = block.GetString("tagName") == "search";
        var html = new StringBuilder(semantic ? "<search" : "<form role=\"search\"");
        html.Append(outer.ToAttributes(classes));
        if (expandable)
        {
            html.Append(" data-np-expandable-search data-np-search-expand=\"").Append(Html.Escape(translator["SearchBlock.Expand"].Value))
                .Append("\" data-np-search-submit=\"").Append(Html.Escape(translator["SearchBlock.Submit"].Value)).Append('"');
        }
        if (semantic)
            html.Append("><form");
        html.Append(" method=\"get\" action=\"").Append(Html.Escape(action)).Append("\"><label for=\"").Append(id).Append("\" class=\"wp-block-search__label")
            .Append(showLabel ? "" : " screen-reader-text").Append('"').Append(Style(typography)).Append('>');
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        html.Append(QuoteBlock.SanitizeCitation(label is null or "" or "0" ? fallback : label, sanitizer)).Append("</label><div class=\"wp-block-search__inside-wrapper")
            .Append(inside ? " " + string.Join(' ', borderClasses) : "").Append('"');
        double? width = context.Attrs.TryGetProperty("width", out var widthValue) && widthValue.ValueKind == JsonValueKind.Number && widthValue.TryGetDouble(out var number) ? number : null;
        var unit = block.GetString("widthUnit");
        var widthStyle = width is > 0 && double.IsFinite(width.Value) && unit is "px" or "%" ? "width:" + Math.Truncate(width.Value).ToString(CultureInfo.InvariantCulture) + unit : null;
        html.Append(Style(wrapperBorder, widthStyle)).Append("><input class=\"wp-block-search__input")
            .Append(!inside ? " " + string.Join(' ', borderClasses) : "").Append(noButton ? " " + string.Join(' ', colors) : "")
            .Append("\" id=\"").Append(id).Append("\" type=\"search\" name=\"q\" required value=\"")
            .Append(Html.Escape(context.Options.Preview ? "" : context.Services.GetService<IRequestContext>()?.Route.Search ?? ""))
            .Append("\" placeholder=\"").Append(Html.Escape(block.GetString("placeholder") ?? "")).Append('"')
            .Append(Style(inputTypography, inputBorder, noButton ? colorStyle : null));
        if (expandable)
            html.Append(" aria-hidden=\"true\" tabindex=\"-1\"");
        html.Append('>');
        if (context.Attrs.TryGetProperty("query", out var query) && query.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in query.EnumerateObject())
            {
                if (field.Name is "q" or "s" || field.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Undefined)
                    continue;
                var value = field.Value.ValueKind switch { JsonValueKind.True => "1", JsonValueKind.False or JsonValueKind.Null => "", _ => field.Value.ToString() };
                html.Append("<input type=\"hidden\" name=\"").Append(Html.Escape(field.Name)).Append("\" value=\"").Append(Html.Escape(value)).Append("\">");
            }
        }
        if (!noButton)
        {
            html.Append("<button class=\"wp-block-search__button wp-element-button ").Append(string.Join(' ', colors)).Append(inside ? "" : " " + string.Join(' ', borderClasses))
                .Append(icon ? " has-icon" : "").Append("\" type=\"").Append(expandable ? "button" : "submit").Append('"')
                .Append(Style(typography, inputBorder, colorStyle));
            if (expandable)
            {
                html.Append(" aria-expanded=\"false\" aria-controls=\"").Append(id).Append("\" aria-label=\"").Append(Html.Escape(translator["SearchBlock.Expand"].Value)).Append('"');
            }
            else
            {
                using var document = new HtmlParser().ParseDocument(buttonText);
                html.Append(" aria-label=\"").Append(Html.Escape(document.Body?.TextContent ?? "")).Append('"');
            }
            html.Append('>').Append(icon ? Icon : QuoteBlock.SanitizeCitation(buttonText is "0" ? "" : buttonText, sanitizer)).Append("</button>");
        }
        html.Append("</div></form>").Append(semantic ? "</search>" : "").Append('\n');
        if (expandable && !context.Options.Preview)
            context.Services.GetService<SearchAssets>()?.Enqueue();
        return ValueTask.FromResult(new Html(html.ToString()));
    }

    private static string Join(IEnumerable<KeyValuePair<string, string>> values) => string.Join(';', values.Select(pair => pair.Key + ":" + pair.Value));
    private static string Style(params string?[] values)
    {
        var style = string.Join(';', values.Where(value => !string.IsNullOrEmpty(value)));
        return style.Length == 0 ? "" : " style=\"" + Html.Escape(style) + "\"";
    }

    private const string Icon = "<svg class=\"search-icon\" viewBox=\"0 0 24 24\" width=\"24\" height=\"24\" aria-hidden=\"true\" focusable=\"false\"><path d=\"M13 5c-3.3 0-6 2.7-6 6 0 1.4.5 2.7 1.3 3.7l-3.8 3.8 1.1 1.1 3.8-3.8c1 .8 2.3 1.3 3.7 1.3 3.3 0 6-2.7 6-6S16.3 5 13 5zm0 10.5c-2.5 0-4.5-2-4.5-4.5s2-4.5 4.5-4.5 4.5 2 4.5 4.5-2 4.5-4.5 4.5z\"></path></svg>";
}
