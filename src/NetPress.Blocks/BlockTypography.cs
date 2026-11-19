using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>区块排版的样式值；只输出声明的能力和支持的 CSS 值。</summary>
internal static partial class BlockTypography
{
    internal static string? Build(BlockSupports supports, JsonElement attrs, IThemePalette? palette = null)
    {
        var declarations = new List<string>();
        if (supports.FontSize && !Fits(supports, attrs))
        {
            if (Text(attrs, "customFontSize") is { } size && Length().IsMatch(size))
            {
                declarations.Add("font-size:" + (palette?.ResolveCustomFontSize(size) ?? size));
            }
            else if (Text(attrs, "fontSize") is { } preset && Slug().IsMatch(preset))
            {
                declarations.Add($"font-size:var(--np-font-size-{preset})");
            }
        }

        if (supports.FontFamily && Text(attrs, "fontFamily") is { } family && Slug().IsMatch(family))
        {
            declarations.Add($"font-family:var(--np-font-family-{family})");
        }

        Add(supports.FontWeight, "fontWeight", "font-weight", Weight().IsMatch);
        Add(supports.FontStyle, "fontStyle", "font-style", static value => value is "normal" or "italic");
        Add(supports.LineHeight, "lineHeight", "line-height", Number().IsMatch);
        Add(supports.LetterSpacing, "letterSpacing", "letter-spacing", Spacing().IsMatch);
        Add(supports.TextDecoration, "textDecoration", "text-decoration", static value => value is "none" or "underline" or "line-through");
        Add(supports.TextTransform, "textTransform", "text-transform", static value => value is "none" or "uppercase" or "lowercase" or "capitalize");
        Add(supports.TextIndent, "textIndent", "text-indent", BlockTextFlow.IsIndent);
        Add(supports.WritingMode, "writingMode", "writing-mode", BlockTextFlow.IsWritingMode);
        if (supports.TextColumns && attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("textColumns", out var columns) &&
            BlockTextFlow.ParseColumns(columns.ToString()) is { } count)
        {
            declarations.Add("column-count:" + count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return declarations.Count == 0 ? null : string.Join(';', declarations);

        void Add(bool supported, string name, string property, Func<string, bool> accepts)
        {
            if (supported && Text(attrs, name) is { } value && accepts(value))
            {
                declarations.Add(property + ":" + value);
            }
        }
    }

    internal static bool Fits(BlockSupports supports, JsonElement attrs) => supports.FitText &&
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("fitText", out var enabled) && enabled.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();

    [GeneratedRegex(@"\A(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh))\z")]
    private static partial Regex Length();

    [GeneratedRegex(@"\A(?:\d+(?:\.\d+)?|\.\d+)\z")]
    private static partial Regex Number();

    [GeneratedRegex(@"\A(?:normal|bold|[1-9]\d{0,2}|1000)\z")]
    private static partial Regex Weight();

    [GeneratedRegex(@"\A(?:normal|0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Spacing();
}
