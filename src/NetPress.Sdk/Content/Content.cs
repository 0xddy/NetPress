using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;

namespace NetPress.Contents;

/// <summary>对某条内容的轻量引用：ID 与类型。钩子参数里用它，不带整条内容。</summary>
/// <param name="Id">内容 ID；尚未保存的新内容为 0。</param>
/// <param name="Type">内容类型。</param>
public readonly record struct ContentRef(long Id, string Type);

/// <summary>一条内容：文章、页面、媒体、插件类型都是它。不可变；修改走 <see cref="ToDraft"/> → <see cref="IContentStore.SaveAsync"/>。</summary>
public sealed record Content
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>对外引用用的 UUID v7。</summary>
    public required Guid Uid { get; init; }

    /// <summary>内容类型。</summary>
    public required string Type { get; init; }

    /// <summary>状态，见 <see cref="ContentStatus"/>。</summary>
    public required string Status { get; init; }

    /// <summary>slug，同一类型内唯一。</summary>
    public required string Slug { get; init; }

    /// <summary>标题。</summary>
    public required string Title { get; init; }

    /// <summary>摘要；没有时为 <see langword="null"/>。</summary>
    public string? Excerpt { get; init; }

    /// <summary>正文区块树。</summary>
    public BlockTree Body { get; init; } = BlockTree.Empty;

    /// <summary>字段值，按内容类型的字段定义校验过。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>作者自定义的公开键与文本值；同名值按顺序保留，与类型声明字段及内部元数据分开。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CustomFields { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>挂着的术语：分类法 → 术语 ID（按关联顺序）。术语本身经 <c>ITermStore.ForContentAsync</c> 取。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<long>> Terms { get; init; } = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);

    /// <summary>特色图的媒体 ID。</summary>
    public long? FeaturedMediaId { get; init; }

    /// <summary>外部特色图地址（与 <see cref="FeaturedMediaId"/> 互斥）；未设置时为 <see langword="null"/>。</summary>
    public string? FeaturedImageUrl { get; init; }

    /// <summary>外部特色图的替代文本；仅在设置 <see cref="FeaturedImageUrl"/> 时有意义。</summary>
    public string? FeaturedImageAlt { get; init; }

    /// <summary>作者用户 ID。</summary>
    public long? AuthorId { get; init; }

    /// <summary>父内容 ID（层级类型）。</summary>
    public long? ParentId { get; init; }

    /// <summary>手动排序值。</summary>
    public int SortOrder { get; init; }

    /// <summary>用户指定的模板名；<see langword="null"/> 走模板层级。</summary>
    public string? Template { get; init; }

    /// <summary>区域性，如 <c>zh-CN</c>。</summary>
    public required string Locale { get; init; }

    /// <summary>发布时间；未发布为 <see langword="null"/>。</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>访问密码（WordPress 的 <c>post_password</c>）：设了前台要输密码才看得到正文、摘要与评论；<see langword="null"/> 不保护。</summary>
    public string? Password { get; init; }

    /// <summary>置顶（WordPress 的 sticky）：首页列表排在最前。只有类型声明了 <see cref="ContentFeature.Sticky"/> 才会存。</summary>
    public bool Sticky { get; init; }

    /// <summary>是不是密码保护的。</summary>
    public bool IsProtected => Password is not null;

    /// <summary>允许评论（WordPress 的 <c>comment_status</c>）：类型支持评论时才有意义；新内容按「讨论」设置的缺省。</summary>
    public bool CommentsOpen { get; init; } = true;

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>最后更新时间。</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>乐观并发版本号。</summary>
    public required int Version { get; init; }

    /// <summary>引用。</summary>
    public ContentRef Ref => new(Id, Type);

    /// <summary>是否已发布。</summary>
    public bool IsPublished => Status == ContentStatus.Published;

    /// <summary>按值比较：字段值按键与 JSON 文本比较，正文按序列化后的 JSON 比较。</summary>
    /// <param name="other">另一条内容。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(Content? other) =>
        other is not null
        && Id == other.Id && Uid == other.Uid && Type == other.Type && Status == other.Status && Slug == other.Slug && Title == other.Title
        && Excerpt == other.Excerpt && Body.Equals(other.Body) && ContentFields.Equal(Fields, other.Fields) && ContentFields.EqualCustomFields(CustomFields, other.CustomFields) && ContentTerms.Equal(Terms, other.Terms)
        && FeaturedMediaId == other.FeaturedMediaId && FeaturedImageUrl == other.FeaturedImageUrl && FeaturedImageAlt == other.FeaturedImageAlt
        && AuthorId == other.AuthorId && ParentId == other.ParentId && SortOrder == other.SortOrder && Template == other.Template
        && Locale == other.Locale && PublishedAt == other.PublishedAt && CreatedAt == other.CreatedAt && UpdatedAt == other.UpdatedAt && Version == other.Version;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Uid, Type, Slug, Title, Version, Body, ContentFields.Hash(Fields));

    /// <summary>转成草稿以便修改后保存：带着 ID 与版本号，保存时做并发检查。</summary>
    /// <returns>草稿。</returns>
    public ContentDraft ToDraft() => new(Type)
    {
        Id = Id,
        Version = Version,
        Status = Status,
        Slug = Slug,
        Title = Title,
        Excerpt = Excerpt,
        Body = Body,
        Fields = Fields,
        CustomFields = CustomFields,
        Terms = Terms,
        FeaturedMediaId = FeaturedMediaId,
        FeaturedImageUrl = FeaturedImageUrl,
        FeaturedImageAlt = FeaturedImageAlt,
        AuthorId = AuthorId,
        ParentId = ParentId,
        SortOrder = SortOrder,
        Template = Template,
        Locale = Locale,
        PublishedAt = PublishedAt,
        Password = Password,
        Sticky = Sticky,
        CommentsOpen = CommentsOpen,
    };
}

