using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;

namespace NetPress.Api;

/// <summary>注册表展示文本的输出边界；未知插件或用户原文保持原样。</summary>
internal static class ApiText
{
    internal static string Translate(IStringLocalizer translator, string text)
    {
        var value = translator[text];
        return value.ResourceNotFound ? text : value.Value;
    }

    /// <summary>只翻译 Schema 的展示注解，不改属性名、枚举、默认值与示例。</summary>
    internal static JsonElement Schema(JsonElement schema, IStringLocalizer translator)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return schema;
        }

        var node = JsonNode.Parse(schema.GetRawText())!.AsObject();
        Visit(node, translator);
        return JsonSerializer.SerializeToElement(node);
    }

    private static void Visit(JsonObject schema, IStringLocalizer translator)
    {
        foreach (var (name, value) in schema.ToArray())
        {
            if (name is "title" or "description" && value is JsonValue text && text.TryGetValue<string>(out var label))
            {
                schema[name] = Translate(translator, label);
            }
            else if (name is "properties" or "patternProperties" or "$defs" or "definitions" or "dependentSchemas" && value is JsonObject map)
            {
                foreach (var child in map.Select(static item => item.Value).OfType<JsonObject>())
                {
                    Visit(child, translator);
                }
            }
            else if (name is "allOf" or "anyOf" or "oneOf" or "prefixItems" && value is JsonArray array)
            {
                foreach (var child in array.OfType<JsonObject>())
                {
                    Visit(child, translator);
                }
            }
            else if (name is "items" or "additionalProperties" or "contains" or "not" or "if" or "then" or "else" or "propertyNames" or "unevaluatedProperties" && value is JsonObject child)
            {
                Visit(child, translator);
            }
        }
    }
}
