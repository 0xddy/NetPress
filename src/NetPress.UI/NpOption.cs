namespace NetPress.UI;

/// <summary>
/// 一个选项：原生下拉（<c>NpSelect</c>）与单选组（<c>NpRadioGroup</c>）共用。
/// 选项文字里不放图标；禁用项把原因写进文字的括号里（规范 C10）。
/// </summary>
/// <param name="Value">提交的值（原生 <c>value</c>）。</param>
/// <param name="Label">显示的文字。</param>
/// <param name="Disabled">禁用。</param>
/// <param name="Group">分组名：原生下拉里生成 <c>optgroup</c>，相邻的同名选项归到一组；<see langword="null"/> 不分组。</param>
public sealed record NpOption(string Value, string Label, bool Disabled = false, string? Group = null)
{
    /// <summary>一句说明，讲选了会怎样；只有卡片式单选显示（<c>np-choice-card__desc</c>），原生下拉忽略。</summary>
    public string? Description { get; init; }

    /// <summary>文字的语言（原生 <c>lang</c>），如语言下拉里每项用自己的本地名时；<see langword="null"/> 跟随页面。</summary>
    public string? Lang { get; init; }
}
