using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Themes;

namespace NetPress.Theming.Liquid;

internal static class VisualTemplateFormat
{
    internal const string TwentyTwentyFiveFrame = "twentytwentyfive";

    internal static VisualTemplateDocument Read(string source)
    {
        using var parsed = JsonDocument.Parse(source);
        var body = TemplateValidator.ParseBlockTemplate(parsed.RootElement);
        if (!parsed.RootElement.TryGetProperty("npTemplate", out var metadata) || metadata.ValueKind != JsonValueKind.Object)
            return new(body);

        var types = metadata.TryGetProperty("contentTypes", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.String)
                .Select(static item => item.GetString()!).Distinct(StringComparer.Ordinal).ToArray()
            : [];
        return new(body)
        {
            Frame = ReadText(metadata, "frame"),
            Title = ReadText(metadata, "title"),
            Description = ReadText(metadata, "description"),
            AuthorId = ReadAuthor(metadata),
            ContentTypes = types,
        };
    }

    internal static long? ReadAuthorId(string source)
    {
        using var parsed = JsonDocument.Parse(source);
        return parsed.RootElement.TryGetProperty("npTemplate", out var metadata) && metadata.ValueKind == JsonValueKind.Object
            ? ReadAuthor(metadata) : null;
    }

    internal static string Write(VisualTemplateDocument document)
    {
        var root = JsonNode.Parse(document.Body.ToJson())!.AsObject();
        var metadata = new JsonObject
        {
            ["frame"] = document.Frame,
            ["title"] = document.Title,
            ["contentTypes"] = new JsonArray([.. document.ContentTypes.Select(static type => (JsonNode?)JsonValue.Create(type))]),
        };
        if (document.Description is { } description)
            metadata["description"] = description;
        if (document.AuthorId is { } author)
            metadata["authorId"] = author;
        root["npTemplate"] = metadata;
        return root.ToJsonString();
    }

    private static string? ReadText(JsonElement metadata, string name) =>
        metadata.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? ReadAuthor(JsonElement metadata) =>
        metadata.TryGetProperty("authorId", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var id) && id > 0 ? id : null;
}
