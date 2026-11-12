using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Localization;
using NetPress.Media;

namespace NetPress.Blocks;

/// <summary>可下载文件的原生链接、可编辑标签与可选 PDF 内嵌；附件引用参与正常缓存失效。</summary>
public sealed partial class FileBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var href = block.GetString("href");
        if (MediaId(block) is { } mediaId)
        {
            context.AddCacheTag("media:" + mediaId.ToString(CultureInfo.InvariantCulture));
            if (string.IsNullOrEmpty(href) && context.Services.GetService<IMediaLibrary>() is { } library)
                href = (await library.GetAsync(mediaId, context.CancellationToken).ConfigureAwait(false))?.Url;
        }
        if (!InlineImage.IsSafeSource(href))
            return Html.Empty;
        context.Services.GetService<FileAssets>()?.Enqueue();
        var name = Inline(context, block.GetString("fileName") ?? "");
        var link = InlineImage.IsSafeSource(block.GetString("textLinkHref")) ? block.GetString("textLinkHref")! : href;
        var fileId = name.Length > 0 ? block.GetString("fileId") : null;
        var output = new StringBuilder("<div").Append(context.Wrapper("wp-block-file")).Append('>');
        if (block.GetBoolean("displayPreview"))
        {
            var height = block.Attrs is { ValueKind: System.Text.Json.JsonValueKind.Object } attrs &&
                attrs.TryGetProperty("previewHeight", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number &&
                value.TryGetDouble(out var storedHeight) && double.IsFinite(storedHeight) && storedHeight >= 0 ? storedHeight : 600;
            var label = name.Length > 0
                ? PostData.Translator(context.Services)[I18n.Mark("FileBlock.EmbedOf"), PlainText(name)].Value
                : "PDF embed";
            output.Append("<object class=\"wp-block-file__embed\" data-np-file-preview hidden data=\"").Append(Html.Escape(href))
                .Append("\" type=\"application/pdf\" style=\"width:100%;height:").Append(height.ToString(CultureInfo.InvariantCulture))
                .Append("px\" aria-label=\"").Append(Html.Escape(label)).Append("\"></object>");
        }
        if (name.Length > 0)
        {
            output.Append("<a").Append(Attribute("id", fileId)).Append(" href=\"").Append(Html.Escape(link)).Append('"');
            if (block.GetString("textLinkTarget") == "_blank")
                output.Append(" target=\"_blank\" rel=\"noreferrer noopener\"");
            output.Append('>').Append(name).Append("</a>");
        }
        if (block.GetBoolean("showDownloadButton", true))
        {
            var label = block.GetString("downloadButtonText") ?? PostData.Translator(context.Services)["FileBlock.Download"].Value;
            output.Append("<a href=\"").Append(Html.Escape(href)).Append("\" class=\"wp-block-file__button wp-element-button\" download")
                .Append(Attribute("aria-describedby", fileId)).Append('>').Append(Inline(context, label)).Append("</a>");
        }
        return new Html(output.Append("</div>\n").ToString());
    }

    private static long? MediaId(Block block) => block.Attrs is { ValueKind: System.Text.Json.JsonValueKind.Object } attrs &&
        attrs.TryGetProperty("media", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0 ? id : null;

    private static string Attribute(string name, string? value) => string.IsNullOrEmpty(value) ? "" : " " + name + "=\"" + Html.Escape(value) + "\"";
    private static string Inline(BlockRenderContext context, string value) => Anchors().Replace(AudioBlock.Caption(context, value), "");
    private static string PlainText(string value) => System.Net.WebUtility.HtmlDecode(Tags().Replace(value, ""));

    [GeneratedRegex(@"</?a(?:\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Anchors();
    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();
}
