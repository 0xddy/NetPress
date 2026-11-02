using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>主题预设与自定义纯色共用的包装属性；预设优先，自定义颜色支持透明度。</summary>
internal static partial class BlockColors
{
    internal static string? Build(BlockSupports supports, JsonElement attrs, List<string> classes, bool separator = false)
    {
        var declarations = new List<string>();
        Add(supports.BackgroundColor, "backgroundColor", "customBackgroundColor", "has-background", "background-color");
        Add(supports.TextColor, "textColor", "customTextColor", "has-text-color", "color");
        if (separator && Text(attrs, "gradient") is { } gradient && Slug().IsMatch(gradient))
        {
            classes.Add($"has-{gradient}-gradient-background");
            if (!classes.Contains("has-background"))
                classes.Add("has-background");
        }
        else if (separator && BlockGradient.IsValid(Text(attrs, "customGradient")) && !classes.Contains("has-background"))
        {
            // WordPress 的分隔符把自定义渐变保存在属性中，元素只输出背景标记。
            classes.Add("has-background");
        }
        return declarations.Count == 0 ? null : string.Join(';', declarations);

        void Add(bool supported, string presetName, string customName, string marker, string property)
        {
            if (!supported)
            {
                return;
            }

            if (Text(attrs, presetName) is { } preset && Slug().IsMatch(preset))
            {
                classes.Add(marker);
                if (!separator || property != "background-color" ||
                    !((Text(attrs, "gradient") is { } gradient && Slug().IsMatch(gradient)) || BlockGradient.IsValid(Text(attrs, "customGradient"))))
                {
                    classes.Add($"has-{preset}-{property}");
                }
                if (separator && property == "background-color")
                {
                    classes.Add("has-text-color");
                    classes.Add($"has-{preset}-color");
                }
            }
            else if (Text(attrs, customName) is { } custom && Hex().IsMatch(custom))
            {
                classes.Add(marker);
                declarations.Add(property + ":" + custom);
                if (separator && property == "background-color")
                {
                    classes.Add("has-text-color");
                    declarations.Add("color:" + custom);
                }
            }
        }
    }

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex Hex();
}
