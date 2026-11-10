using System.Net;
using System.Text.Json;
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

    public EmbedPlaybackReader(IObjectCache cache, WordPressTvEmbedResolver wordPressTv, ReverbNationEmbedResolver reverbNation,
        VisualEmbedResolver visual) : this(cache, new HttpClient(new SocketsHttpHandler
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
            !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("width", out var width) || width.ValueKind != JsonValueKind.Number || !width.TryGetInt32(out var w) ||
            !root.TryGetProperty("height", out var height) || height.ValueKind != JsonValueKind.Number || !height.TryGetInt32(out var h))
        {
            throw new InvalidDataException();
        }
        var playback = new EmbedPlayback(embed.Url, w, h, type.GetString()!);
        var expectedKind = embed.Provider switch
        {
            "spotify" => playback.Kind,
            "soundcloud" or "mixcloud" or "pocket-casts" => "rich",
            _ => "video",
        };
        return w > 0 && h > 0 && playback.Matches(embed.Url) && playback.Kind == expectedKind
            ? playback : throw new InvalidDataException();
    }

    public void Dispose() => _client.Dispose();
}
