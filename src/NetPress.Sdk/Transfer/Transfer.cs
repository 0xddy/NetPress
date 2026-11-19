namespace NetPress.Transfer;

/// <summary>WXR 导出的范围（照 WordPress export.php 的「选择要导出的内容」）。</summary>
public sealed record WxrExportOptions
{
    /// <summary>「所有内容」。</summary>
    public const string All = "all";

    /// <summary>导什么：<see cref="All"/> 为全部公开类型加媒体、评论与全部术语；否则是一个内容类型名（<c>post</c> / <c>page</c> / <c>media</c> / 插件类型）。</summary>
    public string Content { get; init; } = All;

    /// <summary>只要这个作者的（按类型导时才生效）。</summary>
    public long? AuthorId { get; init; }

    /// <summary>只要这一月及之后发布的（年月的第一天，站点时区；按类型导时才生效）。</summary>
    public DateOnly? From { get; init; }

    /// <summary>只要这一月及之前发布的（给年月即可，范围含整月；按类型导时才生效）。</summary>
    public DateOnly? To { get; init; }

    /// <summary>只要这个状态的（<c>published</c> 之类；按类型导时才生效）；<see langword="null"/> 不限。</summary>
    public string? Status { get; init; }

    /// <summary>只要挂着这个分类目录的文章（分类 slug；导文章时才生效）。</summary>
    public string? Category { get; init; }

    /// <summary>是不是「所有内容」。</summary>
    public bool IsAll => string.Equals(Content, All, StringComparison.Ordinal);
}

/// <summary>
/// 把站点导成 WordPress eXtended RSS（WXR 1.2）：频道里是站点信息、作者、分类目录、标签与其他分类法的术语，
/// 每条内容一个 <c>item</c>（标题、固定链接、作者、正文 HTML、摘要、日期、状态、slug、密码、置顶、术语、评论、附件地址），
/// 正文的区块树原样放在 <c>_netpress_blocks</c> 自定义字段里，<c>_netpress_body_projection</c> 记录它对应的公开正文。请求作用域服务。
/// </summary>
public interface IWxrExporter
{
    /// <summary>写出 WXR。</summary>
    /// <param name="output">目标流（UTF-8 XML）。</param>
    /// <param name="options">范围。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>导出了几条内容。</returns>
    Task<int> ExportAsync(Stream output, WxrExportOptions options, CancellationToken cancellationToken = default);
}

/// <summary>WXR 文件里的一位作者（<c>wp:author</c>，或只在 <c>dc:creator</c> 里出现的登录名）。</summary>
/// <param name="Login">登录名。</param>
/// <param name="Email">邮箱；文件里没有为 <see langword="null"/>。</param>
/// <param name="DisplayName">显示名；没有时同登录名。</param>
public sealed record WxrAuthor(string Login, string? Email, string DisplayName);

/// <summary>先看一眼 WXR 文件：作者、各类条数、来源站点（导入页第一步「分配作者」要用）。</summary>
public sealed record WxrInspection
{
    /// <summary>来源站点名。</summary>
    public string? SiteTitle { get; init; }

    /// <summary>来源站点地址（<c>wp:base_site_url</c>）。</summary>
    public string? SiteUrl { get; init; }

    /// <summary>WXR 版本。</summary>
    public string? Version { get; init; }

    /// <summary>作者。</summary>
    public IReadOnlyList<WxrAuthor> Authors { get; init; } = [];

    /// <summary>文章数。</summary>
    public int Posts { get; init; }

    /// <summary>页面数。</summary>
    public int Pages { get; init; }

    /// <summary>附件数。</summary>
    public int Attachments { get; init; }

    /// <summary>其他类型（含导航菜单项）的条数。</summary>
    public int Others { get; init; }

    /// <summary>评论数。</summary>
    public int Comments { get; init; }

    /// <summary>术语数（分类目录、标签与其他分类法）。</summary>
    public int Terms { get; init; }
}

/// <summary>导入时某位作者的去向（WordPress 导入器第一步的三选一）。</summary>
public sealed record WxrAuthorAssignment
{
    /// <summary>归到这个已有用户；<see langword="null"/> 看 <see cref="CreateUserName"/>。</summary>
    public long? ExistingUserId { get; init; }

