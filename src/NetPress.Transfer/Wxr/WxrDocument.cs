using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetPress.Transfer.Wxr;

/// <summary>WXR 用到的命名空间。</summary>
internal static class WxrNamespaces
{
    /// <summary>NetPress 导出时写的 WXR 版本（WordPress 现行版本）。</summary>
    public const string Version = "1.2";

    public static readonly XNamespace Excerpt = "http://wordpress.org/export/1.2/excerpt/";
    public static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";
    public static readonly XNamespace Wfw = "http://wellformedweb.org/CommentAPI/";
    public static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    public static readonly XNamespace Wp = "http://wordpress.org/export/1.2/";

    /// <summary>WordPress 各版导出的 <c>wp</c> 命名空间前缀（1.0 / 1.1 / 1.2）。</summary>
    public const string WpPrefix = "http://wordpress.org/export/";

    /// <summary>自定义字段：正文区块树 JSON（NetPress 之间往返时一字不差）。</summary>
    public const string BlocksMeta = "_netpress_blocks";
    public const string BodyProjectionMeta = "_netpress_body_projection";
    /// <summary>WordPress 的文章级脚注 JSON 数组。</summary>
    public const string FootnotesMeta = "footnotes";

    /// <summary>自定义字段：字段值 JSON。</summary>
    public const string FieldsMeta = "_netpress_fields";

    /// <summary>自定义字段：用户指定的模板名。</summary>
    public const string TemplateMeta = "_netpress_template";

    /// <summary>WordPress 的特色图 ID。</summary>
    public const string ThumbnailMeta = "_thumbnail_id";

    /// <summary>NetPress 的外部特色图地址。</summary>
    public const string FeaturedImageUrlMeta = "_netpress_featured_image_url";

    /// <summary>NetPress 的外部特色图替代文本。</summary>
    public const string FeaturedImageAltMeta = "_netpress_featured_image_alt";

    /// <summary>WordPress FIFU 插件的外部特色图地址（导入兼容）。</summary>
    public const string FifuImageUrlMeta = "fifu_image_url";

    /// <summary>WordPress FIFU 插件的外部特色图替代文本（导入兼容）。</summary>
    public const string FifuImageAltMeta = "fifu_image_alt";

    /// <summary>WordPress 样板的同步状态（不同步的是 <c>unsynced</c>，同步的没有这一项）。</summary>
    public const string PatternSyncMeta = "wp_pattern_sync_status";

    /// <summary>WordPress 附件的相对路径。</summary>
    public const string AttachedFileMeta = "_wp_attached_file";

    /// <summary>WordPress 附件的替代文本。</summary>
    public const string AltMeta = "_wp_attachment_image_alt";

    /// <summary>WordPress 的页面模板。</summary>
    public const string PageTemplateMeta = "_wp_page_template";

    /// <summary>WordPress 日期的写法。</summary>
    public const string DateFormat = "yyyy-MM-dd HH:mm:ss";
}

/// <summary><c>wp:author</c>。</summary>
internal sealed record WxrAuthorRecord(long Id, string Login, string? Email, string DisplayName);

/// <summary><c>wp:category</c> / <c>wp:tag</c> / <c>wp:term</c>：一个术语。</summary>
internal sealed record WxrTermRecord(long SourceId, string Taxonomy, string Slug, string Name, string? ParentSlug, string? Description);

/// <summary><c>item</c> 上挂的一个术语（<c>category domain="…" nicename="…"</c>）。</summary>
internal sealed record WxrItemTerm(string Domain, string Slug, string Name);

/// <summary><c>wp:postmeta</c>。</summary>
internal sealed record WxrMeta(string Key, string Value);

/// <summary><c>wp:comment</c>。</summary>
internal sealed record WxrComment
{
    public long Id { get; init; }

    public string Author { get; init; } = "";

    public string? Email { get; init; }

    public string? Url { get; init; }

    public string? Ip { get; init; }

    public DateTimeOffset? Date { get; init; }

    public string Content { get; init; } = "";

