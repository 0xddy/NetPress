namespace NetPress.UI;

/// <summary>侧栏的一段：分组标题（可无）与一级项。</summary>
/// <param name="Label">分组标题；<see langword="null"/> 不显示标题。</param>
/// <param name="Items">一级项。</param>
public sealed record NpMenuSection(string? Label, IReadOnlyList<NpMenuItem> Items);

/// <summary>侧栏的一项（一级或二级）。</summary>
/// <param name="Id">ID（作 DOM id 与数据属性）。</param>
/// <param name="Label">显示名。</param>
/// <param name="Url">地址。</param>
/// <param name="Icon">图标名；二级项不显示。</param>
/// <param name="Badge">角标数字；<see langword="null"/> 或 0 不显示。</param>
/// <param name="BadgeAlert">角标是否「需要处理」的红色。</param>
/// <param name="Children">二级项。</param>
/// <param name="IsCurrent">是否当前页（二级项）或当前页所在的一级项。</param>
/// <param name="Hint">来源提示（如「插件」），显示成虚线框小标；<see langword="null"/> 不显示。</param>
public sealed record NpMenuItem(
    string Id,
    string Label,
    string Url,
    string? Icon = null,
    int? Badge = null,
    bool BadgeAlert = false,
    IReadOnlyList<NpMenuItem>? Children = null,
    bool IsCurrent = false,
    string? Hint = null);
