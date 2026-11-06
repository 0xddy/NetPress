using System.Text.RegularExpressions;
using NetPress.Localization;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>区块投影的安全阴影值与 WordPress 默认预设。</summary>
public static partial class BlockShadow
{
    /// <summary>WordPress 的五种默认阴影；主题关闭默认选项后，旧正文仍可引用这些值。</summary>
    public static IReadOnlyList<ThemePreset> Defaults { get; } = Array.AsReadOnly<ThemePreset>([
        new("natural", I18n.Mark("ShadowPreset.Natural"), "6px 6px 9px rgba(0, 0, 0, 0.2)"),
        new("deep", I18n.Mark("ShadowPreset.Deep"), "12px 12px 50px rgba(0, 0, 0, 0.4)"),
        new("sharp", I18n.Mark("ShadowPreset.Sharp"), "6px 6px 0px rgba(0, 0, 0, 0.2)"),
        new("outlined", I18n.Mark("ShadowPreset.Outlined"), "6px 6px 0px -3px rgb(255, 255, 255), 6px 6px rgb(0, 0, 0)"),
        new("crisp", I18n.Mark("ShadowPreset.Crisp"), "6px 6px 0px rgb(0, 0, 0)"),
    ]);

    /// <summary>仅接受单条无资源请求的阴影声明或预设引用；返回本站 CSS 值。</summary>
    public static string? Css(string? value)
    {
        if (value is not { Length: > 0 and <= 2048 } || value != value.Trim() || value.Contains(';', StringComparison.Ordinal))
            return null;
        if (Preset().Match(value) is { Success: true } preset)
            return "var(--np-shadow-" + preset.Groups["slug"].Value + ")";
        return BlockCss.Declarations("box-shadow:" + value) == "box-shadow:" + value ? value : null;
    }

    /// <summary>将合法的 CSS 值整理为 WordPress style.shadow 保存值。</summary>
    public static string? Stored(string? value)
    {
        var css = Css(value);
        return css is not null && Preset().Match(css) is { Success: true } preset
            ? "var:preset|shadow|" + preset.Groups["slug"].Value : css;
    }

    [GeneratedRegex(@"\A(?:var:preset\|shadow\|(?<slug>[a-z0-9][a-z0-9-]*)|var\((?:--np-shadow-|--wp--preset--shadow--)(?<slug>[a-z0-9][a-z0-9-]*)\))\z")]
    private static partial Regex Preset();
}
