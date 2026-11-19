using System.Collections.Frozen;

namespace NetPress.Themes;

/// <summary>主题 theme.json 里的一个预设槽（颜色、字号、间距）。</summary>
/// <param name="Slug">槽名（class 与存储里用它，如 <c>primary</c>）。</param>
/// <param name="Name">显示名。</param>
/// <param name="Value">值（颜色值、字号、间距）。</param>
public sealed record ThemePreset(string Slug, string Name, string Value);

/// <summary>主题声明的双色过滤器，在阴影与高亮之间按亮度着色。</summary>
/// <param name="Slug">主题预设名。</param>
/// <param name="Name">界面显示名。</param>
/// <param name="Shadow">阴影颜色。</param>
/// <param name="Highlight">高亮颜色。</param>
public sealed record ThemeDuotonePreset(string Slug, string Name, string Shadow, string Highlight);

/// <summary>设计色板的分组预设，供主题样式预览使用。</summary>
/// <param name="ThemeColors">当前主题的颜色，包含变体和主题色槽调整。</param>
/// <param name="ThemeGradients">当前主题的渐变。</param>
/// <param name="CustomColors">作者新增的颜色。</param>
/// <param name="CustomGradients">作者新增的渐变。</param>
/// <param name="ThemeDuotones">当前主题声明的全局双色。</param>
/// <param name="DefaultColors">明确启用的核心默认颜色。</param>
/// <param name="DefaultGradients">明确启用的核心默认渐变。</param>
public sealed record ThemePaletteOrigins(
    IReadOnlyList<ThemePreset> ThemeColors,
    IReadOnlyList<ThemePreset> ThemeGradients,
    IReadOnlyList<ThemePreset> CustomColors,
    IReadOnlyList<ThemePreset> CustomGradients,
    IReadOnlyList<ThemeDuotonePreset> ThemeDuotones,
    IReadOnlyList<ThemePreset> DefaultColors,
    IReadOnlyList<ThemePreset> DefaultGradients);

/// <summary>作者字号的流体缩放范围，按 CSS 像素描述。</summary>
public sealed class ThemeFluidTypography
{
    /// <summary>最窄视口。</summary>
    public double MinViewport { get; set; }

    /// <summary>最宽视口。</summary>
    public double MaxViewport { get; set; }

    /// <summary>参与流体计算的字号下限。</summary>
    public double MinFontSize { get; set; }
}

/// <summary>
/// 当前主题合并后（核心默认 → 父 → 子 → 变体 → 用户）的设计预设：编辑器的颜色、字号、间距控件按它出选项，
/// 区块的 supports 包装输出 <c>has-{slug}-color</c> 这类 class，主题样式表给这些 class 定义样式。
/// </summary>
public interface IThemePalette
{
    private static readonly IReadOnlyDictionary<string, string> DefaultViewportBreakpoints =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["mobile"] = "480px", ["tablet"] = "782px" }
            .ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>主题的响应式样式上界。键为 mobile 和 tablet，省略的设备不可用。</summary>
    IReadOnlyDictionary<string, string> ViewportBreakpoints => DefaultViewportBreakpoints;

    /// <summary>调色板。</summary>
    IReadOnlyList<ThemePreset> Colors { get; }

    /// <summary>模板预览使用的全局背景色和文字色，值已经从主题预设解析为 CSS。</summary>
    (string? Background, string? Text) GlobalColors => (null, null);

    /// <summary>主题声明的渐变，旧主题默认没有渐变预设。</summary>
    IReadOnlyList<ThemePreset> Gradients => [];

    /// <summary>当前请求中按来源分组的颜色、渐变和主题双色。</summary>
    ThemePaletteOrigins Origins => new(Colors, Gradients, [], [], Duotones, [], []);

    /// <summary>主题允许选择的阴影，旧主题服务使用核心默认预设。</summary>
    IReadOnlyList<ThemePreset> Shadows => NetPress.Blocks.BlockShadow.Defaults;

    /// <summary>主题允许选择的双色过滤器。</summary>
    IReadOnlyList<ThemeDuotonePreset> Duotones => [];

    /// <summary>按区块类型或「区块类型/变体」索引的全局双色过滤器，空值表示显式关闭。</summary>
    IReadOnlyDictionary<string, ThemeDuotonePreset?> BlockDuotones => FrozenDictionary<string, ThemeDuotonePreset?>.Empty;

    /// <summary>是否允许为图片自定义阴影与高亮。</summary>
    bool SupportsCustomDuotone => true;

    /// <summary>字号。</summary>
    IReadOnlyList<ThemePreset> FontSizes { get; }

    /// <summary>当前主题启用的作者流体字号范围；缺省保留固定字号。</summary>
    ThemeFluidTypography? FluidTypography => null;

    /// <summary>把作者字号解析为渲染用的 CSS 值。</summary>
    /// <param name="size">经区块验证的字号。</param>
    /// <returns>可输出的字号声明值。</returns>
    string ResolveCustomFontSize(string size) => size;

    /// <summary>字体；未实现此预设的主题服务返回空列表。</summary>
    IReadOnlyList<ThemePreset> FontFamilies => [];

    /// <summary>间距。</summary>
    IReadOnlyList<ThemePreset> Spacing { get; }

    /// <summary>主题允许的尺寸单位；未声明为 null，显式空列表不等于采用默认单位。</summary>
    IReadOnlyList<string>? SpacingUnits => null;

    /// <summary>按钮使用的宽度预设；既有主题服务沿用四档百分比。</summary>
    IReadOnlyList<ThemePreset> ButtonWidths => NetPress.Blocks.BlockButtonWidth.Defaults;

    /// <summary>当前主题是否启用分组置顶位置控件。未声明时关闭。</summary>
    bool SupportsStickyPosition => false;

    /// <summary>独立图片默认是否在访客页提供放大查看。</summary>
    bool ImageLightboxEnabled => false;

    /// <summary>覆盖全局图片放大设置的区块变体。</summary>
    IReadOnlyDictionary<string, bool> ImageLightboxVariants => FrozenDictionary<string, bool>.Empty;

    /// <summary>是否允许作者为单张图片覆盖放大设置。</summary>
    bool CanEditImageLightbox => true;
}
