using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>四边间距与旧版整体内边距共用的包装规则。</summary>
internal static partial class BlockSpacing
{
    internal const string InlinePaddingClass = "np-has-inline-padding";
    private static readonly string[] Sides = ["top", "bottom", "left", "right"];

    internal static string? Build(BlockSupports supports, JsonElement attrs, List<string> classes, bool inlinePresets = false, bool table = false)
    {
        var declarations = new List<string>();
        var hasInlinePadding = false;
        if (supports.Padding && Text(attrs, "padding") is { } padding && Slug().IsMatch(padding))
        {
            classes.Add("has-padding-" + padding);
            hasInlinePadding = true;
            if (table)
            {
                declarations.Add($"--np-table-padding-left:var(--np-spacing-{padding},0px)");
                declarations.Add($"--np-table-padding-right:var(--np-spacing-{padding},0px)");
            }
        }

        foreach (var side in Sides)
        {
            var hasPadding = Add(supports.Padding, "padding", side, Length().IsMatch);
            hasInlinePadding |= hasPadding && side is ("left" or "right");
        }

        foreach (var side in Sides)
        {
            Add(supports.Margin.Contains(side, StringComparer.Ordinal), "margin", side, SignedLength().IsMatch);
        }

        // 约束布局需要区分作者横向留白与只在纵向设置的间距。
        if (supports.Layout && hasInlinePadding)
            classes.Add(InlinePaddingClass);

        return declarations.Count == 0 ? null : string.Join(';', declarations);

        bool Add(bool supported, string kind, string side, Func<string, bool> accepts)
        {
            if (!supported)
            {
                return false;
            }

            var suffix = char.ToUpperInvariant(side[0]) + side[1..];
            var name = kind + suffix;
            var customName = "custom" + char.ToUpperInvariant(kind[0]) + kind[1..] + suffix;
            var tableInlinePadding = table && kind == "padding" && side is ("left" or "right");
            if (Text(attrs, name) is { } preset && Slug().IsMatch(preset))
            {
                classes.Add($"has-{kind}-{side}-{preset}");
                if (inlinePresets)
                    declarations.Add($"{kind}-{side}:var(--np-spacing-{preset})");
                if (tableInlinePadding)
                    declarations.Add($"--np-table-padding-{side}:var(--np-spacing-{preset},0px)");
                return true;
            }
            if (Text(attrs, customName) is { } custom && accepts(custom))
            {
                declarations.Add(kind + "-" + side + ":" + custom);
                if (tableInlinePadding)
                    declarations.Add($"--np-table-padding-{side}:{custom}");
                return true;
            }
            return false;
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
