using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>头像只迁移配置；双色调写回原生颜色分支并保留未知样式。</summary>
internal static class AvatarTransfer
{
    internal static JsonObject Import(JsonObject? source, HtmlConvertOptions options)
    {
        var result = ContextualBlockTransfer.Import(source, false);
        // 头像使用普通浮动对齐，不能沿引用原型把它转换为文字对齐或宽幅。
        foreach (var key in new[] { "align", "textAlign", "blockWidth" })
        {
            result.Remove(key);
            if (source?[key] is { } value)
                result[key] = value.DeepClone();
        }
        ImageTransfer.ImportDuotone(result, source);
        RemapUser(result, options);
        if ((result["duotone"] is not null || result["duotonePreset"] is not null) && result["style"] is JsonObject style && style["color"] is JsonObject color)
        {
            color.Remove("duotone");
            if (color.Count == 0)
                style.Remove("color");
            if (style.Count == 0)
                result.Remove("style");
        }
        return result;
    }

    internal static void RemapUser(JsonObject attrs, HtmlConvertOptions options)
    {
        if (UserId(HtmlBlockConverter.Make("core/avatar", attrs)) is > 0 and var id && options.MapAuthorId is { } map)
            attrs["userId"] = map(id) ?? -1;
    }

    internal static long? UserId(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs || !attrs.TryGetProperty("userId", out var value) || value.ValueKind != JsonValueKind.Number)
            return null;
        if (value.TryGetInt64(out var id))
            return id;
        return value.TryGetDouble(out var number) && double.IsFinite(number) && number >= long.MinValue && number < long.MaxValue ? (long)number : null;
    }

    internal static string Export(Block block)
    {
        var result = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } attrs ? JsonNode.Parse(attrs.GetRawText()) as JsonObject : null;
        foreach (var key in new[] { "align", "textAlign" })
        {
            result.Remove(key);
            if (source?[key] is { } value)
                result[key] = value.DeepClone();
        }
        if (ImageTransfer.ExportDuotone(source) is { } filter)
        {
            if (result["style"] is not JsonObject)
                result["style"] = new JsonObject();
            if (result["style"]!["color"] is not JsonObject)
                result["style"]!["color"] = new JsonObject();
            result["style"]!["color"]!["duotone"] = filter;
        }
        result.Remove("duotone");
        result.Remove("duotonePreset");
        return result.ToJsonString();
    }

}
