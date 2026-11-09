using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>四边间距与旧版整体内边距共用的包装规则。</summary>
internal static partial class BlockSpacing
{
    private static readonly string[] Sides = ["top", "bottom", "left", "right"];

    internal static string? Build(BlockSupports supports, JsonElement attrs, List<string> classes, bool inlinePresets = false)
    {
        var declarations = new List<string>();
        if (supports.Padding && Text(attrs, "padding") is { } padding && Slug().IsMatch(padding))
        {
            classes.Add("has-padding-" + padding);
        }

        foreach (var side in Sides)
        {
            Add(supports.Padding, "padding", side, Length().IsMatch);
        }

        foreach (var side in Sides)
        {
            Add(supports.Margin.Contains(side, StringComparer.Ordinal), "margin", side, SignedLength().IsMatch);
        }

        return declarations.Count == 0 ? null : string.Join(';', declarations);

        void Add(bool supported, string kind, string side, Func<string, bool> accepts)
        {
            if (!supported)
            {
                return;
            }

            var suffix = char.ToUpperInvariant(side[0]) + side[1..];
            var name = kind + suffix;
            var customName = "custom" + char.ToUpperInvariant(kind[0]) + kind[1..] + suffix;
            if (Text(attrs, name) is { } preset && Slug().IsMatch(preset))
            {
                classes.Add($"has-{kind}-{side}-{preset}");
                if (inlinePresets)
                    declarations.Add($"{kind}-{side}:var(--np-spacing-{preset})");
            }
            else if (Text(attrs, customName) is { } custom && accepts(custom))
            {
                declarations.Add(kind + "-" + side + ":" + custom);
            }
        }
    }

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();

    [GeneratedRegex(@"\A(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();

    [GeneratedRegex(@"\A(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex SignedLength();
}
