using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using NetPress.Caching;

namespace NetPress.Blocks;

/// <summary>从固定的公开端点解析演示、图片和相册，并重新生成媒体标记。</summary>
internal sealed partial class VisualEmbedResolver : IDisposable
{
    private readonly IObjectCache _cache;
    private readonly HttpClient _client;

    public VisualEmbedResolver(IObjectCache cache) : this(cache, new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    }))
    {
    }

    internal VisualEmbedResolver(IObjectCache cache, HttpClient client)
    {
        _cache = cache;
        _client = client;
    }

    internal async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        if (Identify(url) is not { } source ||
            await ReadAsync(source, cancellationToken).ConfigureAwait(false) is not { Asset: { } asset } media)
        {
            return null;
        }

        var title = Html.Escape(media.Title ?? source.Name);
        var address = Html.Escape(asset);
        var html = source.Kind switch
        {
            MediaKind.Photo => FormattableString.Invariant($"<a href=\"{Html.Escape(source.Url)}\"><img src=\"{address}\" alt=\"{title}\" width=\"{media.Width}\" height=\"{media.Height}\" loading=\"lazy\" decoding=\"async\"></a>"),
            MediaKind.Album => FormattableString.Invariant($"<iframe class=\"np-flickr-album\" src=\"{address}\" title=\"{title}\" width=\"{media.Width}\" height=\"{media.Height}\" style=\"aspect-ratio:{media.Width}/{media.Height}\" loading=\"lazy\" allowfullscreen frameborder=\"0\"></iframe>"),
            _ => DeckFrame(media, address, title),
        };
        return new EmbedResult(source.Provider, new Html(html), media.Title ?? source.Name, source.Url);
    }

    internal async ValueTask<EmbedPlayback?> PlaybackAsync(string url, CancellationToken cancellationToken)
    {
        if (Identify(url) is not { Kind: MediaKind.Deck } source ||
            await ReadAsync(source, cancellationToken).ConfigureAwait(false) is not { Asset: not null } media)
        {
            return null;
        }

        return new EmbedPlayback(source.Url, media.Width, media.Height, "rich");
    }

    private static string DeckFrame(Media media, string address, string title)
    {
        var width = Math.Min(500, media.Width);
        var height = Math.Max(1, (int)Math.Round((double)width * media.Height / media.Width));
        return FormattableString.Invariant($"<iframe src=\"{address}\" title=\"{title}\" width=\"{width}\" height=\"{height}\" loading=\"lazy\" allowfullscreen frameborder=\"0\"></iframe>");
    }

    private async ValueTask<Media> ReadAsync(Source source, CancellationToken cancellationToken)
    {
        try
        {
            return await _cache.GetOrCreateAsync("visual-embed:" + source.Url, token => FetchAsync(source, token), [],
                TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return default;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException)
        {
            return default;
        }
    }

    private async ValueTask<Media> FetchAsync(Source source, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var endpoint = source.Endpoint + "?format=json&maxwidth=600&maxheight=750&url=" + Uri.EscapeDataString(source.Url);
        using var response = await _client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return default;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, deadline.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !string.Equals(Text(root, "provider_name"), source.Name, StringComparison.OrdinalIgnoreCase) ||
            Text(root, "type") != (source.Kind == MediaKind.Photo ? "photo" : "rich") ||
            !Dimension(root, "width", out var width) || !Dimension(root, "height", out var height))
        {
            return default;
        }

        var asset = source.Kind switch
        {
            MediaKind.Photo => PhotoAddress(Text(root, "url"), source.Provider),
            MediaKind.Album => source.Url.Replace("/albums/", "/sets/", StringComparison.Ordinal) + "player",
            _ => DeckAddress(Text(root, "html")),
        };
        var title = Text(root, "title");
        return new Media(asset, title is { Length: > 0 and <= 300 } ? title : null, width, height);
    }

    private static string? Text(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Dimension(JsonElement root, string key, out int value)
    {
        value = 0;
        return root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number &&
            item.TryGetInt32(out value) && value is > 0 and <= 4096;
    }

    private static string? PhotoAddress(string? url, string provider)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var asset) || asset.Scheme != Uri.UriSchemeHttps || !IsPublicAddress(asset) ||
            !PhotoPath().IsMatch(asset.AbsolutePath))
        {
            return null;
        }

        var knownHost = provider == "flickr" ? FlickrImageHost().IsMatch(asset.Host) : asset.Host is "i.cloudup.com" or "cldup.com";
        return knownHost ? asset.GetLeftPart(UriPartial.Path) : null;
    }

    private static string? DeckAddress(string? html)
    {
        if (string.IsNullOrEmpty(html))
            return null;

        // 只取播放器地址，远端的样式、脚本和 iframe 属性均不输出。
        using var document = new HtmlParser().ParseDocument(html);
        var url = document.QuerySelector("iframe")?.GetAttribute("src");
        return url is not null && DeckPlayer().IsMatch(url) ? url : null;
    }

    private static bool IsPublicAddress(Uri address) => address.IsDefaultPort && address.UserInfo.Length == 0;

    private static Source? Identify(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || !IsPublicAddress(address) || address.Scheme is not ("http" or "https"))
            return null;

        var path = address.AbsolutePath.TrimEnd('/');
        if (address.Host is "speakerdeck.com" or "www.speakerdeck.com" && DeckPath().IsMatch(path) &&
            !path.StartsWith("/player/", StringComparison.OrdinalIgnoreCase))
        {
            var canonical = "https://speakerdeck.com" + path;
            var slide = QueryHelpers.ParseQuery(address.Query).GetValueOrDefault("slide").ToString();
            if (uint.TryParse(slide, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index > 0)
                canonical += "?slide=" + index.ToString(CultureInfo.InvariantCulture);
            return new Source("speaker-deck", "Speaker Deck", "https://speakerdeck.com/oembed.json", canonical, MediaKind.Deck);
        }

        if (address.Host is "flickr.com" or "www.flickr.com")
        {
            var album = FlickrAlbumPath().Match(path);
            if (album.Success)
                return Flickr("https://www.flickr.com/photos/" + album.Groups[1].Value + "/albums/" + album.Groups[2].Value + "/", MediaKind.Album);
            var photo = FlickrPhotoPath().Match(path);
            if (photo.Success)
                return Flickr("https://www.flickr.com" + photo.Groups[1].Value + "/", MediaKind.Photo);
        }

        if (address.Host == "flic.kr" && FlickrShortPhotoPath().IsMatch(path))
            return Flickr("https://flic.kr" + path, MediaKind.Photo);
        if (address.Host == "cloudup.com" && CloudupPath().IsMatch(path))
            return new Source("cloudup", "Cloudup", "https://cloudup.com/oembed", "https://cloudup.com" + path, MediaKind.Photo);

        return null;
    }

    internal static bool IsFlickrAlbum(string url) => Uri.TryCreate(url, UriKind.Absolute, out var address) &&
        FlickrAlbumPath().IsMatch(address.AbsolutePath.TrimEnd('/'));

    private static Source Flickr(string url, MediaKind kind) => new("flickr", "Flickr", "https://www.flickr.com/services/oembed/", url, kind);

    public void Dispose() => _client.Dispose();

    private enum MediaKind { Photo, Album, Deck }
    private sealed record Source(string Provider, string Name, string Endpoint, string Url, MediaKind Kind);
    private readonly record struct Media(string? Asset, string? Title, int Width, int Height);

    [GeneratedRegex(@"\A/[a-z0-9_-]{1,80}/[a-z0-9_-]{1,160}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeckPath();

    [GeneratedRegex(@"\Ahttps://speakerdeck\.com/player/[a-f0-9]{32}(?:\?slide=[0-9]{1,6})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DeckPlayer();

    [GeneratedRegex(@"\A/photos/([a-z0-9_@-]{1,100})/(?:albums|sets)/([0-9]{1,24})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlickrAlbumPath();

    [GeneratedRegex(@"\A(/photos/[a-z0-9_@-]{1,100}/[0-9]{1,24})(?:/in/(?:album-[0-9]{1,24}|photostream))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlickrPhotoPath();

    [GeneratedRegex(@"\A/p/[a-z0-9]{1,22}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlickrShortPhotoPath();

    [GeneratedRegex(@"\A/[ci][a-zA-Z0-9_-]{10}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CloudupPath();

    [GeneratedRegex(@"\A(?:live|farm[0-9]{1,3})\.staticflickr\.com\z", RegexOptions.CultureInvariant)]
    private static partial Regex FlickrImageHost();

    [GeneratedRegex(@"\A/[a-z0-9_/-]{1,180}\.(?:jpe?g|png|gif|webp|avif)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PhotoPath();
}
