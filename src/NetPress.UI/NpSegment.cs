namespace NetPress.UI;

/// <summary>分段按钮（规范 C5，<c>np-seg</c>）的一项。</summary>
/// <param name="Value">值：提交给 <c>name</c>，也用来判断当前项。</param>
/// <param name="Label">文字；只显示图标时（<see cref="NpSegmented.IconOnly"/>）它仍然要给，放在 <c>np-sr</c> 里给读屏。</param>
/// <param name="Icon">图标名（规范图标集里的名字）。</param>
public sealed record NpSegment(string Value, string Label, string? Icon = null);
