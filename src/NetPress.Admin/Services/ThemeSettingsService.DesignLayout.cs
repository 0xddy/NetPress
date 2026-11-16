using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Admin.Services;

public sealed partial class ThemeSettingsService
{
    internal const string LayoutPatchField = "styleLayoutPatch";

    private static readonly string[] LayoutPadding = ["top", "right", "bottom", "left"];

    private static bool ApplyLayout(JsonObject root, Dictionary<string, string> changes)
    {
        if (changes.Count > 7)
            return false;

        foreach (var (key, value) in changes)
        {
            if (value is null || value.Length > 128 || value.Length > 0 &&
                (BlockCss.Length(value) is not { } length || length == "auto" || length.StartsWith('-')))
            {
                return false;
            }
            if (key is "contentSize" or "wideSize")
            {
                var settings = GetSection(root, "settings");
                SetProperty(settings, "layout", key, value.Length == 0 ? null : value);
                if (settings.Count == 0)
                    root.Remove("settings");
            }
            else if (key == "blockGap")
            {
                SetLayoutSpacing(root, "blockGap", value);
            }
            else if (key.StartsWith("padding.", StringComparison.Ordinal) &&
                LayoutPadding.Contains(key[8..], StringComparer.Ordinal))
            {
                SetLayoutPadding(root, key[8..], value);
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    private static void SetLayoutSpacing(JsonObject root, string name, string value)
    {
        var styles = GetSection(root, "styles");
        SetProperty(styles, "spacing", name, value.Length == 0 ? null : value);
        if (styles.Count == 0)
            root.Remove("styles");
    }

    private static void SetLayoutPadding(JsonObject root, string side, string value)
    {
        var styles = GetSection(root, "styles");
        var spacing = GetSection(styles, "spacing");
        var padding = spacing["padding"];
        // 旧站可能使用单一长度作为四边默认值。只改一边时保留另外三边。
        if (padding is JsonValue shorthand && shorthand.TryGetValue<string>(out var previous) && BlockCss.Length(previous) is not null)
        {
            var sides = new JsonObject();
            foreach (var edge in LayoutPadding)
                sides[edge] = previous;
            spacing["padding"] = sides;
        }
        SetProperty(spacing, "padding", side, value.Length == 0 ? null : value);
        if (spacing.Count == 0)
            styles.Remove("spacing");
        if (styles.Count == 0)
            root.Remove("styles");
    }
}
