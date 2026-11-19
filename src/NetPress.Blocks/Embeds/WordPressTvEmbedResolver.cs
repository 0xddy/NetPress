using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Caching;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>把 WordPress.tv 公开文章映射到已验证的 VideoPress 视频编号。</summary>
internal sealed partial class WordPressTvEmbedResolver : IDisposable
{
    internal static ObjectCacheGroup<Video> VideoGroup { get; } =
        new("netpress.blocks", "wordpress-tv", ObjectCacheScope.SiteShared, TimeSpan.FromMinutes(30));

    private readonly IObjectCache _cache;
    private readonly HttpClient _client;
    private readonly IStringLocalizer _localizer;
    private readonly IServiceScopeFactory? _scopes;

    public WordPressTvEmbedResolver(IObjectCache cache, IStringLocalizer? translator = null, IServiceScopeFactory? scopes = null)
        : this(cache, new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            MaxResponseHeadersLength = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        }), translator, scopes)
    {
    }

    internal WordPressTvEmbedResolver(IObjectCache cache, HttpClient client, IStringLocalizer? translator = null, IServiceScopeFactory? scopes = null)
    {
        _cache = cache;
        _client = client;
        _localizer = translator ?? I18n.Source;
        _scopes = scopes;
    }

    internal async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        if (Canonical(url) is not { } address || await ReadAsync(address, cancellationToken).ConfigureAwait(false) is not { Id: { } id } video)
            return null;

        var title = _localizer[I18n.Mark("Embed.WordPressTvTitle")].Value;
        var src = Html.Escape(EmbedResolver.VideoPressPlayer(id, highDefinition: true));
        var width = Math.Min(500, video.Width);
        var height = (int)Math.Round((double)width * video.Height / video.Width);
        var html = new Html(FormattableString.Invariant(
            $"<iframe src=\"{src}\" width=\"{width}\" height=\"{Math.Max(height, 1)}\" loading=\"lazy\" allowfullscreen frameborder=\"0\" title=\"{Html.Escape(title)}\" allow=\"clipboard-write; presentation\"></iframe>"));
        return new EmbedResult("wordpress-tv", html, title, address);
    }

    internal async ValueTask<EmbedPlayback?> PlaybackAsync(string url, CancellationToken cancellationToken)
    {
        if (Canonical(url) is not { } address || await ReadAsync(address, cancellationToken).ConfigureAwait(false) is not { Id: not null } video)
            return null;

        return new EmbedPlayback(address, video.Width, video.Height, "video");
    }

    private async ValueTask<Video> ReadAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            if (_scopes is not null)
            {
                await using var scope = _scopes.CreateAsyncScope();
                if (scope.ServiceProvider.GetService<IGroupedObjectCache>() is { SharedEnabled: true } shared)
                {
                    var video = await shared.GetOrCreateAsync(VideoGroup, address, cancellationToken).ConfigureAwait(false);
                    if (video.Id is not { Length: 8 } id || !id.All(char.IsAsciiLetterOrDigit) ||
                        video.Width is < 1 or > 4096 || video.Height is < 1 or > 4096)
                    {
                        return default;
                    }
                    return video;
                }
            }
            return await _cache.GetOrCreateAsync("wordpress-tv:" + address, token => FetchAsync(address, token), [],
                VideoGroup.DefaultTtl, cancellationToken).ConfigureAwait(false);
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

    private async ValueTask<Video> FetchAsync(string address, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var endpoint = "https://wordpress.tv/oembed/?format=json&maxwidth=600&maxheight=750&url=" + Uri.EscapeDataString(address);
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.UserAgent.ParseAdd("NetPress");
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return default;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, deadline.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "video" ||
            !root.TryGetProperty("width", out var width) || width.ValueKind != JsonValueKind.Number || !width.TryGetInt32(out var w) || w is < 1 or > 4096 ||
            !root.TryGetProperty("height", out var height) || height.ValueKind != JsonValueKind.Number || !height.TryGetInt32(out var h) || h is < 1 or > 4096 ||
            !root.TryGetProperty("html", out var html) || html.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException();
        }

        // 只读第一帧的编号和尺寸。远端的 iframe 属性、脚本及其他标记都不会渲染。
        using var document = new HtmlParser().ParseDocument(html.GetString()!);
        var src = document.QuerySelector("iframe")?.GetAttribute("src");
        if (src is null || PlayerAddress().Match(src) is not { Success: true } player)
            throw new InvalidDataException();
        return new Video(player.Groups[1].Value, w, h);
    }

    internal static string? Canonical(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            address.Host != "wordpress.tv" || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
            !ArticlePath().IsMatch(address.AbsolutePath))
        {
            return null;
        }
        return "https://wordpress.tv" + address.AbsolutePath.TrimEnd('/') + "/";
    }

    public void Dispose() => _client.Dispose();

    internal readonly record struct Video(string? Id, int Width, int Height);

    /// <summary>使用当前 Shell 的 HTTP 客户端读取公开文章的播放器编号与尺寸。</summary>
    internal sealed class VideoLoader(WordPressTvEmbedResolver resolver) : IObjectCacheLoader<Video>
    {
        public ValueTask<Video> LoadAsync(string key, CancellationToken cancellationToken) =>
            Canonical(key) is { } address ? resolver.FetchAsync(address, cancellationToken) : ValueTask.FromResult(default(Video));
    }

    [GeneratedRegex(@"\A/[0-9]{4}/[0-9]{2}/[0-9]{2}/(?:[a-z0-9_-]|%[0-9a-f]{2}){1,200}/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArticlePath();

    [GeneratedRegex(@"\Ahttps://video\.wordpress\.com/embed/([a-z0-9]{8})(?:\?[^#]*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlayerAddress();
}
