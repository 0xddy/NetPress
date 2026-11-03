using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents.Fields;

namespace NetPress.Transfer.Wxr;

/// <summary>WordPress 单值 postmeta 在 XML 里都是字符串；由已注册字段的类型确定其含义。</summary>
internal static class WxrScalarFields
{
    internal static bool Supports(FieldDefinition field) => field.Name is not (WxrNamespaces.FootnotesMeta or WxrNamespaces.PatternSyncMeta) &&
        field.Type switch
        {
            FieldTypes.Text or FieldTypes.Textarea or FieldTypes.RichText or FieldTypes.Integer or FieldTypes.Decimal or
                FieldTypes.Boolean or FieldTypes.DateTime or FieldTypes.Date or FieldTypes.Email or FieldTypes.Url or FieldTypes.Color => true,
            FieldTypes.Select => field.Setting("multiple") is not { ValueKind: JsonValueKind.True },
            _ => false,
        };

    internal static JsonElement Import(FieldDefinition field, string text)
    {
        // 其余类型继续走内容保存管线的归一化、范围校验及富文本清洗。
        if (field.Type == FieldTypes.Boolean)
            text = text switch { "" or "0" => "false", "1" => "true", _ => text };
        return JsonSerializer.SerializeToElement(text, BlockTreeJsonContext.Default.String);
    }

    internal static string? Export(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "1",
        JsonValueKind.False => "",
        _ => null,
    };
}
