using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Localization;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>
/// 一个嵌入提供者：按地址规则认出内容 ID，再按固定模板给出播放器地址与规范化后的页面地址。
/// 核心只按这张表生成 iframe，不请求网络、不解析 oEmbed、不信任用户给的 HTML。
/// </summary>
/// <remarks>
/// 提供者表是 Shell 单例的 <see cref="IReadOnlyList{T}"/>（<see cref="EmbedResolver.DefaultProviders"/>），
/// 插件现在还不能往里加——开放登记接口是阶段 8 的事（届时会是 <c>shell.Embeds.Add(…)</c> 这样的注册表，
/// 带插件归属与冻结语义）。在那之前要加提供者只能替换 Shell 容器里的这份列表。
/// </remarks>
public sealed record EmbedProvider
{
    /// <summary>提供者名（小写，用在 <c>np-embed--{名字}</c> class 上）。</summary>
    public required string Name { get; init; }

    /// <summary>iframe 的 <c>title</c>，也是 <see cref="EmbedResult.Title"/>。</summary>
    public required string Title { get; init; }

    /// <summary>从地址里取出已校验的 ID；不是本提供者的地址返回 <see langword="null"/>。</summary>
    public required Func<string, string?> Match { get; init; }

    /// <summary>播放器地址（ID → 地址）。</summary>
    public required Func<string, string> Player { get; init; }

    /// <summary>支持背景播放时，按同一受信任模板构造静音循环地址。</summary>
    public Func<string, string>? BackgroundPlayer { get; init; }

    /// <summary>规范化后的页面地址（ID → 地址）。</summary>
    public required Func<string, string> Canonical { get; init; }
}

/// <summary>
/// <see cref="IEmbedResolver"/> 的核心实现：静态提供者表以正则校验内容 ID，
/// 白名单之外的地址一律返回 <see langword="null"/>（前台渲染成普通链接）。不访问网络，所以解析是同步完成的。
/// </summary>
public sealed partial class EmbedResolver : IEmbedResolver
{
    private const string TedLanguagePattern = @"[a-z]{2,3}(?:-[a-z0-9]{2,8}){0,2}";
    private const int TikTokWidth = 325;
    private const int TikTokHeight = 578;

