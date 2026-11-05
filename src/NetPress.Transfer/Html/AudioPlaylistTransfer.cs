using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>音频保存原生 audio/figure，播放列表只迁移轨道快照，不导出播放器运行时状态。</summary>
internal static class AudioPlaylistTransfer
{
    internal static bool Matches(string type) => type is "core/audio" or "core/playlist" or "core/playlist-track";

    internal static long? MediaId(Block block) => block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
        attrs.TryGetProperty("media", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0 ? id : null;

    internal static JsonObject Import(string type, JsonObject? source, IElement? body, HtmlConvertOptions options)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        attrs.Remove("blob");
        if (attrs["id"] is JsonValue idValue && idValue.TryGetValue<long>(out var id) && id > 0)
            attrs["media"] = options.MapMediaId?.Invoke(id) ?? id;
        attrs.Remove("id");
        if (type == "core/audio")
        {
            var audio = body?.LocalName == "audio" ? body : body?.QuerySelector("audio");
            if (audio is not null)
            {
                attrs["src"] = audio.GetAttribute("src") ?? audio.QuerySelector("source")?.GetAttribute("src");
                attrs["autoplay"] = audio.HasAttribute("autoplay");
                attrs["loop"] = audio.HasAttribute("loop");
                if (audio.GetAttribute("preload") is ("none" or "metadata" or "auto") and var preload)
                    attrs["preload"] = preload;
                else
                    attrs.Remove("preload");
            }
        }
        if (type != "core/playlist-track" && body?.QuerySelector("figcaption") is { } caption)
            attrs["caption"] = caption.InnerHtml;
        foreach (var name in new[] { "src", "image" })
        {
            if (QuoteTransfer.Text(attrs, name) is { } url && options.RewriteUrl is { } rewrite)
                attrs[name] = rewrite(url);
        }
        return attrs;
    }

    internal static (string Attributes, string Html) Export(Block block, string children, string? audioSource = null)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("media");
        attrs.Remove("blob");
        if (MediaId(block) is { } id)
            attrs["id"] = id;
        if (block.Type == "core/playlist-track")
            return (attrs.ToJsonString(), "");

        var common = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = block.Attrs }, groupContent: "");
        using var document = new HtmlParser().ParseDocument(common.Html);
        var figure = document.CreateElement("figure");
        foreach (var attribute in document.Body!.FirstElementChild!.Attributes)
            figure.SetAttribute(attribute.Name, attribute.Value);
        figure.ClassList.Remove("wp-block-group");
        figure.ClassList.Add(block.Type == "core/audio" ? "wp-block-audio" : "wp-block-playlist");
        if (common.Attributes is { } appearance && JsonNode.Parse(appearance) is JsonObject projected)
        {
            foreach (var name in new[] { "align", "className" })
            {
                if (projected[name] is { } value)
                    attrs[name] = value.DeepClone();
            }
        }
        if (block.Type == "core/audio")
        {
            var audio = document.CreateElement("audio");
            audio.SetAttribute("controls", "");
            if (block.GetString("src") is { Length: > 0 } || audioSource is { Length: > 0 })
                audio.SetAttribute("src", block.GetString("src") is { Length: > 0 } saved ? saved : audioSource!);
            if (block.GetBoolean("autoplay"))
                audio.SetAttribute("autoplay", "");
            if (block.GetBoolean("loop"))
                audio.SetAttribute("loop", "");
            if (block.GetString("preload") is ("none" or "metadata" or "auto") and var preload)
                audio.SetAttribute("preload", preload);
            figure.AppendChild(audio);
            foreach (var name in new[] { "src", "caption", "autoplay", "loop", "preload" })
                attrs.Remove(name);
        }
        else
        {
            var list = document.CreateElement("ol");
            list.ClassList.Add("wp-block-playlist__tracklist");
            if (!block.GetBoolean("showTracklist", true))
                list.ClassList.Add("wp-block-playlist__tracklist-is-hidden");
            if (!block.GetBoolean("showArtists", true))
                list.ClassList.Add("wp-block-playlist__tracklist-artist-is-hidden");
            if (!block.GetBoolean("showTrackLength", true))
                list.ClassList.Add("wp-block-playlist__tracklist-length-is-hidden");
            if (block.GetBoolean("showNumbers", true))
                list.ClassList.Add("wp-block-playlist__tracklist-show-numbers");
            list.InnerHtml = children;
            figure.AppendChild(list);
        }
        if (block.GetString("caption") is { Length: > 0 } caption)
        {
            var element = document.CreateElement("figcaption");
            element.ClassList.Add("wp-element-caption");
            element.InnerHtml = caption;
            figure.AppendChild(element);
        }
        return (attrs.ToJsonString(), figure.OuterHtml);
    }
}
