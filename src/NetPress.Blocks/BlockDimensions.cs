using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>支持声明决定最小尺寸是否生效；未支持或无效的属性仍由正文原样保存。</summary>
internal static partial class BlockDimensions
{
    internal static string? Build(BlockSupports supports, JsonElement attrs)
    {
        var declarations = new List<string>();
        var ratio = supports.AspectRatio ? Ratio(attrs) : null;
        if (ratio is not null && ratio != "auto")
        {
            declarations.Add("aspect-ratio:" + ratio + ";min-height:unset;height:unset");
        }
        else
        {
            Add(supports.MinHeight, "minHeight", "min-height");
            if (supports.AspectRatio)
            {
                if (declarations.Count > 0)
                    declarations.Add("aspect-ratio:unset");
                else if (ratio == "auto")
                    declarations.Add("aspect-ratio:auto");
            }
        }
        Add(supports.MinWidth, "minWidth", "min-width");
        return declarations.Count == 0 ? null : string.Join(';', declarations);

        void Add(bool supported, string name, string property)
        {
            if (supported && attrs.ValueKind == JsonValueKind.Object
                && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { } length && Length().IsMatch(length))
            {
                declarations.Add(property + ":" + length);
            }
        }
    }

    internal static string? Ratio(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("aspectRatio", out var value)
            || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 64 } text)
        {
            return null;
        }
        var compact = string.Concat(text.Where(static c => !char.IsWhiteSpace(c)));
        return compact == "auto" ? "auto" : ImageDimensions.Ratio(compact);
    }

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();
}
