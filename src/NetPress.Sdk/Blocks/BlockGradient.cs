using System.Globalization;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>验证可由分隔符编辑器往返保存的 WordPress 渐变，供渲染和内容迁移共用。</summary>
public static partial class BlockGradient
{
    /// <summary>只接受带百分比色标的线性或径向渐变，不允许嵌套 CSS 变量或外部资源。</summary>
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
            if (!match.Success || !decimal.TryParse(match.Groups["position"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var position) || position < previous || position > 100)
                return false;
            previous = position;
        }
        return true;
    }

    [GeneratedRegex(@"\A(?:linear-gradient\(-?[0-9]{1,3}(?:\.[0-9]+)?deg, *|radial-gradient\((?:circle, *)?)(?<stops>[^\r\n]+)\)\z")]
    private static partial Regex Gradient();

    [GeneratedRegex(@", *(?![^()]*\))")]
    private static partial Regex StopSeparator();

    [GeneratedRegex(@"\A(?:#(?:[a-fA-F0-9]{3,4}|[a-fA-F0-9]{6}|[a-fA-F0-9]{8})|rgba?\( *[0-9]{1,3} *, *[0-9]{1,3} *, *[0-9]{1,3}(?: *, *(?:0?\.[0-9]+|[01](?:\.0+)?))? *\)) +(?<position>[0-9]{1,3}(?:\.[0-9]+)?)%\z")]
    private static partial Regex Stop();
}
