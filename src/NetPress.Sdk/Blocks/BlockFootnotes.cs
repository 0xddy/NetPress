using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Blocks;

/// <summary>文章脚注的引用标记与有序注释数据，兼容 WordPress 的 UUID 和脚注元数据。</summary>
public static class BlockFootnotes
{
    /// <summary>返回规范的脚注锚点。</summary>
    public static string? Id(string? id) => Guid.TryParseExact(id, "D", out var value) && value != Guid.Empty ? value.ToString("D") : null;

    /// <summary>生成链接到文末注释的行内编号。</summary>
    public static string? Reference(string? id, int number) => Id(id) is { } anchor && number > 0
        ? $"<sup data-fn=\"{anchor}\" class=\"fn\"><a href=\"#{anchor}\" id=\"{anchor}-link\">{number.ToString(CultureInfo.InvariantCulture)}</a></sup>" : null;

    /// <summary>按原顺序保留有效的注释，重复 ID 采用第一项；已有空注释可继续编辑。</summary>
    public static JsonArray Notes(JsonElement values, Func<string, string>? sanitize = null)
    {
        var result = new JsonArray();
        if (values.ValueKind != JsonValueKind.Array)
            return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("id", out var raw) || raw.ValueKind != JsonValueKind.String ||
                Id(raw.GetString()) is not { } id || !seen.Add(id))
            {
                continue;
            }
            var content = value.TryGetProperty("content", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString()! : "";
            result.Add(new JsonObject { ["id"] = id, ["content"] = sanitize?.Invoke(content) ?? content });
        }
        return result;
    }
}
