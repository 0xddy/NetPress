using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>主题预设与自定义纯色共用的包装属性；预设优先，自定义颜色支持透明度。</summary>
internal static partial class BlockColors
{
    internal static string? Build(BlockDefinition definition, JsonElement attrs, List<string> classes, bool inlinePresets = false)
    {
        var supports = definition.Supports;
        var separator = definition.Name == "core/separator" && supports.BackgroundColor;
        var supportsGradient = supports.Gradients || supports.BackgroundColor && definition.Attribute("customGradient") is not null;
        var presetGradient = supportsGradient && Text(attrs, "gradient") is { } preset && Slug().IsMatch(preset) ? preset : null;
        var rawGradient = supportsGradient && presetGradient is null && BlockGradient.IsValid(Text(attrs, "customGradient")) ? Text(attrs, "customGradient") : null;
        var declarations = new List<string>();
        Add(supports.BackgroundColor, "backgroundColor", "customBackgroundColor", "has-background", "background-color");
        Add(supports.TextColor, "textColor", "customTextColor", "has-text-color", "color");
        if (presetGradient is not null || rawGradient is not null)
        {
            var property = inlinePresets && definition.Name is ("core/table" or "core/post-title" or "core/post-excerpt" or "core/read-more"
                or "core/post-author" or "core/post-author-name" or "core/post-author-biography" or "core/post-terms")
                ? "background" : "background-image";
            if (presetGradient is not null && inlinePresets && !separator)
                declarations.Add($"{property}:var(--wp--preset--gradient--{presetGradient})");
            else if (presetGradient is not null)
                classes.Add($"has-{presetGradient}-gradient-background");
            else if (!separator)
                declarations.Add(property + ":" + rawGradient);
            if (!classes.Contains("has-background"))
                classes.Add("has-background");
        }
        else if (inlinePresets && declarations.Any(static declaration => declaration.StartsWith("background-color:", StringComparison.Ordinal)))
        {
            declarations.Add("background-image:none");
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
                // “text” 与通用 has-text-color 标记同名，作者选中它时直接绑定令牌。
                if (inlinePresets || property == "color" && preset == "text")
                    declarations.Add(property + ":var(--np-color-" + preset + ")");
                if (separator && property == "background-color" && (inlinePresets || preset == "text"))
                    declarations.Add("color:var(--np-color-" + preset + ")");
                classes.Add(marker);
                if (property != "background-color" || rawGradient is null && !(separator && presetGradient is not null))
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
