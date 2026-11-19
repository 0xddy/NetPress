using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using NetPress.Caching;

namespace NetPress.Blocks;

/// <summary>从固定公开端点读取帖子标识，在独立的提供者 iframe 中展示卡片。</summary>
internal sealed partial class SocialEmbedResolver : IDisposable
{
    private readonly IObjectCache _cache;
    private readonly HttpClient _client;

    public SocialEmbedResolver(IObjectCache cache) : this(cache, new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    }))
    {
    }

    internal SocialEmbedResolver(IObjectCache cache, HttpClient client)
    {
        _cache = cache;
        _client = client;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("NetPress/1.0");
        _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    internal static bool IsProvider(string provider) => provider is "reddit" or "bluesky" or "tumblr" or "twitter";

    internal async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        if (Identify(url) is not { } source)
            return null;

        Card? card;
        try
        {
            card = await _cache.GetOrCreateAsync("social-embed:" + source.Url, token => FetchAsync(source, token), [],
                TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException)
        {
            return null;
        }

        if (card is null)
            return null;

        var (width, height) = source.Provider switch
        {
            "reddit" => (640, 150),
            "bluesky" => (600, 150),
            "tumblr" => (542, 200),
            _ => (500, 180),
        };
        var title = Html.Escape(card.Title ?? source.Name);
        var address = Html.Escape(source.Url);
        var clipboard = source.Provider is "reddit" or "twitter" ? " allow=\"clipboard-write\"" : "";
        var html = FormattableString.Invariant(
            $"<iframe data-np-social-embed=\"{source.Provider}\" src=\"{Html.Escape(card.Frame)}\" title=\"{title}\" width=\"{width}\" height=\"{height}\" sandbox=\"allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox\" referrerpolicy=\"strict-origin-when-cross-origin\" loading=\"lazy\"{clipboard}></iframe><a class=\"np-social-embed-source\" href=\"{address}\" target=\"_blank\" rel=\"noopener noreferrer\">{(card.Title is null ? address : title)}</a>");
        return new EmbedResult(source.Provider, new Html(html), card.Title ?? source.Name, source.Url);
    }

    private async ValueTask<Card?> FetchAsync(Source source, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var target = source.Endpoint + "?format=json&maxwidth=600&dnt=true&url=" + Uri.EscapeDataString(source.Url);
        using var response = await _client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return null;

        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, deadline.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object || Text(data, "type") != "rich" ||
            !ProviderMatches(source, Text(data, "provider_name")) || Text(data, "html") is not { Length: > 0 } markup)
        {
            return null;
        }

        using var providerDocument = new HtmlParser().ParseDocument(markup);
        var frame = source.Provider switch
        {
            "reddit" => "https://embed.reddit.com" + source.Resource + "?embed=true&ref_source=embed&ref=share",
            "bluesky" => BlueskyFrame(providerDocument.QuerySelector("blockquote[data-bluesky-uri]")?.GetAttribute("data-bluesky-uri"), source),
            "tumblr" => TumblrFrame(providerDocument.QuerySelector(".tumblr-post[data-href]")?.GetAttribute("data-href"),
                providerDocument.QuerySelector(".tumblr-post[data-href]")?.GetAttribute("data-did"), source.Resource),
            _ => $"https://platform.twitter.com/embed/Tweet.html?dnt=true&embedId=netpress-{source.Resource}&id={source.Resource}&lang=en&theme=light&width=500px",
        };
        var title = Text(data, "title") ?? (source.Provider == "reddit"
            ? providerDocument.QuerySelector("blockquote.reddit-embed-bq a")?.TextContent.Trim() : null);
        return frame is null ? null : new Card(frame, title is { Length: > 0 and <= 240 } ? title : null);
    }

    private static string? Text(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ProviderMatches(Source source, string? name) =>
        string.Equals(source.Name, name, StringComparison.OrdinalIgnoreCase) ||
        source.Provider == "twitter" && string.Equals(name, "Twitter", StringComparison.OrdinalIgnoreCase);

    private static string? BlueskyFrame(string? atUri, Source source)
    {
        if (atUri is null || BlueskyRecord().Match(atUri) is not { Success: true } record ||
            record.Groups["id"].Value != source.Resource)
        {
            return null;
        }

        var did = record.Groups["did"].Value;
        var actor = new Uri(source.Url).Segments[2].TrimEnd('/');
        return actor.StartsWith("did:", StringComparison.Ordinal) && actor != did
            ? null : $"https://embed.bsky.app/embed/{did}/app.bsky.feed.post/{source.Resource}?id=netpress";
    }

    private static string? TumblrFrame(string? href, string? did, string id)
    {
        if (!Uri.TryCreate(href, UriKind.Absolute, out var frame) || frame.Scheme != Uri.UriSchemeHttps ||
            frame.Host != "embed.tumblr.com" || !frame.IsDefaultPort || frame.UserInfo.Length != 0 ||
            TumblrFramePath().Match(frame.AbsolutePath) is not { Success: true } path ||
            path.Groups["id"].Value != id || did is null || !TumblrDid().IsMatch(did))
        {
            return null;
        }

        return $"https://embed.tumblr.com{frame.AbsolutePath}?width=542&language=en_US&did={did}";
    }

    private static Source? Identify(string url)
    {
        if (url.Length > 2048 || url.Contains('\\', StringComparison.Ordinal) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            !address.IsDefaultPort || address.UserInfo.Length != 0)
        {
            return null;
        }

        var path = address.AbsolutePath.TrimEnd('/');
        if (address.Host is "reddit.com" or "www.reddit.com" && RedditPath().IsMatch(path))
            return new Source("reddit", "Reddit", "https://www.reddit.com/oembed", "https://www.reddit.com" + path + "/", path + "/");
        if (address.Host == "bsky.app" && BlueskyPath().Match(path) is { Success: true } bluesky)
            return new Source("bluesky", "Bluesky Social", "https://embed.bsky.app/oembed", "https://bsky.app" + path, bluesky.Groups["id"].Value);
        if (address.Host is "twitter.com" or "www.twitter.com" or "x.com" or "www.x.com" && TwitterPath().Match(path) is { Success: true } tweet)
            return new Source("twitter", "X", "https://publish.x.com/oembed", $"https://twitter.com/{tweet.Groups["user"].Value}/status/{tweet.Groups["id"].Value}", tweet.Groups["id"].Value);
        if (address.Host is "www.tumblr.com" or "tumblr.com" && TumblrModernPath().Match(path) is { Success: true } modern)
            return new Source("tumblr", "Tumblr", "https://www.tumblr.com/oembed/1.0", "https://www.tumblr.com" + path, modern.Groups["id"].Value);
        if (TumblrHost().IsMatch(address.Host) && TumblrPostPath().Match(path) is { Success: true } tumblr)
            return new Source("tumblr", "Tumblr", "https://www.tumblr.com/oembed/1.0", "https://" + address.Host + path, tumblr.Groups["id"].Value);
        return null;
    }

    public void Dispose() => _client.Dispose();

    private sealed record Source(string Provider, string Name, string Endpoint, string Url, string Resource);

    private sealed record Card(string Frame, string? Title);

    private const string BlueskyDidPattern = @"did:(?:plc:[a-z2-7]{24}|web:[a-z0-9](?:[a-z0-9.-]{1,251}[a-z0-9]))";
    private const string BlueskyIdPattern = @"[a-z0-9_-]{1,64}";

    [GeneratedRegex(@"\A/r/[a-z0-9_]{2,32}/comments/[a-z0-9]{3,16}(?:/[a-z0-9_-]{1,300}(?:/[a-z0-9]{3,16})?)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RedditPath();

    [GeneratedRegex(@"\A/profile/(?:" + BlueskyDidPattern + @"|[a-z0-9][a-z0-9.-]{0,251}\.[a-z0-9-]{2,24})/post/(?<id>" + BlueskyIdPattern + @")\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlueskyPath();

    [GeneratedRegex(@"\Aat://(?<did>" + BlueskyDidPattern + @")/app\.bsky\.feed\.post/(?<id>" + BlueskyIdPattern + @")\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlueskyRecord();

    [GeneratedRegex(@"\A/(?<user>[a-z0-9_]{1,15})/status(?:es)?/(?<id>[0-9]{1,20})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TwitterPath();

    [GeneratedRegex(@"\A[a-z0-9-]{1,63}\.tumblr\.com\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrHost();

    [GeneratedRegex(@"\A/post/(?<id>[0-9]{1,20})(?:/[a-z0-9_-]{1,240})?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrPostPath();

    [GeneratedRegex(@"\A/[a-z0-9-]{1,63}/(?<id>[0-9]{1,20})(?:/[a-z0-9_-]{1,240})?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrModernPath();

    [GeneratedRegex(@"\A/embed/post/t:[a-z0-9_-]{6,128}/(?<id>[0-9]{1,20})/v2\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrFramePath();

    [GeneratedRegex(@"\A[0-9a-f]{40}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrDid();
}