    /// <summary><c>1</c> / <c>0</c> / <c>spam</c> / <c>trash</c>。</summary>
    public string Approved { get; init; } = "1";

    /// <summary>空或 <c>comment</c> 是普通评论；<c>pingback</c> / <c>trackback</c> 另算。</summary>
    public string Type { get; init; } = "";

    public long Parent { get; init; }

    public long UserId { get; init; }

    public IReadOnlyList<WxrMeta> Meta { get; init; } = [];
}

/// <summary><c>item</c>。</summary>
internal sealed record WxrItem
{
    public string Title { get; init; } = "";

    public string? Link { get; init; }

    public string? Creator { get; init; }

    public string? Guid { get; init; }

    public string Content { get; init; } = "";

    public bool HasContent { get; init; }

    public string? Excerpt { get; init; }

    public long Id { get; init; }

    public DateTimeOffset? Date { get; init; }

    public DateTimeOffset? Modified { get; init; }

    public bool? CommentsOpen { get; init; }

    public string? Slug { get; init; }

    public string Status { get; init; } = "publish";

    public long Parent { get; init; }

    public int MenuOrder { get; init; }

    public string Type { get; init; } = "post";

    public string? Password { get; init; }

    public bool Sticky { get; init; }

    public string? AttachmentUrl { get; init; }

    public IReadOnlyList<WxrItemTerm> Terms { get; init; } = [];

    public IReadOnlyList<WxrMeta> Meta { get; init; } = [];

    public IReadOnlyList<WxrComment> Comments { get; init; } = [];

    /// <summary>某个自定义字段的值；没有为 <see langword="null"/>。</summary>
    public string? MetaValue(string key) => Meta.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.Ordinal))?.Value;
}

/// <summary>第一遍流式扫描记录的轻量内容链接索引（用于恢复站内嵌入目标）。</summary>
internal readonly record struct WxrItemLinkRef(long Id, string Type, string Link);

/// <summary>第一遍流式扫描结果：完整校验 XML 至 EOF，并只保留头部、作者、术语、计数与轻量索引，不驻留正文和评论体。</summary>
internal sealed record WxrScanResult
{
    public string? Title { get; init; }

    public string? Link { get; init; }

    public string? BaseSiteUrl { get; init; }

    public string? Version { get; init; }

    public IReadOnlyList<WxrAuthorRecord> Authors { get; init; } = [];

    public IReadOnlyList<string> CreatorLogins { get; init; } = [];

    public IReadOnlyList<WxrTermRecord> Terms { get; init; } = [];

    public IReadOnlyList<WxrItemTerm> InlineTerms { get; init; } = [];

    public IReadOnlyList<WxrItemLinkRef> ItemLinks { get; init; } = [];

    public IReadOnlySet<long> AmbiguousIds { get; init; } = new HashSet<long>();

    public IReadOnlySet<int> AttachmentIndexes { get; init; } = new HashSet<int>();

    public IReadOnlySet<int> PatternIndexes { get; init; } = new HashSet<int>();

    public int Posts { get; init; }

    public int Pages { get; init; }

    public int Attachments { get; init; }

    public int Others { get; init; }

    public int TotalComments { get; init; }

    public int ItemCount => Posts + Pages + Attachments + Others;
}

/// <summary>
/// 两遍流式 WXR 数据源：可定位流原地回卷，不可定位流先落入请求级临时文件并在释放时删除。
/// 禁止 DTD，解除整文档 64M 字符上限，改为单条 <c>&lt;item&gt;</c> 字符限额，避免大文件被误拒或 OOM。
/// </summary>
internal sealed class WxrSource : IAsyncDisposable
{
    private const long MaxCharactersPerItem = 16_000_000;
    private const long MaxHeaderElementCharacters = 1_000_000;

    private readonly Stream _stream;
    private readonly long _startPosition;
    private readonly bool _ownsStream;
    private readonly string? _tempPath;
    private readonly TimeZoneInfo _zone;

