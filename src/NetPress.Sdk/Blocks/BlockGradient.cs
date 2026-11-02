using System.Globalization;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>验证可由区块编辑器往返保存的 WordPress 渐变，供渲染和内容迁移共用。</summary>
public static partial class BlockGradient
{
    /// <summary>接受线性和径向渐变。省略的百分比按相邻色标均分，未指定线性方向时使用 CSS 默认方向。</summary>
    public static bool IsValid(string? value)
    {
        if (value is null || value.Length > 4096)
            return false;
        var gradient = Gradient().Match(value);
        if (!gradient.Success)
            return false;
        var stops = StopSeparator().Split(gradient.Groups["stops"].Value);
        if (stops.Length is < 2 or > 32)
            return false;
        var previous = 0m;
        foreach (var stop in stops)
        {
            var match = Stop().Match(stop);
            if (!match.Success)
                return false;
            if (!match.Groups["position"].Success)
                continue;
            if (!decimal.TryParse(match.Groups["position"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var position) || position < previous || position > 100)
                return false;
            previous = position;
        }
        return true;
    }

    [GeneratedRegex(@"\A(?:linear-gradient\((?:-?[0-9]{1,3}(?:\.[0-9]+)?deg, *)?|radial-gradient\((?:circle, *)?)(?<stops>[^\r\n]+)\)\z")]
    private static partial Regex Gradient();

    [GeneratedRegex(@", *(?![^()]*\))")]
    private static partial Regex StopSeparator();

    [GeneratedRegex(@"\A(?:#(?:[a-fA-F0-9]{3,4}|[a-fA-F0-9]{6}|[a-fA-F0-9]{8})|rgba?\( *[0-9]{1,3} *, *[0-9]{1,3} *, *[0-9]{1,3}(?: *, *(?:0?\.[0-9]+|[01](?:\.0+)?))? *\))(?: +(?<position>[0-9]{1,3}(?:\.[0-9]+)?)%)?\z")]
    private static partial Regex Stop();
}
