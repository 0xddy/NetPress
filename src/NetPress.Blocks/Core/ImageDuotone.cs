using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>按 sRGB 亮度插值阴影与高亮，最后恢复原图透明度。</summary>
internal static class ImageDuotone
{
    internal static string? AppendDefinition(StringBuilder html, Block block, IServiceProvider services)
    {
        var palette = services.GetService<IThemePalette>();
        string? shadow = null;
        string? highlight = null;
        if (block.GetString("duotonePreset") is { Length: > 0 } slug)
        {
            var preset = slug == "unset" ? null : palette?.Duotones.FirstOrDefault(item => item.Slug == slug);
            shadow = preset?.Shadow;
            highlight = preset?.Highlight;
        }
        else if (block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
            attrs.TryGetProperty("duotone", out var pair) && pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2 &&
            pair[0].ValueKind == JsonValueKind.String && pair[1].ValueKind == JsonValueKind.String)
        {
            shadow = pair[0].GetString();
            highlight = pair[1].GetString();
        }

        else if (Global(block, palette) is { } global)
        {
            shadow = global.Shadow;
            highlight = global.Highlight;
        }

        if (!BlockDuotone.TryColor(shadow, out var dark) || !BlockDuotone.TryColor(highlight, out var light))
            return null;

        var id = "np-duotone-" + Guid.NewGuid().ToString("N");
        html.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" aria-hidden=\"true\" focusable=\"false\" width=\"0\" height=\"0\" style=\"position:absolute\"><defs><filter id=\"")
            .Append(id).Append("\"><feColorMatrix color-interpolation-filters=\"sRGB\" type=\"matrix\" values=\".299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0\"/>")
            .Append("<feComponentTransfer color-interpolation-filters=\"sRGB\">");
        Channel('R', dark.R, light.R);
        Channel('G', dark.G, light.G);
        Channel('B', dark.B, light.B);
        Channel('A', dark.A, light.A);
        html.Append("</feComponentTransfer><feComposite in2=\"SourceGraphic\" operator=\"in\"/></filter></defs></svg>");
        return id;

        void Channel(char channel, byte from, byte to) =>
            html.Append("<feFunc").Append(channel).Append(" type=\"table\" tableValues=\"")
                .Append((from / 255d).ToString("G", CultureInfo.InvariantCulture)).Append(' ')
                .Append((to / 255d).ToString("G", CultureInfo.InvariantCulture)).Append("\"/>");
    }

    private static ThemeDuotonePreset? Global(Block block, IThemePalette? palette)
    {
        var filters = palette?.BlockDuotones;
        if (filters is not { Count: > 0 })
            return null;
        foreach (var variant in Variants(block))
        {
            if (filters.TryGetValue(block.Type + "/" + variant, out var preset))
                return preset;
        }
        return filters.GetValueOrDefault(block.Type);
    }

    internal static IEnumerable<string> Variants(Block block)
    {
        const string prefix = "is-style-";
        var custom = (block.GetString("className") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in custom.Reverse())
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                yield return name[prefix.Length..];
        }
        if (block.GetString("style") is { Length: > 0 } selected)
            yield return selected;
    }
}
