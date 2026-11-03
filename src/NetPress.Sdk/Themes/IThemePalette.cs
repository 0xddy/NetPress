namespace NetPress.Themes;

/// <summary>主题 theme.json 里的一个预设槽（颜色、字号、间距）。</summary>
/// <param name="Slug">槽名（class 与存储里用它，如 <c>primary</c>）。</param>
/// <param name="Name">显示名。</param>
/// <param name="Value">值（颜色值、字号、间距）。</param>
public sealed record ThemePreset(string Slug, string Name, string Value);

/// <summary>
/// 当前主题合并后（核心默认 → 父 → 子 → 变体 → 用户）的设计预设：编辑器的颜色、字号、间距控件按它出选项，
/// 区块的 supports 包装输出 <c>has-{slug}-color</c> 这类 class，主题样式表给这些 class 定义样式。
/// </summary>
public interface IThemePalette
{
    /// <summary>调色板。</summary>
    IReadOnlyList<ThemePreset> Colors { get; }

    /// <summary>主题声明的渐变，旧主题默认没有渐变预设。</summary>
    IReadOnlyList<ThemePreset> Gradients => [];

    /// <summary>字号。</summary>
    IReadOnlyList<ThemePreset> FontSizes { get; }

    /// <summary>字体；未实现此预设的主题服务返回空列表。</summary>
    IReadOnlyList<ThemePreset> FontFamilies => [];

    /// <summary>间距。</summary>
    IReadOnlyList<ThemePreset> Spacing { get; }

    /// <summary>按钮使用的宽度预设；既有主题服务沿用四档百分比。</summary>
    IReadOnlyList<ThemePreset> ButtonWidths => NetPress.Blocks.BlockButtonWidth.Defaults;

    /// <summary>当前主题是否启用分组置顶位置控件。未声明时关闭。</summary>
    bool SupportsStickyPosition => false;
}
