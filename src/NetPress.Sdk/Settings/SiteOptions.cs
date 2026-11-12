namespace NetPress.Settings;

/// <summary>首页显示什么（WordPress 的 <c>show_on_front</c>）。</summary>
public enum FrontPageMode
{
    /// <summary>最新文章列表。</summary>
    Posts,

    /// <summary>一个静态页面（文章列表另挑一页显示）。</summary>
    Page,
}

/// <summary>「阅读」设置（WordPress options-reading.php），设置键 <see cref="Key"/>。Feed 的条数与全文 / 摘要在 Feeds 模块自己的设置里。</summary>
public sealed record ReadingSettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.reading";

    /// <summary>首页显示。</summary>
    public FrontPageMode FrontPage { get; init; } = FrontPageMode.Posts;

    /// <summary>首页用的页面（<see cref="FrontPage"/> 是 <see cref="FrontPageMode.Page"/> 时）；没选就仍显示最新文章。</summary>
    public long? FrontPageId { get; init; }

    /// <summary>文章页：显示文章列表的那个页面；没选就没有列表页。</summary>
    public long? PostsPageId { get; init; }

    /// <summary>博客页面至多显示几篇（列表、归档、搜索共用）。</summary>
    public int PostsPerPage { get; init; } = 10;

    /// <summary>对搜索引擎的可见性：关掉就输出 <c>noindex</c> 并在 robots.txt 里 Disallow（由 SEO 模块执行；是否遵守取决于搜索引擎）。</summary>
    public bool SearchEngineVisible { get; init; } = true;
}

/// <summary>「讨论」设置（WordPress options-discussion.php），设置键 <see cref="Key"/>。</summary>
public sealed record DiscussionSettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.discussion";

    /// <summary>默认允许他人在新内容上发表评论（新建内容的 <c>CommentsOpen</c> 缺省值）。</summary>
    public bool AllowComments { get; init; } = true;

    /// <summary>评论者必须填入名字和电子邮箱。</summary>
    public bool RequireNameEmail { get; init; } = true;

    /// <summary>用户必须注册并登录才可以发表评论。</summary>
    public bool RequireLogin { get; init; }

    /// <summary>显示评论者浏览器记住资料的选择框；只有成功提交且明确选择才保存。</summary>
    public bool ShowCommentCookiesOptIn { get; init; } = true;

    /// <summary>自动关闭发布 N 天后的内容的评论；0 为不自动关闭。</summary>
    public int AutoCloseDays { get; init; }

    /// <summary>嵌套评论的最深层数（1 为不嵌套；WordPress 缺省 5）。</summary>
    public int ThreadDepth { get; init; } = 5;

    /// <summary>启用嵌套；关闭时保留层数设置，评论平铺并按每条分页。</summary>
    public bool Threaded { get; init; } = true;

    /// <summary>分页显示评论。</summary>
    public bool Paginate { get; init; }

    /// <summary>每页顶级评论数。</summary>
    public int CommentsPerPage { get; init; } = 50;

    /// <summary>未指定评论页时显示最后一页（WordPress 缺省 newest）；关闭时显示第一页。</summary>
    public bool DefaultLastPage { get; init; } = true;

    /// <summary>新的评论排在前面（缺省旧的在前）。</summary>
    public bool NewestFirst { get; init; }

    /// <summary>评论必须经人工批准。</summary>
    public bool ModerateAll { get; init; }

    /// <summary>评论者先前须有评论通过才自动通过（WordPress 的 comment_previously_approved）。</summary>
    public bool ApproveKnown { get; init; } = true;

    /// <summary>含这么多个以上链接的评论进审核队列。</summary>
    public int MaxLinks { get; init; } = 2;

    /// <summary>审核关键词：命中就进审核队列（匹配名字、邮箱、网址、正文、IP，不分大小写，照 WordPress）。</summary>
    public IReadOnlyList<string> ModerationKeys { get; init; } = [];

    /// <summary>禁用关键词：命中直接进回收站。</summary>
    public IReadOnlyList<string> Blocklist { get; init; } = [];

    /// <summary>显示头像。</summary>
    public bool ShowAvatars { get; init; } = true;

    /// <summary>允许显示的最高 Gravatar 分级。</summary>
    public string AvatarRating { get; init; } = "G";

    /// <summary>没有自定义头像时的 Gravatar 样式。</summary>
    public string AvatarDefault { get; init; } = "mystery";

    /// <summary>有人发表评论时发邮件给作者（第 1 周的通知）。</summary>
    public bool NotifyAuthor { get; init; } = true;

    /// <summary>评论等待审核时发邮件给管理员。</summary>
    public bool NotifyModeration { get; init; } = true;
}

