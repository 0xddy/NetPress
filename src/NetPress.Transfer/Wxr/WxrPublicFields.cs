using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents.Fields;

namespace NetPress.Transfer.Wxr;

/// <summary>按站点已注册的字段读取公开 postmeta。同名的多行可代表一组有序选项。</summary>
internal static class WxrPublicFields
{
    internal static bool IsPublic(string key) => !key.StartsWith('_') && key is not (WxrNamespaces.FootnotesMeta or WxrNamespaces.PatternSyncMeta);

    private static bool Supports(FieldDefinition field) => IsPublic(field.Name) &&
        field.Type switch
        {
            FieldTypes.Text or FieldTypes.Textarea or FieldTypes.RichText or FieldTypes.Integer or FieldTypes.Decimal or
                FieldTypes.Boolean or FieldTypes.DateTime or FieldTypes.Date or FieldTypes.Email or FieldTypes.Url or FieldTypes.Color => true,
            FieldTypes.Select => true,
            _ => false,
        };

    internal static JsonElement? Import(FieldDefinition field, IEnumerable<string> rows)
    {
        if (!Supports(field) || rows.FirstOrDefault() is not { } first)
            return null;
        if (field.Type == FieldTypes.Select && field.Setting("multiple") is { ValueKind: JsonValueKind.True })
            return JsonSerializer.SerializeToElement(WxrMetaValues.ReadList(rows).ToArray(), FieldJsonContext.Default.StringArray);
        var text = WxrMetaValues.ReadString(first);
        // 其余类型继续走内容保存管线的归一化、范围校验及富文本清洗。
        if (field.Type == FieldTypes.Boolean)
            text = text switch { "" or "0" => "false", "1" => "true", _ => text };
        return JsonSerializer.SerializeToElement(text, BlockTreeJsonContext.Default.String);
    }

    internal static IEnumerable<string> Export(FieldDefinition field, JsonElement value)
    {
        if (IsPublic(field.Name) && field.Type is FieldTypes.Relation or FieldTypes.Media)
        {
            foreach (var reference in WxrReferenceField.Export(field, value))
                yield return reference;
            yield break;
        }
        if (!Supports(field))
            yield break;
        if (field.Type == FieldTypes.Select && field.Setting("multiple") is { ValueKind: JsonValueKind.True })
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var option in value.EnumerateArray())
                {
                    if (option.ValueKind == JsonValueKind.String)
                        yield return WxrMetaValues.WriteString(option.GetString()!);
                }
            }
            yield break;
        }
        if (Scalar(value) is { } text)
            yield return text;
    }

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => WxrMetaValues.WriteString(value.GetString()!),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "1",
        JsonValueKind.False => "",
        _ => null,
    };
}