    /// <summary>核心内置的提供者，按匹配顺序。</summary>
    public static IReadOnlyList<EmbedProvider> DefaultProviders { get; } =
    [
        new EmbedProvider
        {
            Name = "bilibili",
            Title = I18n.Mark("EmbedResolver.BilibiliVideo"),
            Match = static url => Capture(Bilibili(), url),
            Player = static id => $"https://player.bilibili.com/player.html?bvid={id}&autoplay=0",
            Canonical = static id => $"https://www.bilibili.com/video/{id}",
        },
        new EmbedProvider
        {
            Name = "youtube",
            Title = I18n.Mark("EmbedResolver.YouTubeVideo"),
            Match = YouTubeAddress,
            Player = YouTubePlayer,
            BackgroundPlayer = YouTubeBackgroundPlayer,
            Canonical = YouTubeShareAddress,
        },
        new EmbedProvider
        {
            Name = "tiktok",
            Title = I18n.Mark("Embed.TikTokTitle"),
            Match = static url => Capture(TikTok(), url),
            Player = static path => $"https://www.tiktok.com/player/v1/{path[(path.LastIndexOf('/') + 1)..]}?embed_from=oembed&music_info=1&description=1&autoplay=1&muted=1",
            Canonical = static path => $"https://www.tiktok.com/{path}",
        },
        new EmbedProvider
        {
            Name = "vimeo",
            Title = I18n.Mark("EmbedResolver.VimeoVideo"),
            Match = VimeoAddress,
            Player = VimeoPlayer,
            BackgroundPlayer = static id => VimeoPlayer(id) + "&autoplay=1&muted=1&loop=1&background=1&controls=0",
            Canonical = static id => $"https://vimeo.com/{id}",
        },
        new EmbedProvider
        {
            Name = "spotify",
            Title = I18n.Mark("Embed.SpotifyTitle"),
            Match = static url => Capture(Spotify(), url),
            Player = static id => $"https://open.spotify.com/embed/{id}",
            Canonical = static id => $"https://open.spotify.com/{id}",
        },
        new EmbedProvider
        {
            Name = "soundcloud",
            Title = I18n.Mark("Embed.SoundCloudTitle"),
            Match = static url => Capture(SoundCloud(), url),
            Player = static id => "https://w.soundcloud.com/player/?visual=true&show_artwork=true&url=" +
                Uri.EscapeDataString($"https://soundcloud.com/{id}"),
            Canonical = static id => $"https://soundcloud.com/{id}",
        },
        new EmbedProvider
        {
            Name = "mixcloud",
            Title = I18n.Mark("Embed.MixcloudTitle"),
            Match = static url => Capture(Mixcloud(), url),
            Player = MixcloudPlayer,
            Canonical = MixcloudShareAddress,
        },
        new EmbedProvider
        {
            Name = "ted",
            Title = I18n.Mark("Embed.TedTitle"),
            Match = TedAddress,
            Player = static id => "https://embed.ted.com/talks/" + (id.Contains('/') ? "lang/" + id : id),
            Canonical = TedShareAddress,
        },
        new EmbedProvider
        {
            Name = "dailymotion",
            Title = I18n.Mark("Embed.DailymotionTitle"),
            Match = DailymotionAddress,
            Player = static id => $"https://geo.dailymotion.com/player/{id}",
            Canonical = static id => $"https://geo.dailymotion.com/player/{id}",
        },
        new EmbedProvider
        {
            Name = "videopress",
            Title = I18n.Mark("Embed.VideoPressTitle"),
            Match = VideoPressAddress,
            Player = static id => VideoPressPlayer(id, highDefinition: false),
            Canonical = static id => $"https://videopress.com/v/{id}",
        },
        new EmbedProvider
        {
            Name = "pocket-casts",
            Title = I18n.Mark("Embed.PocketCastsTitle"),
            Match = static url => Capture(PocketCasts(), url),
            Player = static id => $"https://pca.st/embed/{id}",
            Canonical = static id => $"https://pca.st/{id}",
        },
    ];

    private readonly IReadOnlyList<EmbedProvider> _providers;
    private readonly IStringLocalizer _localizer;

    /// <summary>创建解析器。</summary>
    /// <param name="providers">提供者表；不给时用 <see cref="DefaultProviders"/>。</param>
    /// <param name="translator">当前语言资源。</param>
    public EmbedResolver(IReadOnlyList<EmbedProvider>? providers = null, IStringLocalizer? translator = null)
    {
        _providers = providers ?? DefaultProviders;
        _localizer = translator ?? I18n.Source;
    }

