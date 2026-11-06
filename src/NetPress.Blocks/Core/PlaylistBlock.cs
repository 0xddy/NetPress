using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Blocks;

/// <summary>播放列表使用已保存的轨道快照，不把当前文章的轨道资料编辑写回媒体附件。</summary>
public sealed class PlaylistBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tracks = context.Block.Children.Where(static b => b.Type == "core/playlist-track" && HasMedia(b)).ToArray();
        if (tracks.Length == 0)
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var block = context.Block;
        var state = new PlaylistPlayerData
        {
            Tracks = tracks.Select(track => new PlaylistTrackData
            {
                Src = SafeSource(track.GetString("src")),
                Title = RssFeedReader.PlainText(Title(track, translator["Playlist.UnknownTitle"].Value)),
                Artist = RssFeedReader.PlainText(track.GetString("artist") ?? ""),
                Album = RssFeedReader.PlainText(track.GetString("album") ?? ""),
                Image = SafeSource(track.GetString("image")),
                ImageAlt = RssFeedReader.PlainText(track.GetString("imageAlt") ?? ""),
            }).ToArray(),
            WaveformStyle = block.GetString("waveformStyle") is ("bars" or "mirror" or "line" or "blocks" or "dots" or "seekbar") and var shape ? shape : "bars",
            WaveformColor = SafeCss(block, "waveformColor"),
            WaveformGradient = SafeCss(block, "waveformGradient"),
            BackgroundColor = SafeCss(block, "waveformBackgroundColor"),
            BackgroundGradient = SafeCss(block, "waveformBackgroundGradient"),
            ShowPlayButtonArtwork = block.GetBoolean("showPlayButtonArtwork"),
            Play = translator["Playlist.Play"].Value,
            Pause = translator["Playlist.Pause"].Value,
            Seek = translator["Playlist.Seek"].Value,
            SeekValueText = translator["Playlist.SeekValue"].Value,
        };
        var children = await context.RenderChildrenAsync().ConfigureAwait(false);
        var classes = "wp-block-playlist__tracklist";
        if (!block.GetBoolean("showTracklist", true))
            classes += " wp-block-playlist__tracklist-is-hidden";
        if (!block.GetBoolean("showArtists", true))
            classes += " wp-block-playlist__tracklist-artist-is-hidden";
        if (!block.GetBoolean("showTrackLength", true))
            classes += " wp-block-playlist__tracklist-length-is-hidden";
        if (block.GetBoolean("showNumbers", true))
            classes += " wp-block-playlist__tracklist-show-numbers";
        var html = new StringBuilder("<figure").Append(context.Wrapper("np-playlist wp-block-playlist"))
            .Append(" data-np-playlist=\"").Append(Html.Escape(JsonSerializer.Serialize(state, PlaylistJsonContext.Default.PlaylistPlayerData)))
            .Append("\"><div class=\"wp-block-playlist__waveform-player\" data-np-playlist-player></div><ol class=\"")
            .Append(classes).Append("\">").Append(children.Value).Append("</ol>");
        if (block.GetString("caption") is { Length: > 0 } caption)
            html.Append("<figcaption class=\"wp-element-caption\">").Append(AudioBlock.Caption(context, caption)).Append("</figcaption>");
        if (!context.Options.Preview)
            context.Services.GetService<AudioPlaylistAssets>()?.Enqueue(playlist: true);
        return new Html(html.Append("</figure>\n").ToString());
    }

    internal static bool HasMedia(Block block) => block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
        attrs.TryGetProperty("media", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0;

    internal static string Title(Block block, string fallback) => block.GetString("title") is { Length: > 0 } title && title != "0" ? title : fallback;

    internal static string SafeSource(string? source) => InlineImage.IsSafeSource(source) ? source : "";

    private static string? SafeCss(Block block, string name)
    {
        var value = block.GetString(name);
        return value is { Length: > 0 and <= 4096 } && BlockCss.Declarations("color:" + value) is not null ? value : null;
    }
}

/// <summary>轨道只读取父列表的图片显示上下文；显示开关通过原生列表类控制。</summary>
public sealed class PlaylistTrackBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        if (!PlaylistBlock.HasMedia(block))
            return ValueTask.FromResult(Html.Empty);
        var translator = PostData.Translator(context.Services);
        var html = new StringBuilder("<li").Append(context.Wrapper("np-playlist-track wp-block-playlist-track"))
            .Append("><button type=\"button\" class=\"wp-block-playlist-track__button\" data-np-playlist-track>");
        var showImage = !context.Context.TryGetValue("showImages", out var show) || show is not (false or JsonElement { ValueKind: JsonValueKind.False });
        if (showImage && PlaylistBlock.SafeSource(block.GetString("image")) is { Length: > 0 } image)
            html.Append("<img class=\"wp-block-playlist-track__image\" src=\"").Append(Html.Escape(image)).Append("\" alt=\"").Append(Html.Escape(block.GetString("imageAlt") ?? "")).Append("\">");
        html.Append("<span class=\"wp-block-playlist-track__content\"><span class=\"wp-block-playlist-track__title\">")
            .Append(Html.Escape(PlaylistBlock.Title(block, translator["Playlist.UnknownTitle"].Value))).Append("</span>");
        if (block.GetString("artist") is { Length: > 0 } artist)
            html.Append("<span class=\"wp-block-playlist-track__artist\">").Append(Html.Escape(artist)).Append("</span>");
        html.Append("</span>");
        if (block.GetString("length") is { Length: > 0 } length)
        {
            html.Append("<span class=\"wp-block-playlist-track__length\"><span class=\"screen-reader-text\">").Append(Html.Escape(translator["Playlist.Duration"].Value))
                .Append(" </span>").Append(Html.Escape(length)).Append("</span>");
        }
        html.Append("<span class=\"screen-reader-text\" data-np-playlist-action>").Append(Html.Escape(translator["Playlist.Play"].Value)).Append("</span></button></li>");
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}

internal sealed class PlaylistTrackData
{
    public string Src { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Image { get; set; } = "";
    public string ImageAlt { get; set; } = "";
}

internal sealed class PlaylistPlayerData
{
    public required IReadOnlyList<PlaylistTrackData> Tracks { get; set; }
    public string WaveformStyle { get; set; } = "bars";
    public string? WaveformColor { get; set; }
    public string? WaveformGradient { get; set; }
    public string? BackgroundColor { get; set; }
    public string? BackgroundGradient { get; set; }
    public bool ShowPlayButtonArtwork { get; set; }
    public string Play { get; set; } = "";
    public string Pause { get; set; } = "";
    public string Seek { get; set; } = "";
    public string SeekValueText { get; set; } = "";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PlaylistPlayerData))]
internal sealed partial class PlaylistJsonContext : JsonSerializerContext;
