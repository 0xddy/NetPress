using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Themes;
using NetPress.Transfer.Html;

namespace NetPress.Transfer;

/// <summary>读取 WordPress.org 的核心与精选目录，转换成可编辑且与本地内容无关联的区块树。</summary>
internal sealed partial class WordPressPatternDirectory : IBlockPatternDirectory, IDisposable
{
    private const string DirectoryUrl = "https://api.wordpress.org/patterns/1.0/";
    private const string WordPressVersion = "7.1.3";
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan SuccessLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan FailureLifetime = TimeSpan.FromSeconds(5);
    private static readonly HtmlConvertOptions ForeignIds = new()
    {
        MapMediaId = static _ => null,
        MapContentId = static _ => null,
        MapTermId = static (_, _) => null,
        MapAuthorId = static _ => null,
        PreserveEmptyParagraphs = true,
    };

    private readonly ConcurrentDictionary<(string Locale, BlockPatternSource Source), Feed> _feeds = new();
    private readonly HtmlBlockConverter _converter;
    private readonly IBlockSanitizer? _sanitizer;
    private readonly TimeProvider _clock;
    private readonly ILogger<WordPressPatternDirectory> _logger;
    private readonly HttpClient _http;

    public WordPressPatternDirectory(HtmlBlockConverter converter, TimeProvider clock, ILogger<WordPressPatternDirectory> logger,
        ShellBuildContext shell, IThemeCatalog? themes = null, IBlockSanitizer? sanitizer = null)
        : this(converter, clock, logger, sanitizer, themes is not null && ThemeChains.Resolve(themes, shell.Descriptor.Theme)
            .Any(static theme => theme.Supports.Contains("wordpress-pattern-directory", StringComparer.Ordinal)), CreateClient())
    {
    }

    internal WordPressPatternDirectory(HtmlBlockConverter converter, TimeProvider clock, ILogger<WordPressPatternDirectory> logger,
        IBlockSanitizer? sanitizer, bool enabled, HttpClient http)
    {
        _converter = converter;
        _clock = clock;
        _logger = logger;
        _sanitizer = sanitizer;
        Enabled = enabled && sanitizer is not null;
        _http = http;
    }

    public bool Enabled { get; }

    public async ValueTask<IReadOnlyList<BlockPattern>> GetPatternsAsync(string locale, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
            return [];

        cancellationToken.ThrowIfCancellationRequested();
        var language = string.IsNullOrEmpty(locale) ? "en_US" : locale.Replace('-', '_');
        var core = ReadFeed(language, BlockPatternSource.WordPressCore);
        var featured = ReadFeed(language, BlockPatternSource.WordPressFeatured);
        var feeds = await Task.WhenAll(core, featured).WaitAsync(cancellationToken).ConfigureAwait(false);

        // WordPress 核心后登记的同名项覆盖前一项，精选跳过核心及已登记的同名项。
        var registered = new Dictionary<string, BlockPattern>(StringComparer.Ordinal);
        foreach (var pattern in feeds[0])
            registered[pattern.Name] = pattern;
        foreach (var pattern in feeds[1])
        {
            if (!registered.ContainsKey("core/" + pattern.Name))
                registered.TryAdd(pattern.Name, pattern);
        }
        return [.. registered.Values];
    }

    private Task<IReadOnlyList<BlockPattern>> ReadFeed(string locale, BlockPatternSource source)
    {
        var key = (locale, source);
        if (!_feeds.TryGetValue(key, out var feed))
        {
            if (_feeds.Count >= 32)
            {
                _feeds.Clear();
            }

            feed = _feeds.GetOrAdd(key, static _ => new Feed());
        }
        lock (feed.Sync)
        {
            if (feed.Pending is null || feed.Pending.IsCompleted &&
                (!feed.Pending.IsCompletedSuccessfully || Volatile.Read(ref feed.ExpiresUtcTicks) <= _clock.GetUtcNow().UtcTicks))
            {
                feed.Pending = FetchAsync(feed, locale, source);
            }
            return feed.Pending;
        }
    }

