using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Media;

namespace NetPress.Blocks.Shortcodes;

/// <summary>经典简码沿用已有原生 MediaElement，播放列表只有一个实际播放器，轨道由浏览器切换。</summary>
internal sealed class LegacyMedia(IServiceProvider services)
{
    private static readonly Lazy<string> Player = new(() => Read("NetPress.Blocks.LegacyMediaPlayer.js"));
    private static readonly Lazy<string> Adapter = new(() => Read("NetPress.Blocks.LegacyMedia.js"));
    private static readonly Lazy<string> Styles = new(() => Read("NetPress.Blocks.LegacyMediaPlayer.css").Replace("mejs-controls.svg",
        "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(Read("NetPress.Blocks.LegacyMediaControls.svg"))), StringComparison.Ordinal) + "\n" + Read("NetPress.Blocks.LegacyMedia.css"));
    private int _queued;

    internal Html Single(string kind, string source, IReadOnlyDictionary<string, object?> attrs)
    {
        if (!InlineImage.IsSafeSource(source))
            return Html.Empty;
        Enqueue();
        var html = new StringBuilder("<div data-np-legacy-media=\"").Append(kind).Append("\" class=\"wp-").Append(kind).Append("\"><").Append(kind)
            .Append(" class=\"wp-").Append(kind).Append("-shortcode\" controls src=\"").Append(Html.Escape(source)).Append('"');
        if (attrs.GetValueOrDefault("autoplay") is true)
            html.Append(" autoplay");
        if (attrs.GetValueOrDefault("loop") is true)
            html.Append(" loop");
        if (attrs.GetValueOrDefault("preload") is ("none" or "auto" or "metadata") and var preload)
            html.Append(" preload=\"").Append(preload).Append('"');
        if (kind == "video" && attrs.GetValueOrDefault("poster") is string poster && InlineImage.IsSafeSource(poster))
            html.Append(" poster=\"").Append(Html.Escape(poster)).Append('"');
        foreach (var name in new[] { "width", "height" })
        {
            if (attrs.GetValueOrDefault(name) is int size && size > 0)
                html.Append(' ').Append(name).Append("=\"").Append(size.ToString(CultureInfo.InvariantCulture)).Append('"');
        }
        return new Html(html.Append("></").Append(kind).Append("></div>").ToString());
    }

    internal Html Playlist(bool video, IReadOnlyList<MediaItem> media, IReadOnlyDictionary<string, string> attrs, BlockRenderContext context)
    {
        var tracks = media.Where(static item => InlineImage.IsSafeSource(item.Url)).Select(item => new Track
        {
            Src = item.Url,
            Type = item.MimeType,
            Title = item.Title,
            Artist = item.Artist,
            Album = item.Album,
            Image = item.Artwork is { } artwork && InlineImage.IsSafeSource(artwork.Url) ? artwork.Url : null,
            Length = item.DurationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture) : null,
        }).ToArray();
        if (tracks.Length == 0)
            return Html.Empty;
        foreach (var item in media)
            context.AddCacheTag("media:" + item.Id.ToString(CultureInfo.InvariantCulture));
        Enqueue();
        var kind = video ? "video" : "audio";
        var style = attrs.GetValueOrDefault("style") == "dark" ? "dark" : "light";
        var data = new PlaylistData
        {
            Type = kind,
            Tracklist = Flag(attrs, "tracklist"),
            Tracknumbers = Flag(attrs, "tracknumbers"),
            Images = Flag(attrs, "images"),
            Artists = Flag(attrs, "artists"),
            Tracks = tracks
        };
        var json = JsonSerializer.Serialize(data, BlockRenderer.JsonOptions);
        return new Html("<div data-np-legacy-media=\"playlist\" class=\"wp-playlist wp-" + kind + "-playlist wp-playlist-" + style + "\">" +
            "<" + kind + " controls preload=\"none\" src=\"" + Html.Escape(tracks[0].Src) + "\"></" + kind + ">" +
            "<script type=\"application/json\" class=\"wp-playlist-script\">" + json + "</script></div>");
    }

    private void Enqueue()
    {
        if (services.GetService<IAssetQueue>() is not { } queue || Interlocked.Exchange(ref _queued, 1) != 0)
            return;
        queue.AddInlineStyle(Styles.Value);
        queue.AddInlineScript("if (typeof window.MediaElementPlayer !== 'function') {\n" + Player.Value + "\n}\n" + Adapter.Value);
    }

    private static bool Flag(IReadOnlyDictionary<string, string> attrs, string name) => !attrs.TryGetValue(name, out var value) ||
        value.Length > 0 && value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
    private static string Read(string name)
    {
        using var input = typeof(LegacyMedia).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(input);
        return reader.ReadToEnd();
    }
    private sealed class PlaylistData
    {
        public string Type { get; set; } = "audio";
        public bool Tracklist { get; set; }
        public bool Tracknumbers { get; set; }
        public bool Images { get; set; }
        public bool Artists { get; set; }
        public Track[] Tracks { get; set; } = [];
    }
    private sealed class Track
    {
        public string Src { get; set; } = "";
        public string Type { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Artist { get; set; }
        public string? Album { get; set; }
        public string? Image { get; set; }
        public string? Length { get; set; }
    }
}