    private WxrSource(Stream stream, long startPosition, bool ownsStream, string? tempPath, TimeZoneInfo zone)
    {
        _stream = stream;
        _startPosition = startPosition;
        _ownsStream = ownsStream;
        _tempPath = tempPath;
        _zone = zone;
    }

    public static async Task<WxrSource> OpenAsync(Stream input, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(zone);
        if (input.CanSeek)
        {
            return new WxrSource(input, input.Position, ownsStream: false, tempPath: null, zone);
        }

        var path = Path.Combine(Path.GetTempPath(), $"netpress-wxr-{Guid.NewGuid():N}.tmp");
        FileStream? temp = null;
        try
        {
            temp = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await input.CopyToAsync(temp, cancellationToken).ConfigureAwait(false);
            await temp.FlushAsync(cancellationToken).ConfigureAwait(false);
            temp.Position = 0;
            return new WxrSource(temp, 0, ownsStream: true, tempPath: path, zone);
        }
        catch
        {
            if (temp is not null)
            {
                await temp.DisposeAsync().ConfigureAwait(false);
            }
            TryDeleteTemp(path);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_ownsStream)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
            if (_tempPath is not null)
            {
                TryDeleteTemp(_tempPath);
            }
        }
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 文件已随 DeleteOnClose 清理或被系统释放。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>单遍流式扫描并校验至 EOF（可直接作用于不可定位流，供 <c>InspectAsync</c> 零落盘复用）。</summary>
    public static Task<WxrScanResult> ScanStreamAsync(Stream stream, TimeZoneInfo zone, CancellationToken cancellationToken) =>
        ScanInternalAsync(stream, zone, cancellationToken);

    /// <summary>第一遍扫描并校验整份 XML 至 EOF；任一位置语法损坏都在任何数据库写入前抛出 <see cref="WxrFormatException"/>。</summary>
    public Task<WxrScanResult> ScanAsync(CancellationToken cancellationToken)
    {
        _stream.Position = _startPosition;
        return ScanInternalAsync(_stream, _zone, cancellationToken);
    }

