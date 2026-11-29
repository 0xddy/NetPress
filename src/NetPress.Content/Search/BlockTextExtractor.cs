using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Blocks;

namespace NetPress.Contents.Search;

/// <summary>从 <see cref="BlockTree"/> 提取面向全文索引与摘要片段的干净纯文本（剥离 HTML 标签、忽略隐藏区块、控制长度上限）。</summary>
internal static partial class BlockTextExtractor
{
    internal const int MaxExtractedCharacters = 65_536;

    private static readonly HashSet<string> TextAttributeKeys = new(StringComparer.Ordinal)
    {
        "text",
        "content",
        "html",
        "alt",
        "caption",
        "title",
        "description",
        "citation",
        "source",
        "label",
        "summary",
        "value",
        "values",
        "code",
        "markdown",
    };

    private static readonly HashSet<string> StructuredContainerKeys = new(StringComparer.Ordinal)
    {
        "head",
        "body",
        "foot",
        "cells",
        "rows",
        "items",
    };

    [GeneratedRegex(@"<script\b[^>]*>[\s\S]*?</script>|<style\b[^>]*>[\s\S]*?</style>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptOrStyleTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    /// <summary>提取整个区块树的纯文本。</summary>
    public static string Extract(BlockTree? tree)
    {
        if (tree is null || tree.Blocks.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        WalkBlocks(tree.Blocks, sb);
        return NormalizeWhitespace(sb.ToString());
    }

    /// <summary>剥离单段富文本中的 HTML 标签并解码实体，保留干净可读文本。</summary>
    public static string StripHtml(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        if (!value.Contains('<', StringComparison.Ordinal) && !value.Contains('&', StringComparison.Ordinal))
        {
            return NormalizeWhitespace(value);
        }

        var withoutScripts = ScriptOrStyleTagRegex().Replace(value, " ");
        var withoutTags = HtmlTagRegex().Replace(withoutScripts, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return NormalizeWhitespace(decoded);
    }

    private static void WalkBlocks(IReadOnlyList<Block> blocks, StringBuilder sb)
    {
        foreach (var block in blocks)
        {
            if (sb.Length >= MaxExtractedCharacters)
            {
                return;
            }

            if (IsHiddenBlock(block))
            {
                continue;
            }

            if (block.Attrs is { ValueKind: JsonValueKind.Object } attrs)
            {
                ExtractObject(attrs, sb, depth: 0);
            }

            if (block.Children.Count > 0)
            {
                WalkBlocks(block.Children, sb);
            }
        }
    }

    private static bool IsHiddenBlock(Block block) =>
        block.Visibility is { ValueKind: JsonValueKind.False };

    private static void ExtractObject(JsonElement element, StringBuilder sb, int depth)
    {
        if (depth > 6 || sb.Length >= MaxExtractedCharacters)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (sb.Length >= MaxExtractedCharacters)
            {
                return;
            }

            if (property.Value.ValueKind == JsonValueKind.String && TextAttributeKeys.Contains(property.Name))
            {
                AppendText(sb, StripHtml(property.Value.GetString()));
            }
            else if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object && StructuredContainerKeys.Contains(property.Name))
            {
                ExtractContainer(property.Value, sb, depth + 1);
            }
        }
    }

    private static void ExtractContainer(JsonElement element, StringBuilder sb, int depth)
    {
        if (depth > 6 || sb.Length >= MaxExtractedCharacters)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (sb.Length >= MaxExtractedCharacters)
                    {
                        return;
                    }

                    if (item.ValueKind == JsonValueKind.String)
                    {
                        AppendText(sb, StripHtml(item.GetString()));
                    }
                    else if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        ExtractContainer(item, sb, depth + 1);
                    }
                }
                break;

            case JsonValueKind.Object:
                ExtractObject(element, sb, depth);
                break;
        }
    }

    private static void AppendText(StringBuilder sb, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var remaining = MaxExtractedCharacters - sb.Length;
        if (remaining <= 0)
        {
            return;
        }

        if (sb.Length > 0)
        {
            sb.Append(' ');
            remaining--;
        }

        if (remaining <= 0)
        {
            return;
        }

        if (text.Length > remaining)
        {
            sb.Append(text, 0, remaining);
        }
        else
        {
            sb.Append(text);
        }
    }

    private static string NormalizeWhitespace(string text)
    {
        var trimmed = WhitespaceRegex().Replace(text, " ").Trim();
        return trimmed.Length > MaxExtractedCharacters ? trimmed[..MaxExtractedCharacters] : trimmed;
    }
}
