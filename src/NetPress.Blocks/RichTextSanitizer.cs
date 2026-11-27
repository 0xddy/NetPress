using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;

namespace NetPress.Blocks;

/// <summary>
/// 基于 HtmlSanitizer（AngleSharp）的白名单清洗。行内白名单：强调、链接、代码、上下标等；块级白名单在行内之上加段落、标题、列表、引用、
/// 预格式化、图片、表格等。两者都去掉脚本、样式、事件属性与 <c>javascript:</c> 之类的协议；被去掉的普通标签保留其文本，
/// 脚本、样式、框架这类元素连内容一起去掉。<c>target="_blank"</c> 的链接补 <c>rel="noopener noreferrer"</c>。
/// </summary>
public sealed partial class RichTextSanitizer : IRichTextSanitizer
{
    private static readonly string[] InlineTags = ["a", "abbr", "b", "bdo", "strong", "i", "em", "u", "s", "del", "ins", "code", "kbd", "samp", "var", "mark", "sub", "sup", "br", "span", "small", "q", "cite", "wbr", "time"];
    private static readonly string[] BlockTags = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "figure", "figcaption", "img", "hr", "table", "thead", "tbody", "tfoot", "tr", "th", "td", "caption", "div", "details", "summary", "dl", "dt", "dd"];
    private static readonly string[] Attributes = ["href", "title", "rel", "target", "class", "lang", "dir", "datetime", "src", "alt", "width", "height", "loading", "decoding", "colspan", "rowspan", "scope", "start", "open"];
    private static readonly string[] Schemes = ["http", "https", "mailto", "tel"];

    /// <summary>内容本身就危险或无意义的元素：去掉时不保留子节点。</summary>
    private static readonly HashSet<string> DropWithContent = new(["script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "noscript", "template", "textarea", "select", "option", "svg", "math", "head", "title", "meta", "link", "base", "form", "input", "button"], StringComparer.OrdinalIgnoreCase);

    internal static readonly RichTextSanitizer Default = new();

    private readonly HtmlSanitizer _inline = Create(InlineTags);
    private readonly HtmlSanitizer _blockInline = Create([.. InlineTags, "img"], blockInline: true);
    private readonly HtmlSanitizer _block = Create([.. InlineTags, .. BlockTags], keepMore: true);

    /// <inheritdoc />
    public string SanitizeInline(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return html.Length == 0 ? html : _inline.Sanitize(html);
    }

    /// <inheritdoc />
    public string SanitizeBlockInline(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return SanitizeObjects(_blockInline, html);
    }

    /// <inheritdoc />
    public string SanitizeBlock(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return SanitizeObjects(_block, html);
    }

    // HTML 清洗器默认拒绝外来命名空间。先把公式投影为受限 MathML；仅在普通富文本清洗后放回该公式。
    private static string SanitizeObjects(HtmlSanitizer sanitizer, string html)
    {
        if (html.Length == 0 || !html.Contains("<math", StringComparison.OrdinalIgnoreCase))
            return html.Length == 0 ? html : sanitizer.Sanitize(html);
        using var document = new HtmlParser().ParseDocument("<body>" + html);
        var body = document.Body!;
        var formulas = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var math in body.QuerySelectorAll("math"))
        {
            if (InlineMath.Markup(math.OuterHtml) is not { } markup)
            {
                math.Remove();
                continue;
            }
            var token = "npmath" + Guid.NewGuid().ToString("N");
            formulas.Add(token, markup);
            math.Parent!.ReplaceChild(document.CreateTextNode(token), math);
        }
        var clean = sanitizer.Sanitize(body.InnerHtml);
        return formulas.Count == 0 ? clean : FormulaToken().Replace(clean, match => formulas.GetValueOrDefault(match.Value, match.Value));
    }

    [GeneratedRegex("npmath[0-9a-f]{32}")]
    private static partial Regex FormulaToken();

    [GeneratedRegex(@"\Afont-size:\s*([0-9]{1,4}(?:\.[0-9]{1,6})?(?:px|em|rem|vw|vh))\s*;?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineFontSize();

    [GeneratedRegex(@"\A[a-z][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LinkEntityType();

    private static HtmlSanitizer Create(IEnumerable<string> tags, bool keepMore = false, bool blockInline = false)
    {
        var sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase),
            AllowedAttributes = new HashSet<string>(keepMore || blockInline ? [.. Attributes, "style", "data-fn", "data-id", "data-type"] : [.. Attributes, "style"], StringComparer.OrdinalIgnoreCase),
            AllowedSchemes = new HashSet<string>(Schemes, StringComparer.OrdinalIgnoreCase),
            UriAttributes = new HashSet<string>(["href", "src"], StringComparer.OrdinalIgnoreCase),
            AllowedCssProperties = new HashSet<string>(keepMore || blockInline ? ["width", "font-size"] : ["font-size"], StringComparer.OrdinalIgnoreCase),
            AllowedAtRules = new HashSet<AngleSharp.Css.Dom.CssRuleType>(),
        })
        {
            KeepChildNodes = true,
            AllowDataAttributes = false,
        };
        if (keepMore)
        {
            sanitizer.RemovingComment += static (_, e) => e.Cancel = e.Comment.Data.Trim().Equals("more", StringComparison.OrdinalIgnoreCase);
        }

        sanitizer.RemovingTag += static (_, e) =>
        {
            if (DropWithContent.Contains(e.Tag.LocalName))
            {
                e.Tag.InnerHtml = "";
            }
        };
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is IElement identity && (identity.HasAttribute("data-id") || identity.HasAttribute("data-type")))
            {
                var link = identity is IHtmlAnchorElement && identity.HasAttribute("href")
                    && identity.GetAttribute("data-type") is { } type && LinkEntityType().IsMatch(type);
                var note = identity.LocalName == "mark" && identity.ClassList.Contains("wp-note");
                if (!link)
                {
                    identity.RemoveAttribute("data-type");
                }
                if ((link || note)
                    && long.TryParse(identity.GetAttribute("data-id"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var entityId)
                    && entityId is > 0 and <= 9007199254740991)
                {
                    identity.SetAttribute("data-id", entityId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else
                {
                    identity.RemoveAttribute("data-id");
                    identity.RemoveAttribute("data-type");
                }
            }
            if (e.Node is IElement footnote && footnote.GetAttribute("data-fn") is { } id)
            {
                if (footnote.LocalName == "sup" && int.TryParse(footnote.TextContent, out var number) && BlockFootnotes.Reference(id, number) is { } reference)
                {
                    footnote.OuterHtml = reference;
                    return;
                }
                footnote.RemoveAttribute("data-fn");
            }
            if (blockInline && e.Node is IElement { LocalName: "img" } image)
            {
                if (InlineImage.Markup(image.GetAttribute("src"), image.GetAttribute("alt"), image.ClassName, image.GetAttribute("style")) is { } markup)
                    image.OuterHtml = markup;
                else
                    image.Remove();
                return;
            }
            if (e.Node is IElement styled && styled.GetAttribute("style") is { } style)
            {
                if (styled.LocalName == "img" && InlineImage.Width(style) is { } width)
                    styled.SetAttribute("style", "width: " + width + ";");
                else if (styled.LocalName == "span" && InlineFontSize().Match(style) is { Success: true } size)
                    styled.SetAttribute("style", "font-size: " + size.Groups[1].Value + ";");
                else
                    styled.RemoveAttribute("style");
            }
            if (e.Node is IElement element && element.GetAttribute("class")?.Contains("-custom-css-", StringComparison.Ordinal) == true)
            {
                foreach (var token in element.ClassList.Where(BlockCss.IsScopeClass).ToArray())
                    element.ClassList.Remove(token);
                if (element.ClassList.Length == 0)
                    element.RemoveAttribute("class");
            }
            if (e.Node is IHtmlAnchorElement anchor && anchor.HasAttribute("target") && string.Equals(anchor.GetAttribute("target"), "_blank", StringComparison.OrdinalIgnoreCase))
            {
                var relations = (anchor.GetAttribute("rel") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(static token => token.ToLowerInvariant())
                    .Where(static token => token != "opener" && token.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                    .Concat(["noopener", "noreferrer"]).Distinct(StringComparer.Ordinal);
                anchor.SetAttribute("rel", string.Join(' ', relations));
            }
        };
        return sanitizer;
    }
}

/// <summary>
/// 保存前按区块定义清洗区块树：定义里每个 <see cref="BlockAttributeType.RichText"/> 属性按行内白名单清洗；
/// <c>core/html</c> 与 <c>core/freeform</c>（经典）的 <c>html</c> 在没有 <c>html:unfiltered</c> 能力时按块级白名单清洗；子区块递归。
/// 注册表里没有定义的区块（插件停用、未知类型）属性一律不动，原样留着。
/// 顺便把 <c>core/list</c> 的旧 <c>items</c> 字符串数组升级成 <c>core/list-item</c> 子区块——旧内容下次保存时就升上来，
/// 渲染器仍然认 <c>items</c>。
/// </summary>
/// <remarks>
/// 例外由定义自己声明：<see cref="BlockAttributeDefinition.Plain"/> 为真的 richtext 属性（<c>core/code</c> 的 <c>text</c> 就是
/// 用 <see cref="BlockAttributeDefinition.PlainText"/> 声明的）是纯文本的行内内容，保存时保留源码，由渲染器安全输出，
/// 所以这里跳过——不再按区块名硬编码。
/// 「对象元素的数组」属性按表格约定处理：每个元素的 <c>cells</c> 数组里的字符串按行内白名单清洗（见 <see cref="TableBlock"/>）。
/// </remarks>
public sealed class BlockSanitizer : IBlockSanitizer
{
    /// <summary>表格型属性里存单元格的键。</summary>
    private const string CellsKey = "cells";

    private readonly IRichTextSanitizer _sanitizer;
    private readonly IBlockRegistry _registry;

    /// <summary>创建清洗器。</summary>
    /// <param name="sanitizer">富文本清洗。</param>
    /// <param name="registry">区块注册表；不给时用只含核心区块的缺省注册表。</param>
    public BlockSanitizer(IRichTextSanitizer sanitizer, IBlockRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(sanitizer);
        _sanitizer = sanitizer;
        _registry = registry ?? CoreBlocks.Default;
    }

    /// <inheritdoc />
    public BlockTree Sanitize(BlockTree tree, SanitizeContext context)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.IsEmpty)
        {
            return tree;
        }

        var changed = false;
        var blocks = new List<Block>(tree.Blocks.Count);
        foreach (var block in tree.Blocks)
        {
            blocks.Add(SanitizeBlock(block, context, ref changed));
        }

        var cleaned = changed ? new BlockTree { Version = tree.Version, Blocks = blocks, IgnoredHookedBlocks = tree.IgnoredHookedBlocks } : tree;
        return new FootnoteDocument(_registry).Sync(cleaned);
    }

    private const int MaxDepth = 64;

    private Block SanitizeBlock(Block block, SanitizeContext context, ref bool changed, int depth = 0)
    {
        var definition = _registry.Find(block.Type);
        JsonObject? attrs = null;
        var attrsChanged = false;
        List<Block>? upgraded = null;
        if (definition is not null && block.Attrs is { ValueKind: JsonValueKind.Object } element)
        {
            var strippedElement = BlockSchema.StripCaseVariantAttributes(definition, element, out var stripped);
            if (stripped)
            {
                element = strippedElement;
                attrs = JsonNode.Parse(element.GetRawText()) as JsonObject ?? [];
                attrsChanged = true;
            }

            JsonObject Mutable() => attrs ??= JsonNode.Parse(element.GetRawText()) as JsonObject ?? [];

            if (block.Type == "core/button" && block.GetString("tagName") == "button" &&
                (element.TryGetProperty("url", out _) || element.TryGetProperty("target", out _) || element.TryGetProperty("rel", out _)))
            {
                // WordPress 从 <a> 读取链接字段，保存成 <button> 后重新载入时它们为空。
                var mutable = Mutable();
                attrsChanged |= mutable.Remove("url");
                attrsChanged |= mutable.Remove("target");
                attrsChanged |= mutable.Remove("rel");
            }
            if (block.Type == "core/image" && block.GetBoolean("isDecorative"))
            {
                if (element.TryGetProperty("link", out _) || element.TryGetProperty("caption", out _))
                {
                    var mutable = Mutable();
                    attrsChanged |= mutable.Remove("link");
                    attrsChanged |= mutable.Remove("caption");
                }
                // 装饰状态影响渲染；绑定来源的独立回退必须在保存重开后仍然保留。
                if (block.Bindings?.ContainsKey("alt") != true && block.GetString("alt") != "")
                {
                    Mutable()["alt"] = "";
                    attrsChanged = true;
                }
            }
            if (block.Type == "core/footnotes" && element.TryGetProperty("notes", out var source))
            {
                var notes = BlockFootnotes.Notes(source, _sanitizer.SanitizeBlockInline);
                if (!JsonNode.DeepEquals(Mutable()["notes"], notes))
                {
                    Mutable()["notes"] = notes;
                    attrsChanged = true;
                }
            }
            if (!context.AllowCustomCss && !context.AllowUnfilteredHtml && definition.Attribute("customCss") is not null && element.TryGetProperty("customCss", out _))
                attrsChanged |= Mutable().Remove("customCss");

            foreach (var attribute in definition.Attributes)
            {
                if (block.Type == "core/code" && attribute.Name == "formattedText")
                {
                    if (element.TryGetProperty("formattedText", out _))
                        attrsChanged |= CleanCodeFormat(Mutable(), block);
                }
                else if (block.Type == "core/quote" && attribute.Name == "citation" && block.GetString("citationFormat") == "html" ||
                    block.Type == "core/categories" && attribute.Name == "label" ||
                    block.Type is "core/preformatted" or "core/verse" or "core/read-more" && attribute.Name == "content" ||
                    block.Type == "core/pullquote" && attribute.Name is "value" or "citation")
                {
                    if (element.TryGetProperty(attribute.Name, out _))
                        attrsChanged |= Clean(element, Mutable, attribute.Name, text => QuoteBlock.SanitizeCitation(text, _sanitizer));
                }
                else if (attribute.Type == BlockAttributeType.RichText && !attribute.Plain)
                {
                    if (element.TryGetProperty(attribute.Name, out _))
                        attrsChanged |= Clean(element, Mutable, attribute.Name, _sanitizer.SanitizeBlockInline);
                }
                else if (context.DropUnsafeUrls && attribute.Type == BlockAttributeType.Url &&
                    element.TryGetProperty(attribute.Name, out var address) && address.ValueKind == JsonValueKind.String &&
                    address.GetString() is { Length: > 0 } url && BlockSchema.NavigationUrl(url) is null)
                {
                    attrsChanged |= Mutable().Remove(attribute.Name);
                }
                else if (attribute is { Type: BlockAttributeType.List, Items: BlockAttributeType.Record } && element.TryGetProperty(attribute.Name, out _))
                {
                    attrsChanged |= CleanRows(Mutable(), attribute.Name, block.Type == "core/tab-list" && attribute.Name == "tabs");
                }
            }

            if ((string.Equals(block.Type, "core/html", StringComparison.Ordinal) || string.Equals(block.Type, "core/freeform", StringComparison.Ordinal)) && !context.AllowUnfilteredHtml && element.TryGetProperty("html", out _))
            {
                attrsChanged |= Clean(element, Mutable, "html", _sanitizer.SanitizeBlock);
            }

            if (string.Equals(block.Type, "core/list", StringComparison.Ordinal) && element.TryGetProperty("items", out var listItems) && listItems.ValueKind == JsonValueKind.Array && Mutable()["items"] is JsonArray items)
            {
                upgraded = ToListItems(items);
                Mutable().Remove("items");
                attrsChanged = true;
            }
        }

        List<Block>? children = null;
        var childrenChanged = false;
        if (block.Children.Count > 0 && depth < MaxDepth)
        {
            children = new List<Block>(block.Children.Count);
            foreach (var child in block.Children)
            {
                children.Add(SanitizeBlock(child, context, ref childrenChanged, depth + 1));
            }
        }
        else if (block.Children.Count > 0)
        {
            children = [];
            childrenChanged = true;
        }

        if (upgraded is not null)
        {
            upgraded.AddRange(children ?? block.Children);
            children = upgraded;
            childrenChanged = true;
        }

        var storedAttrs = attrsChanged ? JsonNodes.ToElement(attrs!) : block.Attrs;
        var needsReview = BlockSchema.NeedsReview(definition, block, storedAttrs);
        if (!attrsChanged && !childrenChanged && needsReview == block.NeedsReview)
        {
            return block;
        }

        changed = true;
        return new Block
        {
            Id = block.Id,
            Name = block.Name,
            Visibility = block.Visibility,
            Type = block.Type,
            Attrs = storedAttrs,
            NeedsReview = needsReview,
            Version = block.Version,
            Children = children ?? block.Children,
            Bindings = block.Bindings,
            IgnoredHookedBlocks = block.IgnoredHookedBlocks,
        };
    }

    private bool CleanCodeFormat(JsonObject attrs, Block block)
    {
        const string key = "formattedText";
        if (!attrs.ContainsKey(key))
            return false;
        var rich = block.GetString(key);
        var clean = CodeInlineHtml.Normalize(block.GetString("text") ?? "", rich, _sanitizer);
        if (clean is null)
            return attrs.Remove(key);
        if (clean == rich)
            return false;
        attrs[key] = clean;
        return true;
    }

    /// <summary>旧 <c>items</c> 数组 → <c>core/list-item</c> 子区块（文字按行内白名单清洗）。</summary>
    private List<Block> ToListItems(JsonArray items)
    {
        var blocks = new List<Block>(items.Count);
        foreach (var item in items)
        {
            var text = item is JsonValue value && value.TryGetValue<string>(out var raw) ? _sanitizer.SanitizeBlockInline(raw) : "";
            var attrs = new JsonObject { ["text"] = text };
            blocks.Add(new Block { Type = "core/list-item", Attrs = JsonNodes.ToElement(attrs) });
        }

        return blocks;
    }

    /// <summary>表格型属性：数组里每个对象的 <c>cells</c> 数组，字符串逐个按行内白名单清洗。</summary>
    private bool CleanRows(JsonObject attrs, string name, bool labels)
    {
        if (attrs[name] is not JsonArray rows)
        {
            return false;
        }

        var changed = false;
        foreach (var row in rows)
        {
            if (labels && row is JsonObject label)
                changed |= Clean(label, "label", _sanitizer.SanitizeBlockInline);
            if (row is not JsonObject obj || obj[CellsKey] is not JsonArray cells)
            {
                continue;
            }

            for (var i = 0; i < cells.Count; i++)
            {
                if (cells[i] is not JsonValue value || !value.TryGetValue<string>(out var text))
                {
                    continue;
                }

                var result = _sanitizer.SanitizeBlockInline(text);
                if (!string.Equals(result, text, StringComparison.Ordinal))
                {
                    cells[i] = result;
                    changed = true;
                }
            }
        }

        return changed;
    }

    private static bool Clean(JsonElement element, Func<JsonObject> mutable, string name, Func<string, string> clean)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { } text)
        {
            return false;
        }

        var result = clean(text);
        if (string.Equals(result, text, StringComparison.Ordinal))
        {
            return false;
        }

        mutable()[name] = result;
        return true;
    }

    private static bool Clean(JsonObject attrs, string name, Func<string, string> clean)
    {
        if (attrs[name] is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            return false;
        }

        var result = clean(text);
        if (string.Equals(result, text, StringComparison.Ordinal))
        {
            return false;
        }

        attrs[name] = result;
        return true;
    }
}

/// <summary>复用共享富文本清洗器，避免渲染器按块重复分配 <see cref="RichTextSanitizer"/>。</summary>
internal static class RichTextSanitizerExtensions
{
    internal static IRichTextSanitizer Sanitizer(this BlockRenderContext context) =>
        context.Services.Sanitizer();

    internal static IRichTextSanitizer Sanitizer(this IServiceProvider services) =>
        services.GetService(typeof(IRichTextSanitizer)) as IRichTextSanitizer ?? RichTextSanitizer.Default;
}
