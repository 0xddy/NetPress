using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Localization;
using NetPress.Caching;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>从固定的 ReverbNation oEmbed 端点读取艺人或歌曲播放器。</summary>
internal sealed partial class ReverbNationEmbedResolver : IDisposable
{
    private readonly IObjectCache _cache;
    private readonly HttpClient _client;
    private readonly IStringLocalizer _localizer;

    public ReverbNationEmbedResolver(IObjectCache cache, IStringLocalizer? translator = null)
        : this(cache, new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            MaxResponseHeadersLength = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        }), translator)
    {
    }

    internal ReverbNationEmbedResolver(IObjectCache cache, HttpClient client, IStringLocalizer? translator = null)
    {
        _cache = cache;
        _client = client;
        _localizer = translator ?? I18n.Source;
    }

    internal async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        if (Canonical(url) is not { } address || await ReadAsync(address, cancellationToken).ConfigureAwait(false) is not { Player: { } player } widget)
            return null;

        var title = _localizer[I18n.Mark("Embed.ReverbNationTitle")].Value;
        var html = new Html(FormattableString.Invariant(
            $"<iframe src=\"{Html.Escape(player)}\" width=\"{Math.Min(500, widget.Width)}\" height=\"{widget.Height}\" loading=\"lazy\" frameborder=\"0\" scrolling=\"no\" title=\"{Html.Escape(title)}\"></iframe>"));
        return new EmbedResult("reverbnation", html, title, address);
    }

    internal async ValueTask<EmbedPlayback?> PlaybackAsync(string address, CancellationToken cancellationToken)
    {
        if (Canonical(address) is not { } canonical || await ReadAsync(canonical, cancellationToken).ConfigureAwait(false) is not { Player: not null } widget)
            return null;

        return new EmbedPlayback(canonical, widget.Width, widget.Height, "rich");
    }

    private async ValueTask<Widget> ReadAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            return await _cache.GetOrCreateAsync("reverbnation:" + address, token => FetchAsync(address, token), [],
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

    private async ValueTask<Widget> FetchAsync(string address, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var endpoint = "https://legacy.reverbnation.com/oembed?format=json&maxwidth=600&maxheight=750&url=" + Uri.EscapeDataString(address);
        using var response = await _client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return default;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, deadline.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("provider-name", out var provider) || provider.ValueKind != JsonValueKind.String || provider.GetString() != "ReverbNation" ||
            !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "rich" ||
            !TryDimension(root, "width", out var width) || !TryDimension(root, "height", out var height) ||
            !root.TryGetProperty("html", out var html) || html.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException();
        }

        // 只重建允许的播放器地址，不使用 oEmbed 的 HTML、样式或脚本。
        using var document = new HtmlParser().ParseDocument(html.GetString()!);
        var src = document.QuerySelector("iframe")?.GetAttribute("src");
        if (!Uri.TryCreate(src, UriKind.Absolute, out var player) || player.Scheme != Uri.UriSchemeHttps ||
            player.Host != "legacy.reverbnation.com" || !player.IsDefaultPort || player.UserInfo.Length != 0 ||
            !PlayerPath().IsMatch(player.AbsolutePath))
        {
            throw new InvalidDataException();
        }

        var parameters = QueryHelpers.ParseQuery(player.Query);
        var included = parameters.GetValueOrDefault("pwc[included_songs]").ToString();
        var song = parameters.GetValueOrDefault("pwc[song_ids]").ToString();
        var path = player.GetLeftPart(UriPartial.Path) + "?widget_id=55";
        if (parameters.Count == 2 && parameters.GetValueOrDefault("widget_id").ToString() == "55")
        {
            if (included == "1")
                return new Widget(QueryHelpers.AddQueryString(path, "pwc[included_songs]", included), width, height);
            if (SongId().IsMatch(song))
                return new Widget(QueryHelpers.AddQueryString(path, "pwc[song_ids]", song), width, height);
        }
        throw new InvalidDataException();
    }

    private static bool TryDimension(JsonElement root, string key, out int value)
    {
        value = 0;
        if (!root.TryGetProperty(key, out var dimension))
            return false;
        return (dimension.ValueKind == JsonValueKind.Number && dimension.TryGetInt32(out value) ||
            dimension.ValueKind == JsonValueKind.String && int.TryParse(dimension.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out value)) &&
            value is > 0 and <= 4096;
    }

    private static string? Canonical(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            address.Host is not ("reverbnation.com" or "www.reverbnation.com" or "legacy.reverbnation.com") ||
            !address.IsDefaultPort || address.UserInfo.Length != 0 || !SharePath().IsMatch(address.AbsolutePath))
        {
            return null;
        }
        return "https://www.reverbnation.com" + address.AbsolutePath.TrimEnd('/');
    }

    public void Dispose() => _client.Dispose();

    private readonly record struct Widget(string? Player, int Width, int Height);

    [GeneratedRegex(@"\A/[a-z0-9_-]{1,100}(?:/song/[0-9]{1,12}(?:-[a-z0-9_-]{1,160})?)?/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SharePath();

    [GeneratedRegex(@"\A/widget_code/html_widget/artist_[0-9]{1,12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlayerPath();

    [GeneratedRegex(@"\A[0-9]{1,12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SongId();
}
