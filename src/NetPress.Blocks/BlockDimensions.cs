using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>支持声明决定最小尺寸是否生效；未支持或无效的属性仍由正文原样保存。</summary>
internal static partial class BlockDimensions
{
    internal static string? Build(BlockSupports supports, JsonElement attrs)
    {
        var declarations = new List<string>();
        Add(supports.MinHeight, "minHeight", "min-height");
        Add(supports.MinWidth, "minWidth", "min-width");
        return declarations.Count == 0 ? null : string.Join(';', declarations);

        void Add(bool supported, string name, string property)
        {
            if (supported && attrs.ValueKind == JsonValueKind.Object
                && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { } length && Length().IsMatch(length))
            {
                declarations.Add(property + ":" + length);
            }
        }
    }

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();
}
