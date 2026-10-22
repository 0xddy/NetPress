using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace NetPress.Blocks;

/// <summary>
/// 核心区块的最小服务端渲染器：段落、标题、列表、引用、代码、图片、分隔线、原始 HTML、分栏、分组。
/// 行内富文本属性（<c>text</c>）是保存时清洗过的受限 HTML，原样输出；其余属性一律编码。
/// 未知类型的区块前台不输出。区块注册表、Liquid 区块模板、属性过滤与缓存随阶段 7 加入。
/// </summary>
public sealed class CoreBlockRenderer : IBlockRenderer
{
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedTypes { get; } = ["core/paragraph", "core/heading", "core/list", "core/list-item", "core/quote", "core/code", "core/image", "core/separator", "core/html", "core/columns", "core/column", "core/group"];

    /// <inheritdoc />
    public Html Render(BlockTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.IsEmpty)
        {
            return Html.Empty;
        }

        var builder = new StringBuilder(1024);
        foreach (var block in tree.Blocks)
        {
            RenderBlock(block, builder);
        }

        return new Html(builder.ToString());
    }

    private static void RenderBlock(Block block, StringBuilder html)
    {
        switch (block.Type)
        {
            case "core/paragraph":
                html.Append("<p>").Append(block.GetString("text")).Append("</p>\n");
                break;
            case "core/heading":
            {
                var level = Math.Clamp(block.GetInt32("level", 2), 1, 6);
                html.Append("<h").Append(level).Append('>').Append(block.GetString("text")).Append("</h").Append(level).Append(">\n");
                break;
            }

            case "core/list":
            {
                var tag = block.GetBoolean("ordered") ? "ol" : "ul";
                html.Append('<').Append(tag).Append(">\n");
                if (block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        html.Append("<li>").Append(item.ValueKind == JsonValueKind.String ? item.GetString() : "").Append("</li>\n");
                    }
                }

                foreach (var child in block.Children)
                {
                    RenderBlock(child, html);
                }

                html.Append("</").Append(tag).Append(">\n");
                break;
            }

            case "core/list-item":
                html.Append("<li>").Append(block.GetString("text")).Append("</li>\n");
                break;
            case "core/quote":
                html.Append("<blockquote><p>").Append(block.GetString("text")).Append("</p>");
                if (block.GetString("citation") is { Length: > 0 } citation)
                {
                    html.Append("<cite>").Append(Encoder.Encode(citation)).Append("</cite>");
                }

                html.Append("</blockquote>\n");
                break;
            case "core/code":
                html.Append("<pre><code>").Append(Encoder.Encode(block.GetString("text") ?? "")).Append("</code></pre>\n");
                break;
            case "core/image":
            {
                html.Append("<figure><img src=\"").Append(Encoder.Encode(block.GetString("url") ?? "")).Append("\" alt=\"").Append(Encoder.Encode(block.GetString("alt") ?? "")).Append('"');
                var width = block.GetInt32("width");
                var height = block.GetInt32("height");
                if (width > 0)
                {
                    html.Append(" width=\"").Append(width.ToString(CultureInfo.InvariantCulture)).Append('"');
                }

                if (height > 0)
                {
                    html.Append(" height=\"").Append(height.ToString(CultureInfo.InvariantCulture)).Append('"');
                }

                html.Append(" loading=\"lazy\" decoding=\"async\">");
                if (block.GetString("caption") is { Length: > 0 } caption)
                {
                    html.Append("<figcaption>").Append(caption).Append("</figcaption>");
                }

                html.Append("</figure>\n");
                break;
            }

            case "core/separator":
                html.Append("<hr>\n");
                break;
            case "core/html":
                html.Append(block.GetString("html")).Append('\n');
                break;
            case "core/columns":
                RenderContainer(block, html, "columns");
                break;
            case "core/column":
                RenderContainer(block, html, "column");
                break;
            case "core/group":
                RenderContainer(block, html, "group");
                break;
            default:
                break;
        }
    }

    private static void RenderContainer(Block block, StringBuilder html, string className)
    {
        html.Append("<div class=\"np-").Append(className).Append("\">\n");
        foreach (var child in block.Children)
        {
            RenderBlock(child, html);
        }

        html.Append("</div>\n");
    }
}