/// <summary>「媒体」设置（WordPress options-media.php），设置键 <see cref="Key"/>：三档派生尺寸与上传目录组织。</summary>
public sealed record MediaSettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.media";

    /// <summary>缩略图宽。</summary>
    public int ThumbnailWidth { get; init; } = 150;

    /// <summary>缩略图高。</summary>
    public int ThumbnailHeight { get; init; } = 150;

    /// <summary>缩略图裁剪到精确尺寸（否则按比例缩）。</summary>
    public bool ThumbnailCrop { get; init; } = true;

    /// <summary>中等尺寸最大宽。</summary>
    public int MediumWidth { get; init; } = 300;

    /// <summary>中等尺寸最大高。</summary>
    public int MediumHeight { get; init; } = 300;

    /// <summary>大尺寸最大宽。</summary>
    public int LargeWidth { get; init; } = 1024;

    /// <summary>大尺寸最大高。</summary>
    public int LargeHeight { get; init; } = 1024;

    /// <summary>上传的文件按年月放进目录（<c>2026/10/</c>）。</summary>
    public bool OrganizeByDate { get; init; } = true;

    /// <summary>允许公开附件页面。关闭时已存在的附件地址跳转到媒体文件。</summary>
    public bool AttachmentPagesEnabled { get; init; } = true;

    /// <summary>插图的缺省对齐（WordPress 的 <c>image_default_align</c>）：<c>none</c> / <c>left</c> / <c>center</c> / <c>right</c>。媒体窗口没记过用户的选择时用它。</summary>
    public string ImageDefaultAlign { get; init; } = "none";

    /// <summary>插图的缺省链接（WordPress 的 <c>image_default_link_type</c>）：<c>none</c> / <c>file</c> / <c>post</c>（附件页）/ <c>custom</c>。</summary>
    public string ImageDefaultLink { get; init; } = "none";

    /// <summary>插图的缺省尺寸（WordPress 的 <c>image_default_size</c>）：尺寸名或 <c>full</c>。</summary>
    public string ImageDefaultSize { get; init; } = "full";

    /// <summary>对齐的合法值。</summary>
    public static IReadOnlyList<string> ImageAligns { get; } = ["none", "left", "center", "right"];

    /// <summary>链接到的合法值。</summary>
    public static IReadOnlyList<string> ImageLinks { get; } = ["none", "file", "post", "custom"];
}

/// <summary>「隐私」设置（WordPress options-privacy.php），设置键 <see cref="Key"/>。</summary>
public sealed record PrivacySettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.privacy";

    /// <summary>隐私政策页面的内容 ID；没选为 <see langword="null"/>。</summary>
    public long? PolicyPageId { get; init; }
}

/// <summary>读写阅读 / 讨论 / 媒体 / 隐私四组设置（请求作用域）；保存只改已知属性，设置对象里别人的属性原样保留。</summary>
public interface ISiteOptions
{
    /// <summary>读「阅读」。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    Task<ReadingSettings> ReadingAsync(CancellationToken cancellationToken = default);

    /// <summary>存「阅读」。</summary>
    /// <param name="settings">设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SaveReadingAsync(ReadingSettings settings, CancellationToken cancellationToken = default);

    /// <summary>读「讨论」。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    Task<DiscussionSettings> DiscussionAsync(CancellationToken cancellationToken = default);

    /// <summary>存「讨论」。</summary>
    /// <param name="settings">设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SaveDiscussionAsync(DiscussionSettings settings, CancellationToken cancellationToken = default);

    /// <summary>读「媒体」。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    Task<MediaSettings> MediaAsync(CancellationToken cancellationToken = default);

    /// <summary>存「媒体」。</summary>
    /// <param name="settings">设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SaveMediaAsync(MediaSettings settings, CancellationToken cancellationToken = default);

    /// <summary>读「隐私」。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    Task<PrivacySettings> PrivacyAsync(CancellationToken cancellationToken = default);

    /// <summary>存「隐私」。</summary>
    /// <param name="settings">设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SavePrivacyAsync(PrivacySettings settings, CancellationToken cancellationToken = default);
}
