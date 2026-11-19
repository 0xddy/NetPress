using System.Drawing;
using System.Globalization;

namespace NetPress.Blocks;

/// <summary>图片双色过滤器共用的颜色解析；主题、渲染与 WordPress 导入导出接受相同的值。</summary>
public static class BlockDuotone
{
    /// <summary>从 CSS 颜色读取 sRGB 与透明通道，不接受外部资源或样式表达式。</summary>
    /// <param name="input">十六进制颜色、RGB、HSL 或标准颜色名。</param>
    /// <param name="color">成功时的颜色。</param>
    /// <returns>能否解析为有限范围内的颜色。</returns>
    public static bool TryColor(string? input, out Color color)
    {
        color = default;
        if (input is null || input.Length is 0 or > 100)
            return false;
        var value = input.Trim().ToLowerInvariant();
        if (value.StartsWith('#'))
        {
            var hex = value[1..];
            if (hex.Length is 3 or 4)
                hex = string.Concat(hex.Select(static digit => new string(digit, 2)));
            if (hex.Length == 6)
                hex += "ff";
            if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgba))
                return false;
            color = Color.FromArgb((byte)rgba, (byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
            return true;
        }

        var start = value.IndexOf('(');
        if (start < 0)
        {
            color = value == "transparent" ? Color.FromArgb(0, 0, 0, 0) : Color.FromName(value.Replace("grey", "gray", StringComparison.Ordinal));
            return value == "transparent" || (color.IsKnownColor && !color.IsSystemColor);
        }

        var function = value[..start];
        if (!value.EndsWith(')') || function is not ("rgb" or "rgba" or "hsl" or "hsla"))
            return false;
        var body = value[(start + 1)..^1];
        var parts = body.Contains(',') ? body.Split(',', StringSplitOptions.TrimEntries) : SpaceSeparated(body);
        if (parts.Length is not (3 or 4))
            return false;
        var alpha = 1d;
        if (parts.Length == 4 && !Channel(parts[3], 1, out alpha))
            return false;
        double r, g, b;
        if (function is "hsl" or "hsla")
        {
            var angle = parts[0].EndsWith("deg", StringComparison.Ordinal) ? parts[0][..^3] : parts[0];
            if (!Number(angle, out var degrees) || !parts[1].EndsWith('%') || !parts[2].EndsWith('%') ||
                !Channel(parts[1], 1, out var saturation) || !Channel(parts[2], 1, out var lightness))
            {
                return false;
            }
            var h = (degrees % 360 + 360) % 360 / 30;
            var a = saturation * Math.Min(lightness, 1 - lightness);
            double Component(int offset) => lightness - a * Math.Clamp(Math.Min((offset + h) % 12 - 3, 9 - (offset + h) % 12), -1, 1);
            r = Component(0);
            g = Component(8);
            b = Component(4);
        }
        else if (!Channel(parts[0], 255, out r) || !Channel(parts[1], 255, out g) || !Channel(parts[2], 255, out b))
        {
            return false;
        }
        color = Color.FromArgb(ToByte(alpha), ToByte(r), ToByte(g), ToByte(b));
        return true;
    }

    private static string[] SpaceSeparated(string body)
    {
        var split = body.Split('/', StringSplitOptions.TrimEntries);
        var channels = split[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (split.Length > 2 || channels.Length != 3)
            return [];
        return split.Length == 2 ? [.. channels, split[1]] : channels;
    }

    private static bool Number(string text, out double n) =>
        double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n) && double.IsFinite(n);

    private static bool Channel(string part, int scale, out double channel)
    {
        var percent = part.EndsWith('%');
        var valid = Number(percent ? part[..^1] : part, out var n);
        channel = n / (percent ? 100 : scale);
        return valid && channel is >= 0 and <= 1;
    }

    private static int ToByte(double ratio) => (int)Math.Round(ratio * 255, MidpointRounding.AwayFromZero);
}
