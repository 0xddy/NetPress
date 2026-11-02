using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>按钮宽度的 WordPress 保存值与按钮组布局。百分比要扣掉同一行相邻按钮所需的间距。</summary>
public static class BlockButtonWidth
{
    private const string Prefix = "var:preset|dimension|";

    /// <summary>没有自定义尺寸预设时使用的四档百分比。</summary>
    public static IReadOnlyList<ThemePreset> Defaults { get; } = Array.AsReadOnly<ThemePreset>([
        new("25", "25", "25%"), new("50", "50", "50%"), new("75", "75", "75%"), new("100", "100", "100%"),
    ]);

    /// <summary>允许安全的非负长度、零及尺寸预设引用。</summary>
    public static bool IsValid(string? value) => BlockBorder.IsLength(value) || Preset(value) is not null;

    /// <summary>返回按钮外层的布局变量。局部零在访客页继承主题；全局百分比在纵向排列时仍扣除间距。</summary>
    public static string? BoxStyle(string? value, IReadOnlyList<ThemePreset>? dimensions, bool global = false)
    {
        if (!IsValid(value) || !global && value == "0")
            return null;
        var width = value!;
        if (Preset(width) is { } slug)
        {
            var resolved = dimensions?.FirstOrDefault(item => item.Slug == slug)?.Value
                ?? Defaults.FirstOrDefault(item => item.Slug == slug)?.Value;
            width = BlockBorder.IsLength(resolved) ? resolved! : $"var(--np-dimension-{slug})";
        }
        if (width == "0")
            width = "0px";
        var horizontal = width;
        if (width.EndsWith('%') && width != "100%")
            horizontal = $"calc({width} - var(--np-style-block-gap,.5em) * (1 - {width[..^1]} / 100))";
        return $"--np-button-width:{horizontal};--np-button-vertical:{(global ? horizontal : width)};--np-button-basis:{(!global && width == "100%" ? "100%" : "auto")}";
    }

    private static string? Preset(string? value)
    {
        if (value is not { Length: <= 128 } || !value.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var slug = value[Prefix.Length..];
        return slug.Length > 0 && slug[0] != '-' && slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ? slug : null;
    }
}
