using System.Globalization;
using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using NetPress.Caching;

namespace NetPress.Blocks;

/// <summary>从固定的 oEmbed 端点取得出版物查看器，按公开地址校验并重新生成 iframe。</summary>
internal sealed class PublicationEmbedResolver : IDisposable
{
    private readonly IObjectCache _cache;
    private readonly HttpClient _client;

    public PublicationEmbedResolver(IObjectCache cache) : this(cache, new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    }))
    {
    }

    internal PublicationEmbedResolver(IObjectCache cache, HttpClient client)
    {
        _cache = cache;
        _client = client;
    }

    internal async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        if (PublicationEmbedSource.Find(url) is not { } source ||
            await ReadAsync(source, 500, cancellationToken).ConfigureAwait(false) is not { } media)
        {
            return null;
        }

        var features = source.Provider switch
        {
            "canva" => """ style="border-radius:8px" allow="fullscreen" allowfullscreen""",
            "issuu" or "amazon-kindle" => """ allow="fullscreen; clipboard-write" allowfullscreen""",
            _ => """ scrolling="no" """,
        };
        var html = FormattableString.Invariant($"""<iframe src="{Html.Escape(media.Address)}" title="{Html.Escape(media.Title)}" width="{media.Width}" height="{media.Height}" loading="lazy" sandbox="allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads" frameborder="0"{features}></iframe>""");
        return new EmbedResult(source.Provider, new Html(html), media.Title, source.Url);
    }

    internal async ValueTask<EmbedPlayback?> PlaybackAsync(string url, CancellationToken cancellationToken)
    {
        if (PublicationEmbedSource.Find(url) is not { } source)
        {
            return null;
        }

        var media = await ReadAsync(source, 600, cancellationToken).ConfigureAwait(false) ??
            await ReadAsync(source, 500, cancellationToken).ConfigureAwait(false);
        return media is null ? null : new EmbedPlayback(source.Url, media.Width, media.Height, media.Kind);
    }

    private async ValueTask<Media?> ReadAsync(PublicationEmbedSource source, int maxWidth, CancellationToken cancellationToken)
    {
        try
        {
            var key = FormattableString.Invariant($"publication-embed:{maxWidth}:{source.Url}");
            return await _cache.GetOrCreateAsync(key, token => FetchAsync(source, maxWidth, token), [],
                TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private async ValueTask<Media?> FetchAsync(PublicationEmbedSource source, int maxWidth, CancellationToken cancellationToken)
    {
        var (name, endpoint) = source.Provider switch
        {
            "canva" => ("Canva", "https://www.canva.com/_oembed"),
            "issuu" => ("Issuu", "https://issuu.com/oembed_wp"),
            "scribd" => ("Scribd", "https://www.scribd.com/services/oembed"),
            "pinterest" => ("Pinterest", "https://www.pinterest.com/oembed.json"),
            _ => ("Amazon", "https://read.amazon.com/kp/api/oembed"),
        };
        var uri = FormattableString.Invariant($"{endpoint}?format=json&maxwidth={maxWidth}&maxheight=750&dnt=1&url={Uri.EscapeDataString(source.Url)}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("NetPress/1.0");
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return null;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, deadline.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var kind = Text(root, "type");
        if (!string.Equals(Text(root, "provider_name"), name, StringComparison.OrdinalIgnoreCase) ||
            kind is not ("rich" or "video") ||
            (kind == "video" && source.Provider != "canva") ||
            Text(root, "html") is not { Length: > 0 } html)
        {
            return null;
        }

        using var document = new HtmlParser().ParseDocument(html);
        if (document.QuerySelector("iframe") is not { } frame ||
            PlayerAddress(source, frame.GetAttribute("src")) is not { } address ||
            !Dimension(root, frame, "width", out var width) || !Dimension(root, frame, "height", out var height))
        {
            return null;
        }

        var title = Text(root, "title");
        return new Media(address, title is { Length: > 0 and <= 300 } ? title : name, width, height, kind);
    }

    private static string? PlayerAddress(PublicationEmbedSource source, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var player) || player.Scheme != Uri.UriSchemeHttps ||
            !player.IsDefaultPort || player.UserInfo.Length != 0)
        {
            return null;
        }

        var query = QueryHelpers.ParseQuery(player.Query);
        return (source.Provider, player.Host, player.AbsolutePath) switch
        {
            ("canva", "www.canva.com", _) when PublicationEmbedSource.Find(player.AbsoluteUri) is { } design && design.Id == source.Id
                => design.Url + "?embed&meta",
            ("issuu", "e.issuu.com", "/embed.html") when query["u"].ToString() == source.Publisher && query["d"].ToString() == source.Id
                => $"https://e.issuu.com/embed.html?u={source.Publisher}&d={source.Id}",
            ("scribd", "www.scribd.com", var path) when path == $"/embeds/{source.Id}/content"
                => "https://www.scribd.com" + path,
            ("pinterest", "assets.pinterest.com", "/ext/embed.html") when query["id"].ToString() == source.Id
                => $"https://assets.pinterest.com/ext/embed.html?id={source.Id}&src=oembed",
            ("amazon-kindle", "read.amazon.com", "/kp/card") when query["asin"].ToString() == source.Id
                => $"https://read.amazon.com/kp/card?asin={source.Id}",
            _ => null,
        };
    }

    private static string? Text(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Dimension(JsonElement root, IElement frame, string key, out int value)
    {
        if (root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out value))
            return value is > 0 and <= 4096;
        return int.TryParse(frame.GetAttribute(key), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value is > 0 and <= 4096;
    }

    public void Dispose() => _client.Dispose();

    private sealed record Media(string Address, string Title, int Width, int Height, string Kind);
}
