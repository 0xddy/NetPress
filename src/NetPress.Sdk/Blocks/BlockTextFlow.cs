using System.Globalization;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>文本流属性共用的安全校验，供区块渲染与公开迁移使用。</summary>
public static partial class BlockTextFlow
{
    /// <summary>合法的首行缩进长度；原生控件提供非负值，导入仍保留安全的负缩进。</summary>
    /// <param name="value">CSS 长度。</param>
    /// <returns>是否只含支持的数值与单位。</returns>
    public static bool IsIndent(string? value) => value is not null && Indent().IsMatch(value);

    /// <summary>读取文本分栏数；界面提供一至六栏，旧内容的其他正整数仍能呈现。</summary>
    /// <param name="value">分栏数。</param>
    /// <returns>正整数；无效值为空。</returns>
    public static int? ParseColumns(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null;

    /// <summary>校验横排与两个竖排方向。</summary>
    /// <param name="value">书写方向。</param>
    /// <returns>是否为支持的方向。</returns>
    public static bool IsWritingMode(string? value) => value is "horizontal-tb" or "vertical-rl" or "vertical-lr";

    [GeneratedRegex(@"\A(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|ch|%|vw|vh))\z")]
    private static partial Regex Indent();
}
