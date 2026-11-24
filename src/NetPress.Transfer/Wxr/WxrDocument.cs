using System.Globalization;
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

/// <summary>读进来的一份 WXR。</summary>
internal sealed record WxrDocument
{
    public string? Title { get; init; }

    public string? Link { get; init; }

    public string? BaseSiteUrl { get; init; }

    public string? Version { get; init; }

    /// <summary>频道里声明的时区偏移不在 WXR 里；没有 <c>_gmt</c> 的日期按这个时区解释（调用方给站点时区）。</summary>
    public IReadOnlyList<WxrAuthorRecord> Authors { get; init; } = [];

    public IReadOnlyList<WxrTermRecord> Terms { get; init; } = [];

    public IReadOnlyList<WxrItem> Items { get; init; } = [];

    /// <summary>
    /// 解析。只认 <c>rss/channel</c> 且带 <c>http://wordpress.org/export/</c> 命名空间的文件；DTD 一律禁止（上传来的文件不可信）。
    /// 没有 <c>_gmt</c> 的日期按 <paramref name="zone"/>（原站的本地时间；WXR 不带时区，只能按本站的时区解释）。
    /// </summary>
    /// <param name="stream">文件。</param>
    /// <param name="zone">本地日期用的时区。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文档。</returns>
    /// <exception cref="WxrFormatException">不是 WXR。</exception>
    public static async Task<WxrDocument> LoadAsync(Stream stream, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        XDocument xml;
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, Async = true, IgnoreProcessingInstructions = true, MaxCharactersFromEntities = 1024, MaxCharactersInDocument = 64_000_000 });
            xml = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
        }
        catch (XmlException ex)
        {
            throw new WxrFormatException("文件不是合法的 XML：" + ex.Message, ex);
        }

        var rss = xml.Root;
        if (rss is null || rss.Name.LocalName != "rss" || rss.Element("channel") is not { } channel)
        {
            throw new WxrFormatException("文件不是 WordPress 导出文件（WXR）：没有 rss/channel。");
        }

        var wp = rss.Attributes().Where(static a => a.IsNamespaceDeclaration && a.Value.StartsWith(WxrNamespaces.WpPrefix, StringComparison.Ordinal) && !a.Value.Contains("/excerpt/", StringComparison.Ordinal))
            .Select(static a => (XNamespace)a.Value)
            .FirstOrDefault() ?? throw new WxrFormatException("文件不是 WordPress 导出文件（WXR）：没有 wordpress.org/export 命名空间。");

        var excerpt = rss.Attributes().Where(static a => a.IsNamespaceDeclaration && a.Value.StartsWith(WxrNamespaces.WpPrefix, StringComparison.Ordinal) && a.Value.Contains("/excerpt/", StringComparison.Ordinal))
            .Select(static a => (XNamespace)a.Value)
            .FirstOrDefault() ?? WxrNamespaces.Excerpt;
        var content = WxrNamespaces.Content;
        var dc = WxrNamespaces.Dc;

        var authors = channel.Elements(wp + "author").Select(a => new WxrAuthorRecord(
            Long(a.Element(wp + "author_id")?.Value),
            Text(a.Element(wp + "author_login")?.Value) ?? "",
            Text(a.Element(wp + "author_email")?.Value),
            Text(a.Element(wp + "author_display_name")?.Value) ?? Text(a.Element(wp + "author_login")?.Value) ?? ""))
            .Where(static a => a.Login.Length > 0)
            .ToList();

        var terms = new List<WxrTermRecord>();
        foreach (var category in channel.Elements(wp + "category"))
        {
            terms.Add(new WxrTermRecord(Long(category.Element(wp + "term_id")?.Value), "category", Text(category.Element(wp + "category_nicename")?.Value) ?? "", Text(category.Element(wp + "cat_name")?.Value) ?? "", Text(category.Element(wp + "category_parent")?.Value), Text(category.Element(wp + "category_description")?.Value)));
        }

        foreach (var tag in channel.Elements(wp + "tag"))
        {
            terms.Add(new WxrTermRecord(Long(tag.Element(wp + "term_id")?.Value), "post_tag", Text(tag.Element(wp + "tag_slug")?.Value) ?? "", Text(tag.Element(wp + "tag_name")?.Value) ?? "", null, Text(tag.Element(wp + "tag_description")?.Value)));
        }

        foreach (var term in channel.Elements(wp + "term"))
        {
            terms.Add(new WxrTermRecord(Long(term.Element(wp + "term_id")?.Value), Text(term.Element(wp + "term_taxonomy")?.Value) ?? "", Text(term.Element(wp + "term_slug")?.Value) ?? "", Text(term.Element(wp + "term_name")?.Value) ?? "", Text(term.Element(wp + "term_parent")?.Value), Text(term.Element(wp + "term_description")?.Value)));
        }

        var items = new List<WxrItem>();
        foreach (var item in channel.Elements("item"))
        {
            var type = Text(item.Element(wp + "post_type")?.Value) ?? "post";
            var commentStatus = Text(item.Element(wp + "comment_status")?.Value);
            var comments = item.Elements(wp + "comment").Select(c => new WxrComment
            {
                Id = Long(c.Element(wp + "comment_id")?.Value),
                Author = Text(c.Element(wp + "comment_author")?.Value) ?? "",
                Email = Text(c.Element(wp + "comment_author_email")?.Value),
                Url = Text(c.Element(wp + "comment_author_url")?.Value),
                Ip = Text(c.Element(wp + "comment_author_IP")?.Value),
                Date = Date(c.Element(wp + "comment_date_gmt")?.Value, c.Element(wp + "comment_date")?.Value, zone),
                Content = c.Element(wp + "comment_content")?.Value ?? "",
                Approved = Text(c.Element(wp + "comment_approved")?.Value) ?? "1",
                Type = Text(c.Element(wp + "comment_type")?.Value) ?? "",
                Parent = Long(c.Element(wp + "comment_parent")?.Value),
                UserId = Long(c.Element(wp + "comment_user_id")?.Value),
                Meta = c.Elements(wp + "commentmeta").Select(m => new WxrMeta(
                    m.Element(wp + "meta_key")?.Value ?? "", m.Element(wp + "meta_value")?.Value ?? "")).ToList(),
            }).ToList();

            var body = item.Element(content + "encoded");
            items.Add(new WxrItem
            {
                Title = Text(item.Element("title")?.Value) ?? "",
                Link = Text(item.Element("link")?.Value),
                Creator = Text(item.Element(dc + "creator")?.Value),
                Guid = Text(item.Element("guid")?.Value),
                Content = body?.Value ?? "",
                HasContent = body is not null,
                Excerpt = Text(item.Element(excerpt + "encoded")?.Value),
                Id = Long(item.Element(wp + "post_id")?.Value),
                Date = Date(item.Element(wp + "post_date_gmt")?.Value, item.Element(wp + "post_date")?.Value, zone),
                Modified = Date(item.Element(wp + "post_modified_gmt")?.Value, item.Element(wp + "post_modified")?.Value, zone),
                CommentsOpen = commentStatus is null
                    ? type switch { "attachment" => null, "page" => false, _ => true }
                    : !string.Equals(commentStatus, "closed", StringComparison.OrdinalIgnoreCase),
                Slug = Text(item.Element(wp + "post_name")?.Value),
                Status = Text(item.Element(wp + "status")?.Value) ?? "publish",
                Parent = Long(item.Element(wp + "post_parent")?.Value),
                MenuOrder = (int)Long(item.Element(wp + "menu_order")?.Value),
                Type = type,
                Password = Text(item.Element(wp + "post_password")?.Value),
                Sticky = Long(item.Element(wp + "is_sticky")?.Value) == 1,
                AttachmentUrl = Text(item.Element(wp + "attachment_url")?.Value),
                Terms = item.Elements("category").Select(static c => new WxrItemTerm(c.Attribute("domain")?.Value ?? "category", c.Attribute("nicename")?.Value ?? "", c.Value.Trim())).Where(static t => t.Slug.Length > 0 || t.Name.Length > 0).ToList(),
                Meta = item.Elements(wp + "postmeta").Select(m => new WxrMeta(m.Element(wp + "meta_key")?.Value ?? "", m.Element(wp + "meta_value")?.Value ?? "")).Where(static m => m.Key.Length > 0).ToList(),
                Comments = comments,
            });
        }

        return new WxrDocument
        {
            Title = Text(channel.Element("title")?.Value),
            Link = Text(channel.Element("link")?.Value),
            BaseSiteUrl = Text(channel.Element(wp + "base_site_url")?.Value) ?? Text(channel.Element("link")?.Value),
            Version = Text(channel.Element(wp + "wxr_version")?.Value),
            Authors = authors,
            Terms = terms,
            Items = items,
        };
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
