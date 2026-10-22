using System.Globalization;
using System.Text.Json;

namespace NetPress.Contents;

/// <summary>读字段值的扩展：<c>Content.Fields</c> / <c>ContentDraft.Fields</c> 里的 <see cref="JsonElement"/> 按常用类型取出，缺失或类型不对返回 <see langword="null"/>。</summary>
public static class ContentFieldExtensions
{
    /// <summary>字符串字段。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或不是字符串为 <see langword="null"/>。</returns>
    public static string? GetText(this IReadOnlyDictionary<string, JsonElement> fields, string name)
        => Find(fields, name) is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;

    /// <summary>整数字段（数字或数字字符串）。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或不是整数为 <see langword="null"/>。</returns>
    public static long? GetInteger(this IReadOnlyDictionary<string, JsonElement> fields, string name) => Find(fields, name) switch
    {
        { ValueKind: JsonValueKind.Number } element when element.TryGetInt64(out var value) => value,
        { ValueKind: JsonValueKind.String } element when long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };

    /// <summary>小数字段（数字或数字字符串）。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或不是数字为 <see langword="null"/>。</returns>
    public static decimal? GetNumber(this IReadOnlyDictionary<string, JsonElement> fields, string name) => Find(fields, name) switch
    {
        { ValueKind: JsonValueKind.Number } element when element.TryGetDecimal(out var value) => value,
        { ValueKind: JsonValueKind.String } element when decimal.TryParse(element.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };

    /// <summary>布尔字段（<see langword="true"/> / <see langword="false"/> 或 "true" / "false"）。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或不是布尔为 <see langword="null"/>。</returns>
    public static bool? GetBoolean(this IReadOnlyDictionary<string, JsonElement> fields, string name) => Find(fields, name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.String } element when bool.TryParse(element.GetString(), out var value) => value,
        _ => null,
    };

    /// <summary>日期时间字段（ISO 8601 字符串）。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或不是日期为 <see langword="null"/>。</returns>
    public static DateTimeOffset? GetDateTime(this IReadOnlyDictionary<string, JsonElement> fields, string name)
        => Find(fields, name) is { ValueKind: JsonValueKind.String } element && DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value : null;

    /// <summary>字符串数组字段（多选、多关联）。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或不是数组为空列表。</returns>
    public static IReadOnlyList<string> GetStrings(this IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        if (Find(fields, name) is not { ValueKind: JsonValueKind.Array } element)
        {
            return [];
        }

        var values = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
            {
                values.Add(text);
            }
            else if (item.ValueKind == JsonValueKind.Number)
            {
                values.Add(item.GetRawText());
            }
        }

        return values;
    }

    private static JsonElement? Find(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(name);
        return fields.TryGetValue(name, out var element) && element.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? element : null;
    }
}
