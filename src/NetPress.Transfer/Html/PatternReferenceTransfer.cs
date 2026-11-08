using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>同步样板引用使用原生的区块名与属性名，不迁移旧覆盖结构。</summary>
internal static class PatternReferenceTransfer
{
    private static readonly string[] InlineFields = ["content", "text", "caption"];

    internal static Block? Import(JsonObject? source, HtmlConvertOptions options)
    {
        if (Id(source?["ref"]) is not { } id || id <= 0)
            return null;
        var reference = options.MapContentId is { } map ? map(id) : id;
        if (reference is not > 0)
            return null;

        var attrs = new JsonObject { ["ref"] = reference.Value };
        if (source?["content"] is JsonObject content)
        {
            var overrides = content.DeepClone().AsObject();
            RemapMedia(overrides, options.MapMediaId);
            if (options.RewriteUrl is { } rewrite)
            {
                foreach (var fields in overrides.Select(static field => field.Value).OfType<JsonObject>())
                {
                    if (QuoteTransfer.Text(fields, "url") is { Length: > 0 } url)
                        fields["url"] = rewrite(url);
                }
            }
            attrs["content"] = overrides;
        }
        return HtmlBlockConverter.Make(PatternContent.RefBlock, attrs);
    }

    internal static void RemapNative(Block block, HtmlConvertOptions options)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } raw)
            return;
        var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
        if (raw.TryGetProperty("ref", out var reference) && reference.ValueKind == JsonValueKind.Number &&
            reference.TryGetInt64(out var id) && options.MapContentId is { } map)
        {
            attrs["ref"] = id > 0 ? map(id) ?? 0 : 0;
        }
        if (attrs["content"] is JsonObject overrides)
            RemapMedia(overrides, options.MapMediaId);
        block.Attrs = JsonSerializer.SerializeToElement(attrs);
    }

    internal static string? Export(Block block, Func<string, string> sanitizeInline)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } raw || !raw.TryGetProperty("ref", out var reference) ||
            reference.ValueKind != JsonValueKind.Number || !reference.TryGetInt64(out var id) || id <= 0)
        {
            return null;
        }
        var attrs = new JsonObject { ["ref"] = id };
        if (raw.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object)
        {
            var overrides = JsonNode.Parse(content.GetRawText())!.AsObject();
            foreach (var fields in overrides.Select(static field => field.Value).OfType<JsonObject>())
            {
                // 原生渲染会从注释取出这些值；沿用保存正文的清洗规则。
                foreach (var key in InlineFields)
                {
                    if (QuoteTransfer.Text(fields, key) is { } text)
                        fields[key] = sanitizeInline(text);
                }
                if (QuoteTransfer.Text(fields, "url") is { Length: > 0 } url && !HtmlBlockConverter.SafeLink(url))
                    fields.Remove("url");
            }
            attrs["content"] = overrides;
        }
        return attrs.ToJsonString().Replace("--", "\\u002d\\u002d", StringComparison.Ordinal);
    }

    private static void RemapMedia(JsonObject content, Func<long, long?>? map)
    {
        if (map is null)
            return;

        // 当前原生允许列表中只有图片覆盖用 id。旧 values 包装和未知嵌套数据原样保留。
        foreach (var fields in content.Select(static field => field.Value).OfType<JsonObject>())
        {
            if (Id(fields["id"]) is not { } id || id <= 0)
                continue;
            if (map(id) is > 0 and var target)
                fields["id"] = target;
            else
                fields.Remove("id");
        }
    }

    private static long? Id(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<long>(out var id) ? id
            : value.TryGetValue<string>(out var text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        : null;
}
