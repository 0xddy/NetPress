using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>图片显示尺寸的安全投影；旧数字与 WordPress 的 px/auto 写法共享同一渲染路径。</summary>
internal static partial class ImageDimensions
{
    internal const string LengthPattern = @"\A(?:auto|(?:\d+(?:\.\d+)?|\.\d+)px)\z";
    internal const string RatioPattern = @"\A(?:\d+(?:\.\d+)?|\.\d+)(?:/(?:\d+(?:\.\d+)?|\.\d+))?\z";

    internal static string? Length(JsonElement? value)
    {
        if (value is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out var n) && double.IsFinite(n) && n >= 0)
            return n.ToString("0.################", CultureInfo.InvariantCulture) + "px";
        if (value is not { ValueKind: JsonValueKind.String } text || text.GetString() is not { Length: <= 64 } css || !LengthRegex().IsMatch(css))
            return null;
        return css == "auto" || double.TryParse(css.AsSpan(0, css.Length - 2), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var pixels) && double.IsFinite(pixels) ? css : null;
    }

    internal static int? Pixels(JsonElement? value)
    {
        var css = Length(value);
        return css is not null && css != "auto" && int.TryParse(css.AsSpan(0, css.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) ? pixels : null;
    }

    internal static string? Ratio(string? value)
    {
        if (value is not { Length: > 0 and <= 64 } || !RatioRegex().IsMatch(value))
            return null;
        var parts = value.Split('/');
        return parts.All(static part => double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0) ? value : null;
    }

    internal static string? Position(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } point || !TryCoordinate(point, "x", out var x) || !TryCoordinate(point, "y", out var y))
            return null;
        return (x * 100).ToString("0.####", CultureInfo.InvariantCulture) + "% " + (y * 100).ToString("0.####", CultureInfo.InvariantCulture) + "%";
    }

    private static bool TryCoordinate(JsonElement point, string name, out double coordinate)
    {
        coordinate = 0;
        return point.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out coordinate) && double.IsFinite(coordinate) && coordinate is >= 0 and <= 1;
    }

    [GeneratedRegex(LengthPattern)]
    private static partial Regex LengthRegex();
    [GeneratedRegex(RatioPattern)]
    private static partial Regex RatioRegex();
}
