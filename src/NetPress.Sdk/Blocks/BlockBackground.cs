using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>区块背景图的媒体描述、尺寸、位置和重复方式。源码保留媒体信息，CSS 仅使用校验过的值。</summary>
public static partial class BlockBackground
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly (string Key, string Property)[] Fields = [
        ("backgroundImage", "background-image"), ("backgroundSize", "background-size"),
        ("backgroundPosition", "background-position"), ("backgroundRepeat", "background-repeat"),
        ("backgroundAttachment", "background-attachment"),
    ];

    /// <summary>读取区块或主题字段。图片返回带 URL 和媒体标识的 JSON，其他字段返回有效的 CSS 值。</summary>
    public static string? Read(string name, JsonElement value)
    {
        if (name == "backgroundImage")
            return Image(value)?.ToJsonString(JsonOptions);
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 64 } text)
            return null;
        return name switch
        {
            "backgroundSize" when text is "cover" or "contain" or "auto" || Size().IsMatch(text) => text,
            "backgroundPosition" when IsPosition(text) => text,
            "backgroundRepeat" when text is "repeat" or "no-repeat" => text,
            "backgroundAttachment" when text is "fixed" or "scroll" => text,
            _ => null,
        };
    }

    /// <summary>将字段投影为单条声明的值，图片只输出 URL，不暴露媒体标题。</summary>
    public static string? CssValue(string name, JsonElement value)
    {
        if (name != "backgroundImage")
        {
            var css = Read(name, value);
            return name == "backgroundSize" && css is not null && Size().IsMatch(css) ? css + " auto" : css;
        }
        return Image(value)?["url"]?.GetValue<string>() is { } url ? "url(\"" + url + "\")" : null;
    }

    /// <summary>生成根节点局部背景声明。</summary>
    public static string? Declarations(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object)
            return null;
        var declarations = new List<string>();
        foreach (var (key, property) in Fields)
        {
            if (attrs.TryGetProperty(key, out var value) && CssValue(key, value) is { } css)
                declarations.Add(property + ":" + css);
        }
        return declarations.Count == 0 ? null : string.Join(';', declarations);
    }

    private static JsonObject? Image(JsonElement raw)
    {
        if (raw.ValueKind == JsonValueKind.String && raw.GetString() is { Length: > 0 and <= 8192 } json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                return ImageObject(document.RootElement);
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return ImageObject(raw);
    }

    private static JsonObject? ImageObject(JsonElement image)
    {
        if (image.ValueKind != JsonValueKind.Object || Text(image, "url") is not { Length: > 0 and <= 4096 } url ||
            url != url.Trim() || url.Any(char.IsControl) || url.IndexOfAny(['\\', '"', '<', '>']) >= 0)
        {
            return null;
        }
        if (url[0] == '/')
        {
            if (url.StartsWith("//", StringComparison.Ordinal))
                return null;
        }
        else if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
        {
            return null;
        }
        var result = new JsonObject { ["url"] = url };
        if (image.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number) && number is > 0 and <= 9007199254740991)
            result["id"] = number;
        if (Text(image, "source") is { } source && Source().IsMatch(source))
            result["source"] = source;
        if (Text(image, "title") is { Length: <= 1024 } title)
            result["title"] = title;
        return result;
    }

    private static string? Text(JsonElement value, string key) =>
        value.TryGetProperty(key, out var child) && child.ValueKind == JsonValueKind.String ? child.GetString() : null;

    private static bool IsPosition(string value)
    {
        var parts = value.Split(' ');
        if (parts.Length != 2)
            return false;
        if (parts[0] is "left" or "center" or "right" && parts[1] is "top" or "center" or "bottom")
            return true;
        return parts.All(static part => part == "0" || Percent().IsMatch(part) && decimal.TryParse(part.AsSpan(0, part.Length - 1),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number is >= 0 and <= 100);
    }

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|%|em|rem|vw|vh))\z")]
    private static partial Regex Size();

    [GeneratedRegex(@"\A(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)%\z")]
    private static partial Regex Percent();

    [GeneratedRegex(@"\A[a-z][a-z0-9-]{0,31}\z")]
    private static partial Regex Source();
}
