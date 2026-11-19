using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>迁移保留的未知 WordPress 插件块外壳，片段按保存的子块顺序分隔。</summary>
internal static partial class WordPressFallback
{
    internal const string Attribute = "_netpressWpMarkup";

    internal static bool IsPluginType(string type) => !type.StartsWith("core/", StringComparison.Ordinal) && BlockName().IsMatch(type);

    internal static string[]? Parts(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs || !attrs.TryGetProperty(Attribute, out var parts) ||
            parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() != block.Children.Count + 1)
        {
            return null;
        }

        var result = new string[parts.GetArrayLength()];
        var index = 0;
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.String)
                return null;
            result[index++] = part.GetString()!;
        }
        return result;
    }

    internal static string Compose(string[]? parts, IReadOnlyList<string> children, IRichTextSanitizer? sanitizer)
    {
        if (parts is null || sanitizer is null)
            return string.Concat(children);
        if (children.Count == 0)
            return sanitizer.SanitizeBlock(parts[0]);

        // 先清洗未知块的外壳。已知子块的渲染或导出由各自的管线负责。
        var prefix = Guid.NewGuid().ToString("N");
        var markers = new string[children.Count];
        var source = new StringBuilder(parts[0]);
        for (var i = 0; i < children.Count; i++)
        {
            markers[i] = $"<span class=\"np-wp-{prefix}-{i}\"></span>";
            source.Append(markers[i]).Append(parts[i + 1]);
        }

        var safe = sanitizer.SanitizeBlock(source.ToString());
        var rendered = new StringBuilder(safe.Length);
        var cursor = 0;
        for (var i = 0; i < markers.Length; i++)
        {
            var marker = markers[i];
            var next = safe.IndexOf(marker, cursor, StringComparison.Ordinal);
            if (next < 0)
            {
                // 非法 HTML 可能吞掉或重排占位，仍保留全部已知子内容。
                foreach (var remaining in markers)
                    safe = safe.Replace(remaining, "", StringComparison.Ordinal);
                return safe + string.Concat(children);
            }
            rendered.Append(safe, cursor, next - cursor).Append(children[i]);
            cursor = next + marker.Length;
        }
        return rendered.Append(safe, cursor, safe.Length - cursor).ToString();
    }

    [GeneratedRegex(@"\A[a-z][a-z0-9_-]*/[a-z][a-z0-9_-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex BlockName();
}