    /// <inheritdoc />
    public ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken = default) =>
        new(Resolve(url));

    /// <summary>同步解析（不访问网络，所以和 <see cref="ResolveAsync"/> 等价）。</summary>
    /// <param name="url">地址。</param>
    /// <returns>结果；不认识的地址为 <see langword="null"/>。</returns>
    public EmbedResult? Resolve(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        foreach (var provider in _providers)
        {
            if (provider.Match(trimmed) is not { Length: > 0 } id)
            {
                continue;
            }

            var title = _localizer[provider.Title].Value;
            var size = provider.Name switch
            {
                "bilibili" or "youtube" or "vimeo" or "dailymotion" or "videopress" => " width=\"500\" height=\"281\"",
                "tiktok" => FormattableString.Invariant($" width=\"{TikTokWidth}\" height=\"{TikTokHeight}\""),
                "spotify" => id.StartsWith("track/", StringComparison.OrdinalIgnoreCase) || id.StartsWith("episode/", StringComparison.OrdinalIgnoreCase)
                    ? " width=\"100%\" height=\"152\"" : " width=\"100%\" height=\"352\"",
                "soundcloud" => id.Contains('/') && !id.Contains("/sets/", StringComparison.OrdinalIgnoreCase)
                    ? " width=\"500\" height=\"400\"" : " width=\"500\" height=\"450\"",
                "mixcloud" => id.Contains('/') ? " width=\"100%\" height=\"120\"" : " width=\"200\" height=\"250\"",
                "ted" => " width=\"500\" height=\"282\"",
                "pocket-casts" => " width=\"100%\" height=\"450\"",
                _ => "",
            };
            var playerOptions = provider.Name switch
            {
                "youtube" => " allow=\"accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share\" referrerpolicy=\"strict-origin-when-cross-origin\"",
                "tiktok" => " allow=\"accelerometer; autoplay; clipboard-write; encrypted-media; fullscreen; gyroscope; picture-in-picture; web-share\"",
                "vimeo" => " allow=\"autoplay; fullscreen; picture-in-picture; clipboard-write; encrypted-media; web-share\" referrerpolicy=\"strict-origin-when-cross-origin\"",
                "spotify" => " allow=\"autoplay; clipboard-write; encrypted-media; fullscreen; picture-in-picture\"",
                "soundcloud" => " allow=\"autoplay; encrypted-media\"",
                "mixcloud" => " allow=\"encrypted-media; fullscreen; autoplay; idle-detection; speaker-selection; web-share\"",
                "ted" => " allow=\"autoplay; fullscreen; encrypted-media; picture-in-picture\" referrerpolicy=\"strict-origin-when-cross-origin\"",
                "dailymotion" => " allow=\"autoplay; fullscreen; picture-in-picture; web-share\" referrerpolicy=\"strict-origin-when-cross-origin\"",
                "videopress" => " allow=\"autoplay; clipboard-write; presentation\"",
                _ => "",
            };
            var html = new Html(
                $"<iframe src=\"{Html.Escape(provider.Player(id))}\"{size} loading=\"lazy\" allowfullscreen scrolling=\"no\" frameborder=\"0\" title=\"{Html.Escape(title)}\"{playerOptions}></iframe>");
            return new EmbedResult(provider.Name, html, title, provider.Canonical(id)) { BackgroundPlayerUrl = provider.BackgroundPlayer?.Invoke(id) };
        }

        return null;
    }

    private static string? Capture(Regex pattern, string url)
    {
        var match = pattern.Match(url);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? YouTubeAddress(string url)
    {
        var match = YouTube().Match(url);
        if (match.Success)
        {
            var videoId = match.Groups["id"].Value;
            return match.Groups["route"].Success ? match.Groups["route"].Value.ToLowerInvariant() + "/" + videoId : videoId;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var playlist) || playlist.Scheme is not ("http" or "https") ||
            !playlist.IsDefaultPort || playlist.UserInfo.Length != 0 || url.Contains('\\', StringComparison.Ordinal) ||
            playlist.Host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com") || playlist.AbsolutePath.TrimEnd('/') != "/playlist")
        {
            return null;
        }

        var query = QueryHelpers.ParseQuery(playlist.Query);
        return query.TryGetValue("list", out var value) && value.Count == 1 && value[0] is { } id && YouTubeListId().IsMatch(id)
            ? "playlist/" + id : null;
    }

    private static string YouTubeShareAddress(string address)
    {
        var slash = address.IndexOf('/');
        if (slash < 0)
            return $"https://www.youtube.com/watch?v={address}";
        return address.StartsWith("playlist/", StringComparison.Ordinal) ? $"https://www.youtube.com/playlist?list={address[(slash + 1)..]}"
            : $"https://www.youtube.com/{address}";
    }

    private static string YouTubePlayer(string address)
    {
        var id = address[(address.IndexOf('/') + 1)..];
        return address.StartsWith("playlist/", StringComparison.Ordinal) ? $"https://www.youtube-nocookie.com/embed/videoseries?list={id}"
            : $"https://www.youtube-nocookie.com/embed/{id}";
    }

    private static string YouTubeBackgroundPlayer(string address)
    {
        const string options = "autoplay=1&mute=1&loop=1&controls=0&showinfo=0&modestbranding=1&playsinline=1&rel=0";
        var player = YouTubePlayer(address);
        return address.StartsWith("playlist/", StringComparison.Ordinal) ? player + "&" + options
            : $"{player}?{options}&playlist={address[(address.IndexOf('/') + 1)..]}";
    }

    internal static EmbedPlayback TikTokPlayback(string url) => new(url, TikTokWidth, TikTokHeight, "video");

    internal static bool IsYouTubeVariant(string url) => YouTubeAddress(url)?.Contains('/', StringComparison.Ordinal) == true;

    private static string? VimeoAddress(string url)
    {
        if (Vimeo().Match(url) is not { Success: true } match)
            return null;

        var hash = match.Groups["hash"].Value;
        var query = QueryHelpers.ParseQuery(match.Groups["query"].Value);
        if (query.TryGetValue("h", out var value))
        {
            var supplied = value.ToString();
            if (!VimeoHash().IsMatch(supplied) || (hash.Length != 0 && !string.Equals(hash, supplied, StringComparison.Ordinal)))
                return null;
            hash = supplied;
        }

        var id = match.Groups["id"].Value;
        return hash.Length == 0 ? id : id + "/" + hash;
    }

    private static string VimeoPlayer(string address)
    {
        var separator = address.IndexOf('/');
        return separator < 0 ? $"https://player.vimeo.com/video/{address}?dnt=1"
            : $"https://player.vimeo.com/video/{address[..separator]}?h={address[(separator + 1)..]}&dnt=1";
    }

    private static string? TedAddress(string url)
    {
        if (Ted().Match(url) is not { Success: true } match)
            return null;

        var language = match.Groups["language"].Success ? match.Groups["language"].Value
            : QueryHelpers.ParseQuery(match.Groups["query"].Value).GetValueOrDefault("language").ToString();
        var slug = match.Groups["slug"].Value;
        return TedLanguage().IsMatch(language) && !string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)
            ? language.ToLowerInvariant() + "/" + slug : slug;
    }

    private static string TedShareAddress(string address)
    {
        const string prefix = "https://www.ted.com/talks/";
        var separator = address.IndexOf('/');
        return separator < 0 ? prefix + address : $"{prefix}{address[(separator + 1)..]}?language={address[..separator]}";
    }

    internal static bool IsMixcloudShow(string url) => Mixcloud().Match(url).Groups["show"].Success;

    private static string MixcloudShareAddress(string address) => $"https://www.mixcloud.com/{address}/";

    private static string MixcloudPlayer(string address)
    {
        var encoded = Uri.EscapeDataString(MixcloudShareAddress(address));
        return address.Contains('/') ? $"https://www.mixcloud.com/widget/iframe/?feed={encoded}&hide_cover=1"
            : $"https://www.mixcloud.com/widget/follow/?u={encoded}";
    }

    private static string? DailymotionAddress(string url)
    {
        if (Dailymotion().Match(url) is not { Success: true } match)
            return null;

        var query = QueryHelpers.ParseQuery(match.Groups["query"].Value);
        var options = new Dictionary<string, string?>();
        foreach (var key in new[] { "video", "playlist" })
        {
            if (!query.TryGetValue(key, out var id))
                continue;
            if (!DailymotionId().IsMatch(id.ToString()))
                return null;
            options[key] = id.ToString();
        }
        if (options.Count == 0)
            return null;

        if (uint.TryParse(query.GetValueOrDefault("startTime").ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var startTime))
            options["startTime"] = startTime.ToString(CultureInfo.InvariantCulture);
        foreach (var key in new[] { "mute", "loop" })
        {
            if (bool.TryParse(query.GetValueOrDefault(key).ToString(), out var enabled))
                options[key] = enabled ? "true" : "false";
        }
        return QueryHelpers.AddQueryString(match.Groups["player"].Value + ".html", options);
    }

    internal static string VideoPressPlayer(string address, bool highDefinition)
    {
        var separator = address.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"https://video.wordpress.com/embed/{address.Replace("autoplay=", "autoPlay=", StringComparison.Ordinal)}{separator}hd={(highDefinition ? 1 : 0)}&cover=1";
    }

    private static string? VideoPressAddress(string url)
    {
        if (VideoPress().Match(url) is not { Success: true } match)
            return null;

        var address = match.Groups[1].Value;
        var query = QueryHelpers.ParseQuery(match.Groups[2].Value);
        if (int.TryParse(query.GetValueOrDefault("at"), NumberStyles.None, CultureInfo.InvariantCulture, out var at) && at > 0)
            address = QueryHelpers.AddQueryString(address, "at", at.ToString(CultureInfo.InvariantCulture));
        if (query.GetValueOrDefault("autoplay").ToString() is "1" or "true")
            address = QueryHelpers.AddQueryString(address, "autoplay", "1");
        if (query.GetValueOrDefault("loop").ToString() is "1" or "true")
            address = QueryHelpers.AddQueryString(address, "loop", "1");
        return address;
    }

    // BV 号是固定 10 位的字母数字（av 号与分 P 参数不收）
    [GeneratedRegex(@"^https?://(?:www\.|m\.)?bilibili\.com/video/(BV[0-9A-Za-z]{10})(?:[/?#].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bilibili();

    // watch?v=、youtu.be/、shorts/ 三种写法，ID 固定 11 位
    [GeneratedRegex(@"\Ahttps?://(?:(?:www\.|m\.)?youtube\.com/(?:watch\?(?:[^#]*&)?v=|(?<route>shorts|live)/)|youtu\.be/)(?<id>[A-Za-z0-9_-]{11})(?:[/?&#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YouTube();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{10,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeListId();

    [GeneratedRegex(@"\Ahttps?://(?:www\.)?tiktok\.com/(@[a-z0-9._]{2,24}/video/[0-9]{19})/?(?:[?#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TikTok();

    // 分享页尾部和播放器 h 参数都可能携带非公开视频所需的哈希。
    [GeneratedRegex(@"\Ahttps?://(?:www\.|player\.)?vimeo\.com/(?:video/)?(?<id>[0-9]{6,12})(?:/(?<hash>[a-z0-9]{6,32}))?/?(?<query>\?[^#]*)?(?:#.*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Vimeo();

    [GeneratedRegex(@"\A[a-z0-9]{6,32}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VimeoHash();

    [GeneratedRegex(@"^https?://(?:open|play)\.spotify\.com/(?:intl-[a-z]{2}/)?(?:embed/)?((?:track|episode|show|album|artist|playlist)/[A-Za-z0-9]{22})(?:[/?#].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Spotify();

    [GeneratedRegex(@"^https?://(?:www\.|m\.)?soundcloud\.com/([a-z0-9_-]{1,100}(?:/(?:sets/)?[a-z0-9_-]{1,100})?)/?(?:[?#].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SoundCloud();

    [GeneratedRegex(@"\Ahttps?://(?:www\.)?mixcloud\.com/([a-z0-9_-]{1,100}(?:/(?<show>[a-z0-9_-]{1,160}))?)/?(?:[?#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Mixcloud();

    [GeneratedRegex(@"\Ahttps?://(?:www\.|embed\.)?ted\.com/talks/(?:lang/(?<language>" + TedLanguagePattern + @")/)?(?<slug>[a-z0-9_-]{1,160})/?(?<query>\?[^#]*)?(?:#.*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ted();

    [GeneratedRegex(@"\A" + TedLanguagePattern + @"\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TedLanguage();

    // 旧的无 Player ID 地址会被提供者拒绝，只使用作者提供的有效播放器入口。
    [GeneratedRegex(@"\Ahttps://geo\.dailymotion\.com/player/(?<player>[a-z0-9]{1,20})\.html(?<query>\?[^#]+)(?:#.*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Dailymotion();

    [GeneratedRegex(@"\A[a-z0-9]{1,32}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DailymotionId();

    [GeneratedRegex(@"\Ahttps?://(?:videopress\.com/v|(?:videopress\.com|video\.wordpress\.com)/embed)/([a-z0-9]{8})/?(\?[^#]*)?(?:#.*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VideoPress();

    [GeneratedRegex(@"\Ahttps?://pca\.st/(?:embed/)?([a-z0-9]{4,16})/?(?:[?#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PocketCasts();
}
