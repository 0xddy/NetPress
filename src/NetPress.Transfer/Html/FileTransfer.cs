using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>文件保留原生下载链接与 PDF 外壳；媒体数字标识与区块稳定 ID 分离。</summary>
internal static partial class FileTransfer
{
    internal static Block Import(JsonObject? source, IElement? shell, HtmlConvertOptions options)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        attrs.Remove("id");
        attrs.Remove("blob");
        if (source?["id"] is JsonValue value && value.TryGetValue<long>(out var id) && id > 0)
        {
            var mapped = options.MapMediaId is { } map ? map(id) : id;
            if (mapped is > 0)
                attrs["media"] = mapped.Value;
            else
                attrs.Remove("media");
        }
        var link = shell?.QuerySelector("a:not([download])");
        var download = shell?.QuerySelector("a[download]");
        var preview = shell?.QuerySelector("object");
        // 原生空文件名不输出名称链接；公开导入仍要恢复作者的空标签。
        attrs["fileName"] = link?.InnerHtml ?? QuoteTransfer.Text(source, "fileName") ?? "";
        if (link is not null)
        {
            attrs["textLinkHref"] = link.GetAttribute("href");
            attrs["fileId"] = link.GetAttribute("id");
            attrs["textLinkTarget"] = link.GetAttribute("target");
        }
        if (download is not null)
            attrs["downloadButtonText"] = download.InnerHtml;
        if (QuoteTransfer.Text(attrs, "href") is null)
            attrs["href"] = download?.GetAttribute("href") ?? preview?.GetAttribute("data") ?? link?.GetAttribute("href");
        if (source?["showDownloadButton"] is null && shell?.Children.Length > 0)
            attrs["showDownloadButton"] = download is not null;
        if (source?["displayPreview"] is null && preview is not null)
            attrs["displayPreview"] = true;
        if (source?["previewHeight"] is null && PreviewHeight().Match(preview?.GetAttribute("style") ?? "") is { Success: true } match &&
            double.TryParse(match.Groups["height"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var height) && double.IsFinite(height) && height >= 0)
        {
            attrs["previewHeight"] = height;
        }
        foreach (var key in new[] { "href", "textLinkHref" })
        {
            if (QuoteTransfer.Text(attrs, key) is { } url && options.RewriteUrl is { } rewrite)
                attrs[key] = rewrite(url);
        }
        var block = HtmlBlockConverter.Make("core/file", attrs);
        if (attrs["metadata"] is JsonObject metadata)
        {
            block.Name = QuoteTransfer.Text(metadata, "name");
            if (metadata["blockVisibility"] is { } visibility)
                block.Visibility = JsonSerializer.SerializeToElement(visibility);
            if (metadata["ignoredHookedBlocks"] is JsonArray ignored)
            {
                block.IgnoredHookedBlocks = ignored.OfType<JsonValue>().Select(static value => value.TryGetValue<string>(out var name) ? name : null)
                    .OfType<string>().ToArray();
            }
        }
        return block;
    }

    internal static (string Attributes, string Html) Export(Block block, string rendered)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("media");
        attrs.Remove("blob");
        if (AudioPlaylistTransfer.MediaId(block) is { } id)
            attrs["id"] = id;
        var metadata = attrs["metadata"] as JsonObject ?? new JsonObject();
        if (block.Name is { } name)
            metadata["name"] = name;
        if (block.Visibility is { } visibility)
            metadata["blockVisibility"] = JsonNode.Parse(visibility.GetRawText());
        if (block.IgnoredHookedBlocks is { } ignored)
            metadata["ignoredHookedBlocks"] = new JsonArray(ignored.Select(static value => (JsonNode)JsonValue.Create(value)!).ToArray());
        if (metadata.Count > 0 && attrs["metadata"] is null)
            attrs["metadata"] = metadata;
        using var document = new HtmlParser().ParseDocument(rendered);
        if (document.Body?.FirstElementChild is not { } shell)
            return (attrs.ToJsonString(), "");
        foreach (var field in new[] { "fileId", "fileName", "textLinkHref", "textLinkTarget", "downloadButtonText" })
            attrs.Remove(field);
        if (shell.QuerySelector("object[data-np-file-preview]") is { } preview)
        {
            // 原生保存标记存放文件名。隐藏状态及翻译后的预览标签由访客渲染阶段添加。
            var savedName = shell.QuerySelector("a:not([download])")?.InnerHtml;
            preview.RemoveAttribute("hidden");
            preview.SetAttribute("aria-label", string.IsNullOrEmpty(savedName) ? "PDF embed" : WebUtility.HtmlDecode(savedName));
        }
        foreach (var element in shell.QuerySelectorAll("*").Prepend(shell))
        {
            foreach (var attribute in element.Attributes.Where(static attribute => attribute.Name.StartsWith("data-np-", StringComparison.Ordinal)).ToArray())
                element.RemoveAttribute(attribute.Name);
            foreach (var scope in element.ClassList.Where(BlockCss.IsScopeClass).ToArray())
                element.ClassList.Remove(scope);
        }
        return (attrs.ToJsonString(), shell.OuterHtml);
    }

    [GeneratedRegex(@"(?:^|;)\s*height\s*:\s*(?<height>[0-9]+(?:\.[0-9]+)?)px\s*(?:;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreviewHeight();
}
