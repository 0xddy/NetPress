using System.Text;
using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>计数使用的保存正文投影：只读作者输入，不执行绑定、查询、同步样板或其它动态渲染。</summary>
internal static class AuthoredBodyMarkup
{
    internal static string For(BlockTree tree, IBlockRegistry registry, IRichTextSanitizer sanitizer)
    {
        var result = new StringBuilder();
        foreach (var block in tree.Blocks)
            Append(block);
        return result.ToString();

        void Text(string? value, bool literal = false)
        {
            if (value is not null)
                result.Append("<p>").Append(literal ? Html.Escape(value) : value).Append("</p>\n");
        }

        void Append(Block block)
        {
            // None 也有保存文字的例外（图片说明、表格、原始 HTML）；动态配置的富文本则不贡献字数。
            switch (block.Type)
            {
                // WordPress 将「阅读更多」文字保存为动态区块属性，正文原始标记不含该链接。
                case "core/read-more":
                    break;
                case "core/html":
                case "core/freeform":
                    result.Append(block.GetString("html"));
                    break;
                case "core/code":
                    var code = block.GetString("text") ?? "";
                    Text(CodeInlineHtml.Normalize(code, block.GetString("formattedText"), sanitizer) ?? Html.Escape(code));
                    break;
                case "core/quote":
                    Text(block.GetString("text"));
                    Children(block);
                    Text(block.GetString("citation"), block.GetString("citationFormat") != "html");
                    break;
                case "core/pullquote":
                    Text(block.GetString("value"));
                    Text(block.GetString("citation"));
                    break;
                case "core/image":
                case "core/video":
                    Text(block.GetString("caption"));
                    break;
                case "core/gallery":
                    Children(block);
                    Text(block.GetString("caption"));
                    break;
                case "core/embed":
                    Text(block.GetString("url"), literal: true);
                    Text(block.GetString("caption"));
                    break;
                case "core/table":
                    if (block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var row in rows.EnumerateArray())
                        {
                            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("cells", out var cells) && cells.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var cell in cells.EnumerateArray())
                                {
                                    if (cell.ValueKind == JsonValueKind.String)
                                        Text(cell.GetString());
                                }
                            }
                        }
                    }
                    Text(block.GetString("caption"));
                    break;
                default:
                    var content = registry.Find(block.Type)?.Content;
                    if (content?.Kind is BlockContentKind.Inline or BlockContentKind.TextBlocks && content.Attribute is { } name)
                        Text(block.GetString(name));
                    // 保存的嵌套模板只出现一次；子树中的动态叶子仍不会读取实时文章、术语或用户。
                    if (content?.Kind is BlockContentKind.Blocks or BlockContentKind.TextBlocks)
                        Children(block);
                    break;
            }
        }

        void Children(Block block)
        {
            foreach (var child in block.Children)
                Append(child);
        }
    }
}
