using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Dom;
using Ganss.Xss;

namespace NetPress.Blocks;

/// <summary>
/// 基于 HtmlSanitizer（AngleSharp）的白名单清洗。行内白名单：强调、链接、代码、上下标等；块级白名单在行内之上加段落、标题、列表、引用、
/// 预格式化、图片、表格等。两者都去掉脚本、样式、事件属性与 <c>javascript:</c> 之类的协议；被去掉的普通标签保留其文本，
/// 脚本、样式、框架这类元素连内容一起去掉。<c>target="_blank"</c> 的链接补 <c>rel="noopener noreferrer"</c>。
/// </summary>
public sealed class RichTextSanitizer : IRichTextSanitizer
{
    private static readonly string[] InlineTags = ["a", "abbr", "b", "strong", "i", "em", "u", "s", "del", "ins", "code", "kbd", "samp", "var", "mark", "sub", "sup", "br", "span", "small", "q", "cite", "wbr", "time"];
    private static readonly string[] BlockTags = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "figure", "figcaption", "img", "hr", "table", "thead", "tbody", "tfoot", "tr", "th", "td", "caption", "div", "details", "summary", "dl", "dt", "dd"];
    private static readonly string[] Attributes = ["href", "title", "rel", "target", "class", "lang", "dir", "datetime", "src", "alt", "width", "height", "loading", "decoding", "colspan", "rowspan", "scope", "start", "open"];
    private static readonly string[] Schemes = ["http", "https", "mailto", "tel"];

    /// <summary>内容本身就危险或无意义的元素：去掉时不保留子节点。</summary>
    private static readonly HashSet<string> DropWithContent = new(["script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "noscript", "template", "textarea", "select", "option", "svg", "math", "head", "title", "meta", "link", "base", "form", "input", "button"], StringComparer.OrdinalIgnoreCase);

    private readonly HtmlSanitizer _inline = Create(InlineTags);
    private readonly HtmlSanitizer _block = Create([.. InlineTags, .. BlockTags]);

    /// <inheritdoc />
    public string SanitizeInline(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return html.Length == 0 ? html : _inline.Sanitize(html);
    }

    /// <inheritdoc />
    public string SanitizeBlock(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return html.Length == 0 ? html : _block.Sanitize(html);
    }

    private static HtmlSanitizer Create(IEnumerable<string> tags)
    {
        var sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase),
            AllowedAttributes = new HashSet<string>(Attributes, StringComparer.OrdinalIgnoreCase),
            AllowedSchemes = new HashSet<string>(Schemes, StringComparer.OrdinalIgnoreCase),
            UriAttributes = new HashSet<string>(["href", "src"], StringComparer.OrdinalIgnoreCase),
            AllowedCssProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedAtRules = new HashSet<AngleSharp.Css.Dom.CssRuleType>(),
        })
        {
            KeepChildNodes = true,
            AllowDataAttributes = false,
        };
        sanitizer.RemovingTag += static (_, e) =>
        {
            if (DropWithContent.Contains(e.Tag.LocalName))
            {
                e.Tag.InnerHtml = "";
            }
        };
        sanitizer.PostProcessNode += static (_, e) =>
        {
            if (e.Node is IHtmlAnchorElement anchor && anchor.HasAttribute("target") && string.Equals(anchor.GetAttribute("target"), "_blank", StringComparison.OrdinalIgnoreCase))
            {
                anchor.SetAttribute("rel", "noopener noreferrer");
            }
        };
        return sanitizer;
    }
}

/// <summary>
/// 保存前清洗区块树：核心区块的富文本属性（段落 / 标题 / 列表项 / 引用的 <c>text</c>、引用的 <c>citation</c>、图片的 <c>caption</c>、
/// 列表的 <c>items</c>）按行内白名单清洗；原始 HTML 区块没有 <c>html:unfiltered</c> 能力时按块级白名单清洗。
/// 代码区块的文本渲染时编码，不清洗。插件区块的属性由插件的区块定义负责（阶段 7）。
/// </summary>
public sealed class BlockSanitizer(IRichTextSanitizer sanitizer) : IBlockSanitizer
{
    private static readonly HashSet<string> InlineTextBlocks = new(["core/paragraph", "core/heading", "core/list-item", "core/quote"], StringComparer.Ordinal);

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

        return changed ? new BlockTree { Version = tree.Version, Blocks = blocks } : tree;
    }

    private Block SanitizeBlock(Block block, SanitizeContext context, ref bool changed)
    {
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } element ? JsonNode.Parse(element.GetRawText()) as JsonObject : null;
        var attrsChanged = false;
        if (attrs is not null)
        {
            if (InlineTextBlocks.Contains(block.Type))
            {
                attrsChanged |= Clean(attrs, "text", sanitizer.SanitizeInline);
            }

            switch (block.Type)
            {
                case "core/quote":
                    attrsChanged |= Clean(attrs, "citation", sanitizer.SanitizeInline);
                    break;
                case "core/image":
                    attrsChanged |= Clean(attrs, "caption", sanitizer.SanitizeInline);
                    break;
                case "core/list":
                    if (attrs["items"] is JsonArray items)
                    {
                        for (var i = 0; i < items.Count; i++)
                        {
                            if (items[i] is JsonValue item && item.TryGetValue<string>(out var text))
                            {
                                var clean = sanitizer.SanitizeInline(text);
                                if (!string.Equals(clean, text, StringComparison.Ordinal))
                                {
                                    items[i] = clean;
                                    attrsChanged = true;
                                }
                            }
                        }
                    }

                    break;
                case "core/html":
                    if (!context.AllowUnfilteredHtml)
                    {
                        attrsChanged |= Clean(attrs, "html", sanitizer.SanitizeBlock);
                    }

                    break;
                default:
                    break;
            }
        }

        List<Block>? children = null;
        var childrenChanged = false;
        if (block.Children.Count > 0)
        {
            children = new List<Block>(block.Children.Count);
            foreach (var child in block.Children)
            {
                children.Add(SanitizeBlock(child, context, ref childrenChanged));
            }
        }

        if (!attrsChanged && !childrenChanged)
        {
            return block;
        }

        changed = true;
        return new Block
        {
            Id = block.Id,
            Type = block.Type,
            Attrs = attrsChanged ? ToElement(attrs!) : block.Attrs,
            Children = children ?? block.Children,
        };
    }

    private static JsonElement ToElement(JsonObject attrs)
    {
        using var document = JsonDocument.Parse(attrs.ToJsonString());
        return document.RootElement.Clone();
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
