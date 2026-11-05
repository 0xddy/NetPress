using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;

namespace NetPress.Blocks;

/// <summary>按正文阅读顺序重排脚注。引用先读正文和子区块，再读出处；更新后重新保存得到相同的树。</summary>
internal sealed class FootnoteDocument(IBlockRegistry registry)
{
    private readonly Dictionary<string, string> _content = new(StringComparer.Ordinal);
    private readonly List<(string Id, string Original)> _order = [];
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private bool _hasList;

    internal BlockTree Sync(BlockTree tree)
    {
        var changed = false;
        var blocks = Map(tree.Blocks, Scan, ref changed);
        if (!_hasList && _order.Count == 0)
            return tree;
        var notes = new JsonArray();
        foreach (var (id, original) in _order)
            notes.Add(new JsonObject { ["id"] = id, ["content"] = _content.GetValueOrDefault(original, "") });
        var listAssigned = false;
        if (_hasList)
        {
            blocks = Map(blocks, UpdateList, ref changed);
        }
        else
        {
            blocks = [.. blocks, new Block { Type = "core/footnotes", Attrs = JsonSerializer.SerializeToElement(new { notes }) }];
            changed = true;
        }
        return changed ? new BlockTree { Version = tree.Version, Blocks = blocks, IgnoredHookedBlocks = tree.IgnoredHookedBlocks } : tree;

        Block UpdateList(Block block)
        {
            var primary = block.Type == "core/footnotes" && !listAssigned;
            listAssigned |= primary;
            var childrenChanged = false;
            var children = Map(block.Children, UpdateList, ref childrenChanged);
            var attrs = block.Attrs;
            if (block.Type == "core/footnotes")
            {
                var record = attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
                var expected = primary ? notes : new JsonArray();
                if (!JsonNode.DeepEquals(record["notes"], expected))
                {
                    record["notes"] = expected.DeepClone();
                    return Copy(block, JsonSerializer.SerializeToElement(record), children);
                }
            }
            return childrenChanged ? Copy(block, attrs, children) : block;
        }
    }

    private Block Scan(Block block)
    {
        JsonObject? attrs = null;
        var edited = false;
        if (block.Type == "core/footnotes")
        {
            _hasList = true;
            if (block.Attrs is { ValueKind: JsonValueKind.Object } record && record.TryGetProperty("notes", out var values))
            {
                foreach (var note in BlockFootnotes.Notes(values))
                    _content.TryAdd(note!["id"]!.GetValue<string>(), note["content"]!.GetValue<string>());
            }
        }
        else if (block.Attrs is { ValueKind: JsonValueKind.Object } raw && raw.GetRawText().Contains("data-fn", StringComparison.Ordinal))
        {
            attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
            if (block.Type is "core/html" or "core/freeform" && block.GetString("html") is { } manual)
                _ = Rewrite(manual);
            foreach (var field in registry.Find(block.Type)?.Attributes ?? [])
            {
                if (field.Type == BlockAttributeType.RichText && field.Name != "citation")
                    edited |= Rewrite(attrs, field.Name);
            }
            if (block.Type == "core/table" && attrs["rows"] is JsonArray rows)
            {
                foreach (var row in rows.OfType<JsonObject>())
                {
                    if (row["cells"] is JsonArray cells)
                    {
                        for (var i = 0; i < cells.Count; i++)
                        {
                            if (cells[i] is JsonValue value && value.TryGetValue<string>(out var html) && Rewrite(html) is { } newHtml)
                            {
                                cells[i] = newHtml;
                                edited = true;
                            }
                        }
                    }
                }
            }
        }
        var childrenChanged = false;
        var children = Map(block.Children, Scan, ref childrenChanged);
        if (attrs is not null && (block.Type == "core/pullquote" || block.Type == "core/quote" && block.GetString("citationFormat") == "html"))
            edited |= Rewrite(attrs, "citation");
        return edited || childrenChanged ? Copy(block, edited ? JsonSerializer.SerializeToElement(attrs) : block.Attrs, children) : block;
    }

    private bool Rewrite(JsonObject attrs, string key)
    {
        if (attrs[key] is not JsonValue value || !value.TryGetValue<string>(out var html) || Rewrite(html) is not { } result)
            return false;
        attrs[key] = result;
        return true;
    }

    private string? Rewrite(string html)
    {
        if (!html.Contains("data-fn", StringComparison.Ordinal))
            return null;
        using var doc = new HtmlParser().ParseDocument("<body>" + html);
        var changed = false;
        foreach (var reference in doc.Body!.QuerySelectorAll("sup[data-fn]"))
        {
            if (BlockFootnotes.Id(reference.GetAttribute("data-fn")) is not { } original)
                continue;
            var id = original;
            var occurrence = _order.Count + 1;
            while (!_used.Add(id))
            {
                var seed = original + "." + occurrence.ToString(CultureInfo.InvariantCulture);
                occurrence++;
                id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(seed)).AsSpan(0, 16)).ToString("D");
            }
            _order.Add((id, original));
            var normalized = BlockFootnotes.Reference(id, _order.Count)!;
            if (reference.OuterHtml != normalized)
            {
                reference.OuterHtml = normalized;
                changed = true;
            }
        }
        return changed ? doc.Body.InnerHtml : null;
    }

    private static IReadOnlyList<Block> Map(IReadOnlyList<Block> blocks, Func<Block, Block> edit, ref bool changed)
    {
        List<Block>? result = null;
        for (var i = 0; i < blocks.Count; i++)
        {
            var next = edit(blocks[i]);
            if (next == blocks[i])
                continue;
            result ??= [.. blocks];
            result[i] = next;
            changed = true;
        }
        return result ?? blocks;
    }

    private static Block Copy(Block block, JsonElement? attrs, IReadOnlyList<Block> children) => new()
    {
        Type = block.Type,
        Id = block.Id,
        Name = block.Name,
        Visibility = block.Visibility,
        Version = block.Version,
        NeedsReview = block.NeedsReview,
        Bindings = block.Bindings,
        IgnoredHookedBlocks = block.IgnoredHookedBlocks,
        Attrs = attrs,
        Children = children,
    };
}
