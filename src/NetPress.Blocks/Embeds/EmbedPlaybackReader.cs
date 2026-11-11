using System.Globalization;
using System.Net;
using System.Text.Json;
using AngleSharp.Html.Parser;
using NetPress.Caching;

namespace NetPress.Blocks;

/// <summary>读取固定的 oEmbed 端点，仅保留尺寸与类型。</summary>
internal sealed class EmbedPlaybackReader : IEmbedPlaybackReader, IDisposable
{
    private readonly IObjectCache _cache;
    private readonly HttpClient _client;
    private readonly WordPressTvEmbedResolver? _wordPressTv;
    private readonly ReverbNationEmbedResolver? _reverbNation;
    private readonly VisualEmbedResolver? _visual;
    private readonly PublicationEmbedResolver? _publication;

    public EmbedPlaybackReader(IObjectCache cache, WordPressTvEmbedResolver wordPressTv, ReverbNationEmbedResolver reverbNation,
        VisualEmbedResolver visual, PublicationEmbedResolver? publication = null) : this(cache, new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            MaxResponseHeadersLength = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        }))
    {
        _wordPressTv = wordPressTv;
        _reverbNation = reverbNation;
        _visual = visual;
        _publication = publication;
    }

    internal EmbedPlaybackReader(IObjectCache cache, HttpClient client)
    {
        _cache = cache;
        _client = client;
    }

    public async ValueTask<EmbedPlayback?> ReadAsync(EmbedResult embed, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(embed.Url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps ||
            !address.IsDefaultPort || address.UserInfo.Length != 0)
        {
            return null;
        }
        if (embed.Provider == "wordpress-tv")
            return _wordPressTv is null ? null : await _wordPressTv.PlaybackAsync(embed.Url, cancellationToken).ConfigureAwait(false);
        if (embed.Provider == "reverbnation")
            return _reverbNation is null ? null : await _reverbNation.PlaybackAsync(embed.Url, cancellationToken).ConfigureAwait(false);
        if (embed.Provider == "speaker-deck")
            return _visual is null ? null : await _visual.PlaybackAsync(embed.Url, cancellationToken).ConfigureAwait(false);
        if (PublicationEmbedSource.IsProvider(embed.Provider))
            return _publication is null ? null : await _publication.PlaybackAsync(embed.Url, cancellationToken).ConfigureAwait(false);
        if (embed.Provider == "tiktok" && address.Host == "www.tiktok.com")
            return EmbedResolver.TikTokPlayback(embed.Url);

        var endpoint = (embed.Provider, address.Host) switch
        {
            ("youtube", "www.youtube.com") => "https://www.youtube.com/oembed",
            ("vimeo", "vimeo.com") => "https://vimeo.com/api/oembed.json",
            ("spotify", "open.spotify.com") => "https://open.spotify.com/oembed",
            ("soundcloud", "soundcloud.com") => "https://soundcloud.com/oembed",
            ("mixcloud", "www.mixcloud.com") => "https://app.mixcloud.com/oembed/",
            ("ted", "www.ted.com") => "https://www.ted.com/services/v1/oembed.json",
            ("videopress", "videopress.com") => "https://public-api.wordpress.com/oembed/",
            ("pocket-casts", "pca.st") => "https://pca.st/oembed.json",
            _ => null,
        };
        if (endpoint is null)
            return null;

        try
        {
            return await _cache.GetOrCreateAsync("embed-playback:" + address.AbsoluteUri,
                token => FetchAsync(embed, endpoint, token), [], TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException error) when (error.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone))
        {
            return null;
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private async ValueTask<EmbedPlayback> FetchAsync(EmbedResult embed, string endpoint, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var maxWidth = embed.Provider is "soundcloud" or "mixcloud" or "ted" or "videopress" or "pocket-casts" ? "600" : "500";
        var target = $"{endpoint}?maxwidth={maxWidth}&maxheight=750&url={Uri.EscapeDataString(embed.Url)}&dnt=1&format=json";
        if (embed.Provider == "videopress")
            target += "&for=netpress";
        using var response = await _client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, deadline.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
        var root = json.RootElement;
        var expectedProvider = embed.Provider == "pocket-casts" ? "Pocket Casts" : embed.Provider;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("provider_name", out var provider) ||
            provider.ValueKind != JsonValueKind.String || !string.Equals(provider.GetString(), expectedProvider, StringComparison.OrdinalIgnoreCase) ||
            !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException();
        }
        var (width, height) = ReadSize(root, embed.Provider);
        var playback = new EmbedPlayback(embed.Url, width, height, type.GetString()!);
        var expectedKind = embed.Provider switch
        {
            "spotify" => playback.Kind,
            "soundcloud" or "mixcloud" or "pocket-casts" => "rich",
            _ => "video",
        };
        return width > 0 && height > 0 && playback.Matches(embed.Url) && playback.Kind == expectedKind
            ? playback : throw new InvalidDataException();
    }

    private static (int Width, int Height) ReadSize(JsonElement root, string provider)
    {
        if (root.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetInt32(out var width) &&
            root.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out var height))
        {
            return (width, height);
        }

        // YouTube 直播的 oEmbed 可以只在播放器标签里给出尺寸。此处只取整数，不使用远端标记。
        if (provider != "youtube" || !root.TryGetProperty("html", out var html) || html.ValueKind != JsonValueKind.String)
            return default;

        using var document = new HtmlParser().ParseDocument(html.GetString()!);
        var iframe = document.Body?.FirstElementChild;
        if (iframe?.LocalName != "iframe" || !Uri.TryCreate(iframe.GetAttribute("src"), UriKind.Absolute, out var player) ||
            player.Scheme != "https" || player.Host != "www.youtube.com" || !player.IsDefaultPort || player.UserInfo.Length != 0 ||
            !player.AbsolutePath.StartsWith("/embed/", StringComparison.Ordinal))
        {
            return default;
        }

        return int.TryParse(iframe.GetAttribute("width"), NumberStyles.None, CultureInfo.InvariantCulture, out width) &&
            int.TryParse(iframe.GetAttribute("height"), NumberStyles.None, CultureInfo.InvariantCulture, out height)
            ? (width, height) : default;
    }

    public void Dispose() => _client.Dispose();
}