    /// <summary>按第一遍得到的序号集合流式逐条读取命中的 <c>&lt;item&gt;</c>；未命中的条目直接跳过，不分配正文或评论对象。</summary>
    public async IAsyncEnumerable<(int Index, WxrItem Item)> ReadItemsAsync(Func<int, bool> includeIndex, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(includeIndex);
        _stream.Position = _startPosition;
        using var reader = XmlReader.Create(_stream, CreateReaderSettings());
        var (wpNs, excerptNs, contentNs, dcNs) = await MoveToChannelAsync(reader, cancellationToken).ConfigureAwait(false);
        var channelDepth = reader.Depth;
        var itemIndex = 0;
        if (reader.IsEmptyElement)
        {
            yield break;
        }

        while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == channelDepth)
            {
                break;
            }
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != channelDepth + 1)
            {
                continue;
            }
            if (reader.NamespaceURI.Length == 0 && reader.LocalName == "item")
            {
                var currentIndex = itemIndex++;
                if (includeIndex(currentIndex))
                {
                    var item = await ReadItemAsync(reader, wpNs, excerptNs, contentNs, dcNs, _zone, cancellationToken).ConfigureAwait(false);
                    yield return (currentIndex, item);
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        Async = true,
        IgnoreProcessingInstructions = true,
        IgnoreComments = true,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = 0,
        CloseInput = false,
    };

    private static async Task<WxrScanResult> ScanInternalAsync(Stream stream, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        _ = zone;
        using var reader = XmlReader.Create(stream, CreateReaderSettings());
        var (wpNs, _, _, dcNs) = await MoveToChannelAsync(reader, cancellationToken).ConfigureAwait(false);
        var channelDepth = reader.Depth;

        string? title = null;
        string? link = null;
        string? baseSiteUrl = null;
        string? version = null;
        var authors = new List<WxrAuthorRecord>();
        var creatorSet = new HashSet<string>(StringComparer.Ordinal);
        var creatorLogins = new List<string>();
        var terms = new List<WxrTermRecord>();
        var inlineTermSet = new HashSet<WxrItemTerm>();
        var inlineTerms = new List<WxrItemTerm>();
        var itemLinks = new List<WxrItemLinkRef>();
        var seenIds = new HashSet<long>();
        var ambiguousIds = new HashSet<long>();
        var attachmentIndexes = new HashSet<int>();
        var patternIndexes = new HashSet<int>();
        var counts = new ScanCounts();
        var itemIndex = 0;

        if (!reader.IsEmptyElement)
        {
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == channelDepth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != channelDepth + 1)
                {
                    continue;
                }

                var ns = reader.NamespaceURI;
                var local = reader.LocalName;
                if (ns.Length == 0)
                {
                    if (local == "title")
                    {
                        var text = await ReadInnerTextAsync(reader, new CharacterBudget(MaxHeaderElementCharacters), cancellationToken).ConfigureAwait(false);
                        title ??= Text(text);
                    }
                    else if (local == "link")
                    {
                        var text = await ReadInnerTextAsync(reader, new CharacterBudget(MaxHeaderElementCharacters), cancellationToken).ConfigureAwait(false);
                        link ??= Text(text);
                    }
                    else if (local == "item")
                    {
                        var currentIndex = itemIndex++;
                        await ScanItemAsync(reader, wpNs, dcNs, currentIndex, creatorSet, creatorLogins, inlineTermSet, inlineTerms, itemLinks, seenIds, ambiguousIds, attachmentIndexes, patternIndexes, counts, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                    }
                }
                else if (ns == wpNs)
                {
                    if (local == "base_site_url")
                    {
                        var text = await ReadInnerTextAsync(reader, new CharacterBudget(MaxHeaderElementCharacters), cancellationToken).ConfigureAwait(false);
                        baseSiteUrl ??= Text(text);
                    }
                    else if (local == "wxr_version")
                    {
                        var text = await ReadInnerTextAsync(reader, new CharacterBudget(MaxHeaderElementCharacters), cancellationToken).ConfigureAwait(false);
                        version ??= Text(text);
                    }
                    else if (local == "author")
                    {
                        if (await ReadAuthorAsync(reader, wpNs, cancellationToken).ConfigureAwait(false) is { } author)
                        {
                            authors.Add(author);
                        }
                    }
                    else if (local is "category" or "tag" or "term")
                    {
                        terms.Add(await ReadTermAsync(reader, wpNs, local, cancellationToken).ConfigureAwait(false));
                    }
                    else
                    {
                        await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // 继续读至真正 EOF，确保 channel / rss 尾部截断或损坏 XML 在任何写库动作前失败。
        while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
        {
        }

        return new WxrScanResult
        {
            Title = title,
            Link = link,
            BaseSiteUrl = baseSiteUrl ?? link,
            Version = version,
            Authors = authors,
            CreatorLogins = creatorLogins,
            Terms = terms,
            InlineTerms = inlineTerms,
            ItemLinks = itemLinks,
            AmbiguousIds = ambiguousIds,
            AttachmentIndexes = attachmentIndexes,
            PatternIndexes = patternIndexes,
            Posts = counts.Posts,
            Pages = counts.Pages,
            Attachments = counts.Attachments,
            Others = counts.Others,
            TotalComments = counts.TotalComments,
        };
    }

    private static async Task<(string WpNs, string ExcerptNs, string ContentNs, string DcNs)> MoveToChannelAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        try
        {
            await reader.MoveToContentAsync().ConfigureAwait(false);
        }
        catch (XmlException ex)
        {
            throw new WxrFormatException("文件不是合法的 XML：" + ex.Message, ex);
        }

        if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "rss")
        {
            throw new WxrFormatException("文件不是 WordPress 导出文件（WXR）：没有 rss/channel。");
        }

        string? wpNs = null;
        string? excerptNs = null;
        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.Prefix == "xmlns" || (reader.Prefix.Length == 0 && reader.LocalName == "xmlns"))
                {
                    var value = reader.Value;
                    if (value.StartsWith(WxrNamespaces.WpPrefix, StringComparison.Ordinal))
                    {
                        if (value.Contains("/excerpt/", StringComparison.Ordinal))
                        {
                            excerptNs ??= value;
                        }
                        else
                        {
                            wpNs ??= value;
                        }
                    }
                }
            }
            reader.MoveToElement();
        }

        if (reader.IsEmptyElement)
        {
            throw new WxrFormatException("文件不是 WordPress 导出文件（WXR）：没有 rss/channel。");
        }

        var rssDepth = reader.Depth;
        var foundChannel = false;
        while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == rssDepth)
            {
                break;
            }
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == rssDepth + 1)
            {
                if (reader.NamespaceURI.Length == 0 && reader.LocalName == "channel")
                {
                    foundChannel = true;
                    break;
                }
                await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
            }
        }

        if (!foundChannel)
        {
            throw new WxrFormatException("文件不是 WordPress 导出文件（WXR）：没有 rss/channel。");
        }

        if (wpNs is null)
        {
            throw new WxrFormatException("文件不是 WordPress 导出文件（WXR）：没有 wordpress.org/export 命名空间。");
        }

        return (wpNs, excerptNs ?? WxrNamespaces.Excerpt.NamespaceName, WxrNamespaces.Content.NamespaceName, WxrNamespaces.Dc.NamespaceName);
    }

    private sealed class ScanCounts
    {
        public int Posts;
        public int Pages;
        public int Attachments;
        public int Others;
        public int TotalComments;
    }

    private sealed class CharacterBudget(long remaining)
    {
        private long _remaining = remaining;

        public void Consume(int count)
        {
            _remaining -= count;
            if (_remaining < 0)
            {
                throw new WxrFormatException("单条 WXR 内容超过允许的最大字符数限制。");
            }
        }
    }

    private static async Task ScanItemAsync(
        XmlReader reader,
        string wpNs,
        string dcNs,
        int itemIndex,
        HashSet<string> creatorSet,
        List<string> creatorLogins,
        HashSet<WxrItemTerm> inlineTermSet,
        List<WxrItemTerm> inlineTerms,
        List<WxrItemLinkRef> itemLinks,
        HashSet<long> seenIds,
        HashSet<long> ambiguousIds,
        HashSet<int> attachmentIndexes,
        HashSet<int> patternIndexes,
        ScanCounts counts,
        CancellationToken cancellationToken)
    {
        var budget = new CharacterBudget(MaxCharactersPerItem);
        string? link = null;
        string? creator = null;
        string? postIdRaw = null;
        string? postTypeRaw = null;
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }

                var ns = reader.NamespaceURI;
                var local = reader.LocalName;
                if (ns.Length == 0)
                {
                    if (local == "link")
                    {
                        var text = await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                        link ??= Text(text);
                    }
                    else if (local == "category")
                    {
                        var domain = reader.GetAttribute("domain") ?? "category";
                        var nicename = reader.GetAttribute("nicename") ?? "";
                        var name = (await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false)).Trim();
                        if (nicename.Length > 0 || name.Length > 0)
                        {
                            var entry = new WxrItemTerm(domain, nicename, name);
                            if (inlineTermSet.Add(entry))
                            {
                                inlineTerms.Add(entry);
                            }
                        }
                    }
                    else
                    {
                        await SkipElementCountingBudgetAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                    }
                }
                else if (ns == dcNs && local == "creator")
                {
                    var text = await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                    creator ??= Text(text);
                }
                else if (ns == wpNs)
                {
                    if (local == "post_id")
                    {
                        var text = await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                        postIdRaw ??= text;
                    }
                    else if (local == "post_type")
                    {
                        var text = await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                        postTypeRaw ??= text;
                    }
                    else if (local == "comment")
                    {
                        counts.TotalComments++;
                        await SkipElementCountingBudgetAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await SkipElementCountingBudgetAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    await SkipElementCountingBudgetAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var type = Text(postTypeRaw) ?? "post";
        var id = Long(postIdRaw);
        if (id > 0 && !seenIds.Add(id))
        {
            ambiguousIds.Add(id);
        }
        if (!string.IsNullOrEmpty(creator) && creatorSet.Add(creator))
        {
            creatorLogins.Add(creator);
        }
        if (!string.IsNullOrEmpty(link))
        {
            itemLinks.Add(new WxrItemLinkRef(id, type, link));
        }

        switch (type)
        {
            case "post":
                counts.Posts++;
                break;
            case "page":
                counts.Pages++;
                break;
            case "attachment":
                counts.Attachments++;
                attachmentIndexes.Add(itemIndex);
                break;
            default:
                counts.Others++;
                if (type == TaxonomyNames.WordPressPattern)
                {
                    patternIndexes.Add(itemIndex);
                }
                break;
        }
    }

    private static async Task<WxrAuthorRecord?> ReadAuthorAsync(XmlReader reader, string wpNs, CancellationToken cancellationToken)
    {
        var budget = new CharacterBudget(MaxHeaderElementCharacters);
        string? idRaw = null;
        string? loginRaw = null;
        string? emailRaw = null;
        string? displayNameRaw = null;
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }
                if (reader.NamespaceURI == wpNs)
                {
                    switch (reader.LocalName)
                    {
                        case "author_id":
                            idRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "author_login":
                            loginRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "author_email":
                            emailRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "author_display_name":
                            displayNameRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        default:
                            await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var login = Text(loginRaw) ?? "";
        if (login.Length == 0)
        {
            return null;
        }

        return new WxrAuthorRecord(Long(idRaw), login, Text(emailRaw), Text(displayNameRaw) ?? login);
    }

    private static async Task<WxrTermRecord> ReadTermAsync(XmlReader reader, string wpNs, string kind, CancellationToken cancellationToken)
    {
        var budget = new CharacterBudget(MaxHeaderElementCharacters);
        string? idRaw = null;
        string? taxonomyRaw = null;
        string? slugRaw = null;
        string? nameRaw = null;
        string? parentRaw = null;
        string? descriptionRaw = null;
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }
                if (reader.NamespaceURI == wpNs)
                {
                    switch (reader.LocalName)
                    {
                        case "term_id":
                            idRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "term_taxonomy":
                            taxonomyRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "category_nicename":
                        case "tag_slug":
                        case "term_slug":
                            slugRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "cat_name":
                        case "tag_name":
                        case "term_name":
                            nameRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "category_parent":
                        case "term_parent":
                            parentRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "category_description":
                        case "tag_description":
                        case "term_description":
                            descriptionRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        default:
                            await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var taxonomy = kind switch
        {
            "category" => "category",
            "tag" => "post_tag",
            _ => Text(taxonomyRaw) ?? "",
        };
        return new WxrTermRecord(Long(idRaw), taxonomy, Text(slugRaw) ?? "", Text(nameRaw) ?? "", kind == "tag" ? null : Text(parentRaw), Text(descriptionRaw));
    }

    private static async Task<WxrItem> ReadItemAsync(XmlReader reader, string wpNs, string excerptNs, string contentNs, string dcNs, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var budget = new CharacterBudget(MaxCharactersPerItem);
        string? titleRaw = null;
        string? linkRaw = null;
        string? creatorRaw = null;
        string? guidRaw = null;
        string? contentRaw = null;
        var hasContent = false;
        string? excerptRaw = null;
        string? postIdRaw = null;
        string? postDateRaw = null;
        string? postDateGmtRaw = null;
        string? postModifiedRaw = null;
        string? postModifiedGmtRaw = null;
        string? commentStatusRaw = null;
        string? postNameRaw = null;
        string? statusRaw = null;
        string? parentRaw = null;
        string? menuOrderRaw = null;
        string? typeRaw = null;
        string? passwordRaw = null;
        string? stickyRaw = null;
        string? attachmentUrlRaw = null;
        var terms = new List<WxrItemTerm>();
        var meta = new List<WxrMeta>();
        var comments = new List<WxrComment>();

        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }

                var ns = reader.NamespaceURI;
                var local = reader.LocalName;
                if (ns.Length == 0)
                {
                    switch (local)
                    {
                        case "title":
                            titleRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "link":
                            linkRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "guid":
                            guidRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "category":
                            var domain = reader.GetAttribute("domain") ?? "category";
                            var nicename = reader.GetAttribute("nicename") ?? "";
                            var name = (await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false)).Trim();
                            if (nicename.Length > 0 || name.Length > 0)
                            {
                                terms.Add(new WxrItemTerm(domain, nicename, name));
                            }
                            break;
                        default:
                            await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
                else if (ns == contentNs && local == "encoded")
                {
                    if (!hasContent)
                    {
                        contentRaw = await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                        hasContent = true;
                    }
                    else
                    {
                        await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                    }
                }
                else if (ns == excerptNs && local == "encoded")
                {
                    excerptRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                }
                else if (ns == dcNs && local == "creator")
                {
                    creatorRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                }
                else if (ns == wpNs)
                {
                    switch (local)
                    {
                        case "post_id":
                            postIdRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_date":
                            postDateRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_date_gmt":
                            postDateGmtRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_modified":
                            postModifiedRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_modified_gmt":
                            postModifiedGmtRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_status":
                            commentStatusRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_name":
                            postNameRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "status":
                            statusRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_parent":
                            parentRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "menu_order":
                            menuOrderRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_type":
                            typeRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "post_password":
                            passwordRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "is_sticky":
                            stickyRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "attachment_url":
                            attachmentUrlRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "postmeta":
                            var entry = await ReadMetaAsync(reader, wpNs, budget, cancellationToken).ConfigureAwait(false);
                            if (entry.Key.Length > 0)
                            {
                                meta.Add(entry);
                            }
                            break;
                        case "comment":
                            comments.Add(await ReadCommentAsync(reader, wpNs, zone, budget, cancellationToken).ConfigureAwait(false));
                            break;
                        default:
                            await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var type = Text(typeRaw) ?? "post";
        var commentStatus = Text(commentStatusRaw);
        return new WxrItem
        {
            Title = Text(titleRaw) ?? "",
            Link = Text(linkRaw),
            Creator = Text(creatorRaw),
            Guid = Text(guidRaw),
            Content = contentRaw ?? "",
            HasContent = hasContent,
            Excerpt = Text(excerptRaw),
            Id = Long(postIdRaw),
            Date = Date(postDateGmtRaw, postDateRaw, zone),
            Modified = Date(postModifiedGmtRaw, postModifiedRaw, zone),
            CommentsOpen = commentStatus is null
                ? type switch { "attachment" => null, "page" => false, _ => true }
                : !string.Equals(commentStatus, "closed", StringComparison.OrdinalIgnoreCase),
            Slug = Text(postNameRaw),
            Status = Text(statusRaw) ?? "publish",
            Parent = Long(parentRaw),
            MenuOrder = (int)Long(menuOrderRaw),
            Type = type,
            Password = Text(passwordRaw),
            Sticky = Long(stickyRaw) == 1,
            AttachmentUrl = Text(attachmentUrlRaw),
            Terms = terms,
            Meta = meta,
            Comments = comments,
        };
    }

    private static async Task<WxrComment> ReadCommentAsync(XmlReader reader, string wpNs, TimeZoneInfo zone, CharacterBudget budget, CancellationToken cancellationToken)
    {
        string? idRaw = null;
        string? authorRaw = null;
        string? emailRaw = null;
        string? urlRaw = null;
        string? ipRaw = null;
        string? dateRaw = null;
        string? dateGmtRaw = null;
        string? contentRaw = null;
        string? approvedRaw = null;
        string? typeRaw = null;
        string? parentRaw = null;
        string? userIdRaw = null;
        var meta = new List<WxrMeta>();

        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }
                if (reader.NamespaceURI == wpNs)
                {
                    switch (reader.LocalName)
                    {
                        case "comment_id":
                            idRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_author":
                            authorRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_author_email":
                            emailRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_author_url":
                            urlRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_author_IP":
                            ipRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_date":
                            dateRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_date_gmt":
                            dateGmtRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_content":
                            contentRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_approved":
                            approvedRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_type":
                            typeRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_parent":
                            parentRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "comment_user_id":
                            userIdRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                            break;
                        case "commentmeta":
                            meta.Add(await ReadMetaAsync(reader, wpNs, budget, cancellationToken).ConfigureAwait(false));
                            break;
                        default:
                            await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return new WxrComment
        {
            Id = Long(idRaw),
            Author = Text(authorRaw) ?? "",
            Email = Text(emailRaw),
            Url = Text(urlRaw),
            Ip = Text(ipRaw),
            Date = Date(dateGmtRaw, dateRaw, zone),
            Content = contentRaw ?? "",
            Approved = Text(approvedRaw) ?? "1",
            Type = Text(typeRaw) ?? "",
            Parent = Long(parentRaw),
            UserId = Long(userIdRaw),
            Meta = meta,
        };
    }

    private static async Task<WxrMeta> ReadMetaAsync(XmlReader reader, string wpNs, CharacterBudget budget, CancellationToken cancellationToken)
    {
        string? keyRaw = null;
        string? valueRaw = null;
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }
                if (reader.NamespaceURI == wpNs && reader.LocalName == "meta_key")
                {
                    keyRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                }
                else if (reader.NamespaceURI == wpNs && reader.LocalName == "meta_value")
                {
                    valueRaw ??= await ReadInnerTextAsync(reader, budget, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await SkipCurrentElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return new WxrMeta(keyRaw ?? "", valueRaw ?? "");
    }

    private static async Task<bool> ReadNextAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await reader.ReadAsync().ConfigureAwait(false);
        }
        catch (XmlException ex)
        {
            throw new WxrFormatException("文件不是合法的 XML：" + ex.Message, ex);
        }
    }

    private static async Task SkipCurrentElementAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var depth = reader.Depth;
        while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                return;
            }
        }
    }

    private static async Task SkipElementCountingBudgetAsync(XmlReader reader, CharacterBudget budget, CancellationToken cancellationToken)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var depth = reader.Depth;
        while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                return;
            }
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                var chunk = await reader.GetValueAsync().ConfigureAwait(false);
                budget.Consume(chunk.Length);
            }
        }
    }

    private static async Task<string> ReadInnerTextAsync(XmlReader reader, CharacterBudget budget, CancellationToken cancellationToken)
    {
        if (reader.IsEmptyElement)
        {
            return "";
        }

        var depth = reader.Depth;
        StringBuilder? sb = null;
        string? single = null;
        while (await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                var chunk = await reader.GetValueAsync().ConfigureAwait(false);
                budget.Consume(chunk.Length);
                if (sb is not null)
                {
                    sb.Append(chunk);
                }
                else if (single is null)
                {
                    single = chunk;
                }
                else
                {
                    sb = new StringBuilder(single.Length + chunk.Length);
                    sb.Append(single).Append(chunk);
                    single = null;
                }
            }
        }

        return sb?.ToString() ?? single ?? "";
    }

    private static string? Text(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static long Long(string? value) => long.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>先用 <c>_gmt</c>（UTC），没有就把本地时间按 <paramref name="zone"/> 换成 UTC；<c>0000-00-00 00:00:00</c> 是「没有」。</summary>
    private static DateTimeOffset? Date(string? gmt, string? local, TimeZoneInfo zone)
    {
        if (TryParse(gmt, out var utc))
        {
            return new DateTimeOffset(utc, TimeSpan.Zero);
        }

        if (TryParse(local, out var when))
        {
            var unspecified = DateTime.SpecifyKind(when, DateTimeKind.Unspecified);
            return new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified));
        }

        return null;

        static bool TryParse(string? text, out DateTime value)
        {
            value = default;
            var trimmed = text?.Trim();
            return !string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith("0000", StringComparison.Ordinal)
                && DateTime.TryParseExact(trimmed, WxrNamespaces.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out value);
        }
    }
}