    /// <summary>以这个登录名创建新用户（密码随机，角色取「常规」设置的新用户默认角色）；<see langword="null"/> 且没有已有用户时按文件里的登录名创建。</summary>
    public string? CreateUserName { get; init; }
}

/// <summary>WXR 导入的选项。</summary>
public sealed record WxrImportOptions
{
    /// <summary>作者去向：文件里的登录名 → 去向；没列的作者按文件里的登录名找同名用户，没有就创建。</summary>
    public IReadOnlyDictionary<string, WxrAuthorAssignment> Authors { get; init; } = new Dictionary<string, WxrAuthorAssignment>(StringComparer.Ordinal);

    /// <summary>作者对不上任何用户时归给谁（通常是执行导入的人）；<see langword="null"/> 时留空作者。</summary>
    public long? FallbackAuthorId { get; init; }

    /// <summary>「下载并导入文件附件」：按 <c>wp:attachment_url</c> 取回文件存进媒体库，正文里的旧地址换成新地址。</summary>
    public bool FetchAttachments { get; init; }

    /// <summary>导入操作者可编辑 CSS 时保留分隔符外观声明，原始 HTML 仍照常清洗。</summary>
    public bool AllowCustomCss { get; init; }

    /// <summary>导入操作者具有 html:unfiltered 能力时，允许下载原生清单中的 HTML/JavaScript 附件；默认为否。</summary>
    public bool AllowUnfilteredHtml { get; init; }
}

/// <summary>导入的结果：各类条数、跳过的、没成的。</summary>
public sealed record WxrImportReport
{
    /// <summary>新建的内容数（文章、页面、插件类型）。</summary>
    public int Contents { get; init; }

    /// <summary>新建的媒体数。</summary>
    public int Media { get; init; }

    /// <summary>新建的评论数。</summary>
    public int Comments { get; init; }

    /// <summary>新建的术语数。</summary>
    public int Terms { get; init; }

    /// <summary>新建的用户数。</summary>
    public int Users { get; init; }

    /// <summary>已经存在而跳过的内容数（同类型、同 slug、同标题）。</summary>
    public int Skipped { get; init; }

    /// <summary>没导成的条目与原因（一条一句，照 WordPress 导入器的提示）。</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>导了多少条内容（含媒体）。</summary>
    public int Total => Contents + Media;
}

/// <summary>
/// 读 WordPress eXtended RSS（WXR 1.0–1.2）并导进站点（照 WordPress 导入器）：作者按去向映射或创建，分类目录 / 标签 / 其他分类法的术语按 slug 对上或新建，
/// 文章 / 页面 / 附件 / 插件类型按文件里的类型建（类型没登记的跳过并记一条）。正文支持旧版私有区块树与经典 HTML、Gutenberg 注释块。
/// 带有导出比对信息的正文会接收在 WordPress 中的修改，并恢复可识别的原样区块。评论连同状态、时间、层级一起进来；父子关系、特色图在全部建完之后回填。
/// 附件要勾了「下载」才取回。请求作用域服务。
/// </summary>
public interface IWxrImporter
{
    /// <summary>只读不写：作者与条数。</summary>
    /// <param name="wxr">WXR 文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>概览。</returns>
    /// <exception cref="WxrFormatException">不是 WXR。</exception>
    Task<WxrInspection> InspectAsync(Stream wxr, CancellationToken cancellationToken = default);

    /// <summary>导入。</summary>
    /// <param name="wxr">WXR 文件。</param>
    /// <param name="options">作者去向与附件选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    /// <exception cref="WxrFormatException">不是 WXR。</exception>
    Task<WxrImportReport> ImportAsync(Stream wxr, WxrImportOptions options, CancellationToken cancellationToken = default);
}

/// <summary>文件不是合法的 WXR（不是 XML、没有 <c>rss/channel</c>、没有 <c>wp:</c> 命名空间）。</summary>
public sealed class WxrFormatException : Exception
{
    /// <summary>创建异常。</summary>
    public WxrFormatException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public WxrFormatException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public WxrFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