    private async Task<IReadOnlyList<BlockPattern>> FetchAsync(Feed feed, string locale, BlockPatternSource source)
    {
        var filter = source == BlockPatternSource.WordPressCore ? "pattern-keywords=11" : "pattern-categories=26";
        var address = $"{DirectoryUrl}?page=1&per_page=100&order=desc&orderby=date&locale={Uri.EscapeDataString(locale)}&wp-version={WordPressVersion}&{filter}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new JsonException("WordPress pattern directory response must be an array.");

            var patterns = new List<BlockPattern>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (ReadPattern(item, source) is { } pattern)
                    patterns.Add(pattern);
            }
            Volatile.Write(ref feed.ExpiresUtcTicks, (_clock.GetUtcNow() + SuccessLifetime).UtcTicks);
            return patterns;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            FeedUnavailable(_logger, source, locale, error);
            Volatile.Write(ref feed.ExpiresUtcTicks, (_clock.GetUtcNow() + FailureLifetime).UtcTicks);
            return [];
        }
    }

    private BlockPattern? ReadPattern(JsonElement item, BlockPatternSource source)
    {
        var title = PlainText(Text(Property(item, "title"), "rendered"));
        var slug = Slug(title);
        var markup = Text(item, "pattern_content");
        if (slug.Length == 0 || string.IsNullOrWhiteSpace(markup))
            return null;

        var tree = _sanitizer!.Sanitize(_converter.Convert(markup, ForeignIds), new SanitizeContext(false));
        if (tree.IsEmpty)
            return null;

        var meta = Property(item, "meta");
        var width = Property(meta, "wpop_viewport_width");
        return new BlockPattern
        {
            Name = source == BlockPatternSource.WordPressCore ? "core/" + slug : slug,
            Source = source,
            Title = title,
            Description = PlainText(Text(meta, "wpop_description")),
            Categories = [.. Strings(Property(item, "category_slugs")).Select(static category => category switch
            {
                "buttons" => "call-to-action",
                "columns" => "text",
                "query" => "posts",
                _ => category,
            })],
            Keywords = [.. Text(meta, "wpop_keywords").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(PlainText)],
            BlockTypes = Strings(Property(meta, "wpop_block_types")),
            ViewportWidth = width.ValueKind == JsonValueKind.Number && width.TryGetInt32(out var pixels) && pixels > 0 ? pixels : null,
            Content = tree,
        };
    }

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static string Text(JsonElement item, string name) =>
        Property(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";

    private static string[] Strings(JsonElement array) => array.ValueKind == JsonValueKind.Array
        ? [.. array.EnumerateArray().Where(static value => value.ValueKind == JsonValueKind.String).Select(static value => PlainText(value.GetString()!)).Where(static value => value.Length != 0)]
        : [];

    private static string PlainText(string value) => Whitespace().Replace(Tags().Replace(WebUtility.HtmlDecode(value), ""), " ").Trim();

    private static string Slug(string title)
    {
        var normalized = string.Concat(title.Normalize(NormalizationForm.FormD).Where(static ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark));
        var text = NonSlug().Replace(normalized.ToLowerInvariant(), "");
        return Uri.EscapeDataString(Separators().Replace(text, "-").Trim('-')).ToLowerInvariant();
    }

    private static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => _http.Dispose();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[^\p{L}\p{N}\s_-]")]
    private static partial Regex NonSlug();

    [GeneratedRegex(@"[\s-]+")]
    private static partial Regex Separators();

    [LoggerMessage(Level = LogLevel.Debug, Message = "WordPress 样板目录 {Source}（{Locale}）暂不可用")]
    private static partial void FeedUnavailable(ILogger logger, BlockPatternSource source, string locale, Exception error);

    private sealed class Feed
    {
        internal readonly Lock Sync = new();
        internal Task<IReadOnlyList<BlockPattern>>? Pending;
        internal long ExpiresUtcTicks;
    }
}
