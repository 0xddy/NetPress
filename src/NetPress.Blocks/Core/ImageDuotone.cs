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
        string? shadow = null;
        string? highlight = null;
        if (block.GetString("duotonePreset") is { Length: > 0 } slug)
        {
            var preset = services.GetService<IThemePalette>()?.Duotones.FirstOrDefault(item => item.Slug == slug);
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
}