/// <summary>正式保存正文时，对已有正文和修订的处理方式。</summary>
public enum ContentBodyUpdate
{
    /// <summary>校验并保存传入的正文。</summary>
    Replace,

    /// <summary>仅修改其他内容属性，沿用数据库中的正文。</summary>
    KeepExisting,

    /// <summary>在同一事务中保留可恢复的旧修订后替换正文。</summary>
    ReplaceWithRevision,
}

/// <summary>要保存的内容。新内容 <see cref="Id"/> 为 <see langword="null"/>；修改已有内容时带 ID 与读到的版本号。</summary>
/// <param name="Type">内容类型。</param>
public sealed record ContentDraft(string Type)
{
    /// <summary>已有正文的写入方式。</summary>
    public ContentBodyUpdate BodyUpdate { get; init; }

    /// <summary>新建导入内容时可设置的稳定来源键，最多 64 个字符。编辑既有内容时保留原键。</summary>
    public string? ImportKey { get; init; }

    /// <summary>已有内容的 ID；新内容为 <see langword="null"/>。</summary>
    public long? Id { get; init; }

    /// <summary>读到的版本号，保存时做乐观并发检查；新内容忽略。</summary>
    public int Version { get; init; }

    /// <summary>状态；缺省草稿。</summary>
    public string Status { get; init; } = ContentStatus.Draft;

    /// <summary>slug；为空时由标题生成并保证同类型内唯一。</summary>
    public string? Slug { get; init; }

    /// <summary>标题。</summary>
    public string Title { get; init; } = "";

    /// <summary>摘要。</summary>
    public string? Excerpt { get; init; }

    /// <summary>正文区块树。</summary>
    public BlockTree Body { get; init; } = BlockTree.Empty;

    /// <summary>字段值。保存时按内容类型的字段定义校验并归一化：未声明的字段拒绝、必填的不能缺、缺省的补默认值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>整体替换作者自定义文本字段；键不能为空、以「_」开头或占用类型声明字段，同名多个值保持顺序。
    /// 最多256个键、1024个值；键最多255字符、每值最多65536字符，键和值合计最多1048576字符。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CustomFields { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>挂的术语：分类法 → 术语 ID。保存时校验分类法挂在该类型上、术语属于该分类法；整体替换。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<long>> Terms { get; init; } = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);

    /// <summary>显式修改文章形式。standard 清除形式，缺省时按 Terms 保存。</summary>
    public string? Format { get; init; }


    /// <summary>特色图的媒体 ID；保存时校验它是一条媒体。</summary>
    public long? FeaturedMediaId { get; init; }

    /// <summary>外部特色图地址（与 <see cref="FeaturedMediaId"/> 互斥）；保存时校验地址安全，内部媒体类型不支持。</summary>
    public string? FeaturedImageUrl { get; init; }

    /// <summary>外部特色图的替代文本；最长 500 字符，未设置外部地址时忽略。</summary>
    public string? FeaturedImageAlt { get; init; }

    /// <summary>
    /// 是否允许原始 HTML 区块不经清洗（对应 <c>html:unfiltered</c> 能力）。调用方在检查过当前用户能力后才设为 <see langword="true"/>；
    /// 为 <see langword="false"/> 时原始 HTML 区块按块级白名单清洗，其它区块的富文本属性始终按行内白名单清洗。
    /// </summary>
    public bool AllowUnfilteredHtml { get; init; }

