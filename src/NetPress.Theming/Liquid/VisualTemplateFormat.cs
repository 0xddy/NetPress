using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Themes;

namespace NetPress.Theming.Liquid;

internal static class VisualTemplateFormat
{
    internal const string TwentyTwentyFiveFrame = "twentytwentyfive";

    internal static VisualTemplateDocument Read(string source)
    {
        var body = TemplateValidator.ParseBlockTemplate(source);
        using var parsed = JsonDocument.Parse(source);
        if (!parsed.RootElement.TryGetProperty("npTemplate", out var metadata) || metadata.ValueKind != JsonValueKind.Object)
            return new(body);

        var types = metadata.TryGetProperty("contentTypes", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.String)
                .Select(static item => item.GetString()!).Distinct(StringComparer.Ordinal).ToArray()
            : [];
        return new(body) { Frame = ReadText(metadata, "frame"), Title = ReadText(metadata, "title"), ContentTypes = types };
    }

    internal static string Write(VisualTemplateDocument document)
    {
        var root = JsonNode.Parse(document.Body.ToJson())!.AsObject();
        root["npTemplate"] = new JsonObject
        {
            ["frame"] = document.Frame,
            ["title"] = document.Title,
            ["contentTypes"] = new JsonArray([.. document.ContentTypes.Select(static type => (JsonNode?)JsonValue.Create(type))]),
        };
        return root.ToJsonString();
    }

    private static string? ReadText(JsonElement metadata, string name) =>
        metadata.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
