using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>批注根引用与行内标记的原生出口及跨站映射；不改其他 metadata 或普通高亮。</summary>
internal static class EditorNoteTransfer
{
    internal static IReadOnlyList<long> MentionedUsers(string html)
    {
        if (!html.Contains("wp-note-mention", StringComparison.Ordinal))
            return [];
        using var document = new HtmlParser().ParseDocument(html);
        return document.QuerySelectorAll("span.wp-note-mention").SelectMany(static mention => mention.ClassList)
            .Where(static token => token.StartsWith("user-", StringComparison.Ordinal))
            .Select(static token => long.TryParse(token.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(static id => id > 0).Distinct().ToArray();
    }

    internal static string RemapMentions(string html, IReadOnlyDictionary<long, long> users)
    {
        if (!html.Contains("wp-note-mention", StringComparison.Ordinal))
            return html;
        using var document = new HtmlParser().ParseDocument("");
        var body = document.Body!;
        body.InnerHtml = html;
        foreach (var mention in body.QuerySelectorAll("span.wp-note-mention"))
        {
            foreach (var token in mention.ClassList.Where(static token => token.StartsWith("user-", StringComparison.Ordinal)).ToArray())
            {
                mention.ClassList.Remove(token);
                if (long.TryParse(token.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && users.GetValueOrDefault(id) is > 0 and var mapped)
                {
                    mention.ClassList.Add("user-" + mapped.ToString(CultureInfo.InvariantCulture));
                }
            }
        }
        return body.InnerHtml;
    }

    internal static void ImportMetadata(Block block, JsonObject? source)
    {
        if (source?["metadata"] is not JsonObject metadata || !metadata.Any(static field => !Projected(field.Key)))
        {
            return;
        }

        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        if (attrs["metadata"] is not JsonObject target)
        {
            attrs["metadata"] = target = new JsonObject();
        }

        foreach (var (key, value) in metadata.Where(static field => !Projected(field.Key)))
        {
            target[key] = value?.DeepClone();
        }
        block.Attrs = JsonSerializer.SerializeToElement(attrs);
    }

    internal static string? ExportMetadata(Block block, string? attributes)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } raw || !raw.TryGetProperty("metadata", out var metadata)
            || metadata.ValueKind != JsonValueKind.Object || !metadata.EnumerateObject().Any(field => Exported(block.Type, field.Name)))
        {
            return attributes;
        }

        var result = attributes is null ? new JsonObject() : JsonNode.Parse(attributes)!.AsObject();
        if (result["metadata"] is not JsonObject target)
        {
            result["metadata"] = target = new JsonObject();
        }

        foreach (var field in metadata.EnumerateObject().Where(field => Exported(block.Type, field.Name)))
        {
            if (!target.ContainsKey(field.Name))
            {
                target[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            }
        }
        return result.ToJsonString().Replace("--", "\\u002d\\u002d", StringComparison.Ordinal);
    }

    private static bool Projected(string key) => key is "bindings" or "name" or "blockVisibility" or "ignoredHookedBlocks";

    // 文章叶子出口已经按当前模式重建兼容快照，通用元数据补全不能复活旧桥接。
    private static bool Exported(string type, string key) => !Projected(key)
        && (key != "netpressPost" || type is not ("core/post-title" or "core/post-excerpt" or "core/post-author"));

    internal static bool Remap(BlockTree tree, IReadOnlyDictionary<long, long> ids, IBlockRegistry? registry)
    {
        var changed = false;
        foreach (var block in tree.Flatten())
        {
            if (block.Attrs is not { ValueKind: JsonValueKind.Object } raw)
            {
                continue;
            }
            if (!(raw.TryGetProperty("metadata", out var sourceMetadata) && sourceMetadata.ValueKind == JsonValueKind.Object
                    && sourceMetadata.TryGetProperty("noteId", out _)) && !raw.GetRawText().Contains("wp-note", StringComparison.Ordinal))
            {
                continue;
            }

            var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
            if (attrs["metadata"] is JsonObject metadata && metadata.TryGetPropertyValue("noteId", out var supplied))
            {
                var original = supplied is JsonArray list ? list.ToArray() : [supplied];
                var mapped = original.Select(Id).Where(static id => id > 0).Select(id => ids.GetValueOrDefault(id)).Where(static id => id > 0).Distinct().ToArray();
                if (mapped.Length > 0)
                {
                    metadata["noteId"] = new JsonArray(mapped.Select(static id => JsonValue.Create(id)).ToArray<JsonNode?>());
                }
                else
                {
                    metadata.Remove("noteId");
                    if (metadata.Count == 0)
                    {
                        attrs.Remove("metadata");
                    }
                }
            }

            foreach (var definition in registry?.Find(block.Type)?.Attributes ?? [])
            {
                if (definition.Type == BlockAttributeType.RichText && !definition.Plain && attrs.ContainsKey(definition.Name))
                {
                    attrs[definition.Name] = Rewrite(attrs[definition.Name], ids);
                }
            }

            if (block.Type is "core/table" or "core/tab-list")
            {
                var key = block.Type == "core/table" ? "rows" : "tabs";
                if (attrs.ContainsKey(key))
                {
                    attrs[key] = Rewrite(attrs[key], ids);
                }
            }

            var updated = JsonSerializer.SerializeToElement(attrs);
            if (!JsonElement.DeepEquals(raw, updated))
            {
                block.Attrs = updated;
                changed = true;
            }
        }

        return changed;
    }

    private static long Id(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return 0;
        }
        if (value.TryGetValue<long>(out var id))
        {
            return id is > 0 and <= 9007199254740991 ? id : 0;
        }
        return value.TryGetValue<string>(out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && number is > 0 and <= 9007199254740991 && Math.Truncate(number) == number ? (long)number : 0;
    }

    private static JsonNode? Rewrite(JsonNode? node, IReadOnlyDictionary<long, long> ids)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var html) && html.Contains("wp-note", StringComparison.Ordinal))
        {
            using var document = new HtmlParser().ParseDocument("");
            var body = document.Body!;
            body.InnerHtml = html;
            var markers = body.QuerySelectorAll("mark.wp-note[data-id]");
            if (markers.Length == 0)
            {
                return node.DeepClone();
            }
            foreach (var marker in markers)
            {
                var mapped = long.TryParse(marker.GetAttribute("data-id"), NumberStyles.None, CultureInfo.InvariantCulture, out var old)
                    ? ids.GetValueOrDefault(old) : 0;
                if (mapped > 0)
                {
                    marker.SetAttribute("data-id", mapped.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    // 失去锚点时只去批注包装，保留子节点及其其他格式，避免指向本站同号批注。
                    while (marker.FirstChild is { } child)
                    {
                        marker.Parent!.InsertBefore(child, marker);
                    }
                    marker.Remove();
                }
            }

            return JsonValue.Create(body.InnerHtml);
        }

        if (node is JsonArray array)
        {
            return new JsonArray(array.Select(item => Rewrite(item, ids)).ToArray());
        }

        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var (key, item) in obj)
            {
                result[key] = Rewrite(item, ids);
            }
            return result;
        }

        return node?.DeepClone();
    }
}
