using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Themes;

/// <summary>将变体中的配色或排版属性作为独立的样式层替换。</summary>
public static class ThemePresetLayers
{
    /// <summary>用同一组的预设值替换已有属性。没有预设值时恢复该组的继承值。</summary>
    public static JsonElement? Replace(JsonElement? target, JsonElement? preset, string group, bool settings)
    {
        if (group is not ("color" or "typography"))
            throw new ArgumentOutOfRangeException(nameof(group));
        var result = target is { ValueKind: JsonValueKind.Object } current ? JsonObject.Create(current)! : new JsonObject();
        var source = preset is { ValueKind: JsonValueKind.Object } candidate ? JsonObject.Create(candidate) : null;
        if (settings)
        {
            result.Remove(group);
            if (source?[group] is { } values)
                result[group] = values.DeepClone();
        }
        else
        {
            Remove(result, group);
            if (source is not null)
                Apply(result, source, group);
        }
        if (result.Count == 0)
            return null;
        using var document = JsonDocument.Parse(result.ToJsonString());
        return document.RootElement.Clone();
    }

    private static void Remove(JsonObject target, string group)
    {
        foreach (var (key, value) in target.ToArray())
        {
            if (BelongsTo(key, value, group))
            {
                target.Remove(key);
            }
            else if (value is JsonObject child)
            {
                Remove(child, group);
                if (child.Count == 0)
                    target.Remove(key);
            }
        }
    }

    private static void Apply(JsonObject target, JsonObject source, string group)
    {
        foreach (var (key, value) in source)
        {
            if (BelongsTo(key, value, group))
            {
                target[key] = value?.DeepClone();
            }
            else if (value is JsonObject child)
            {
                var section = target[key] as JsonObject ?? new JsonObject();
                Apply(section, child, group);
                if (section.Count > 0 && section.Parent is null)
                    target[key] = section;
            }
        }
    }

    private static bool BelongsTo(string name, JsonNode? value, string group) =>
        group == "color" ? name is "color" or "gradient" || name == "background" && value is JsonValue ||
            name.EndsWith("Color", StringComparison.Ordinal) || name.EndsWith("Gradient", StringComparison.Ordinal) :
            name is "typography" or "fontFamily" or "fontSize" or "fontWeight" or "fontStyle" or "lineHeight" or "letterSpacing" or
            "textTransform" or "textDecoration" or "textAlign" or "textIndent" or "textIndentAll" or "textColumns" or "writingMode";
}