    /// <summary>受信任的调用方在核对 CSS 权限后可以保留区块外观声明，不放行原始 HTML。</summary>
    public bool AllowCustomCss { get; init; }

    /// <summary>作者用户 ID。</summary>
    public long? AuthorId { get; init; }

    /// <summary>父内容 ID。</summary>
    public long? ParentId { get; init; }

    /// <summary>手动排序值。</summary>
    public int SortOrder { get; init; }

    /// <summary>用户指定的模板名。</summary>
    public string? Template { get; init; }

    /// <summary>区域性；为空时取站点区域性。</summary>
    public string? Locale { get; init; }

    /// <summary>发布时间；状态变为已发布且这里为空时取当前时间。</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>访问密码；空白为不保护（存的时候去掉首尾空白，最长 <see cref="ContentPassword.MaxLength"/>）。</summary>
    public string? Password { get; init; }

    /// <summary>置顶；类型没声明 <see cref="ContentFeature.Sticky"/> 时忽略。</summary>
    public bool Sticky { get; init; }

    /// <summary>允许评论；<see langword="null"/> 表示新内容按「讨论」设置的缺省、已有内容不改。</summary>
    public bool? CommentsOpen { get; init; }

    /// <summary>是否新内容。</summary>
    public bool IsNew => Id is null;

    /// <summary>按值比较（见 <see cref="Content.Equals(Content?)"/>）。</summary>
    /// <param name="other">另一份草稿。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(ContentDraft? other) =>
        other is not null
        && Type == other.Type && Id == other.Id && BodyUpdate == other.BodyUpdate && Version == other.Version && Status == other.Status && Slug == other.Slug && Title == other.Title
        && Excerpt == other.Excerpt && Body.Equals(other.Body) && ContentFields.Equal(Fields, other.Fields) && ContentTerms.Equal(Terms, other.Terms)
        && Format == other.Format && FeaturedMediaId == other.FeaturedMediaId && FeaturedImageUrl == other.FeaturedImageUrl && FeaturedImageAlt == other.FeaturedImageAlt && AllowUnfilteredHtml == other.AllowUnfilteredHtml && AllowCustomCss == other.AllowCustomCss
        && AuthorId == other.AuthorId && ParentId == other.ParentId && SortOrder == other.SortOrder && Template == other.Template
        && Locale == other.Locale && PublishedAt == other.PublishedAt;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Type, Id, Version, Slug, Title, Body, ContentFields.Hash(Fields));
}

/// <summary>字段值字典的比较。</summary>
public static class ContentFields
{
    internal static bool EqualCustomFields(IReadOnlyDictionary<string, IReadOnlyList<string>> left, IReadOnlyDictionary<string, IReadOnlyList<string>> right) =>
        ReferenceEquals(left, right) || left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var values) && pair.Value.SequenceEqual(values, StringComparer.Ordinal));

    /// <summary>两组字段值是否相同：键相同，每个值的 JSON 文本相同。</summary>
    /// <param name="left">一组。</param>
    /// <param name="right">另一组。</param>
    /// <returns>相同为 <see langword="true"/>。</returns>
    public static bool Equal(IReadOnlyDictionary<string, JsonElement> left, IReadOnlyDictionary<string, JsonElement> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other) || !string.Equals(value.GetRawText(), other.GetRawText(), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>与 <see cref="Equal"/> 一致的哈希。</summary>
    /// <param name="fields">字段值。</param>
    /// <returns>哈希。</returns>
    public static int Hash(IReadOnlyDictionary<string, JsonElement> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var hash = 0;
        foreach (var (key, value) in fields)
        {
            hash ^= HashCode.Combine(key, value.GetRawText());
        }

        return hash;
    }
}

/// <summary>保存结果：成功时带保存后的内容；被 <c>Content.Saving</c> 否决时带原因。</summary>
public sealed record ContentSaveResult
{
    private ContentSaveResult()
    {
    }

    /// <summary>是否被否决。</summary>
    public bool Vetoed => Content is null;

    /// <summary>保存后的内容；被否决时为 <see langword="null"/>。</summary>
    public Content? Content { get; private init; }

    /// <summary>否决原因；成功时为空。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="content">保存后的内容。</param>
    /// <returns>结果。</returns>
    public static ContentSaveResult Saved(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new ContentSaveResult { Content = content };
    }

    /// <summary>被否决。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>结果。</returns>
    public static ContentSaveResult Rejected(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return new ContentSaveResult { Messages = messages };
    }
}
