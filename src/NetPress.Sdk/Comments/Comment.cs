using System.Text.Json;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Comments;

/// <summary>评论状态。</summary>
public static class CommentStatus
{
    /// <summary>待审核。</summary>
    public const string Pending = "pending";

    /// <summary>已通过，前台可见。</summary>
    public const string Approved = "approved";

    /// <summary>垃圾。</summary>
    public const string Spam = "spam";

    /// <summary>回收站。</summary>
    public const string Trashed = "trashed";

    /// <summary>全部状态。</summary>
    public static IReadOnlyList<string> All { get; } = [Pending, Approved, Spam, Trashed];

    /// <summary>是否已知状态。</summary>
    /// <param name="status">状态。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);

    /// <summary>后台仅能永久删除已在垃圾或回收站中的评论。</summary>
    public static bool CanPermanentlyDelete(string? status) => status is Spam or Trashed;
}

/// <summary>评论状态或内容变更的来源分类，供反垃圾、审计与自动化插件区分人工审核与机器操作。</summary>
public enum CommentChangeOrigin
{
    /// <summary>未显式声明来源。</summary>
    Unknown = 0,

    /// <summary>由审核员或用户在后台或管理接口手动触发。</summary>
    Manual = 1,

    /// <summary>由插件批量扫描、定时任务等自动化流程触发。</summary>
    Automation = 2,

    /// <summary>由宿主系统内部机制触发。</summary>
    System = 3,
}

/// <summary>对某条评论的轻量引用。</summary>
/// <param name="Id">评论 ID。</param>
/// <param name="ContentId">所属内容。</param>
public readonly record struct CommentRef(long Id, long ContentId);

/// <summary>一条评论。不可变；修改走 <see cref="ToDraft"/> → <see cref="ICommentStore.SaveAsync"/>。</summary>
public sealed record Comment
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>所属内容。</summary>
    public required long ContentId { get; init; }

    /// <summary>回复的评论；顶层为 <see langword="null"/>。</summary>
    public long? ParentId { get; init; }

    /// <summary>登录用户的 ID；访客评论为 <see langword="null"/>。</summary>
    public long? UserId { get; init; }

    /// <summary>作者显示名。</summary>
    public required string AuthorName { get; init; }

    /// <summary>作者邮箱（访客评论）。</summary>
    public string? AuthorEmail { get; init; }

    /// <summary>作者网址（WordPress 的 <c>comment_author_url</c>）：访客自己填的，登录用户取账户的「站点」；没有为 <see langword="null"/>。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>正文：按行内白名单清洗过的受限 HTML，段落用换行表示。</summary>
    public required string Body { get; init; }

    /// <summary>状态，见 <see cref="CommentStatus"/>。</summary>
    public required string Status { get; init; }

    /// <summary>作者 IP（同 WordPress 的 <c>comment_author_IP</c>：后台评论列表显示、可按 IP 搜索）；取不到为 <see langword="null"/>。</summary>
    public string? AuthorIp { get; init; }

    /// <summary>作者 IP 加站点盐的哈希（不暴露原文时比对同一来源用）。</summary>
    public string? IpHash { get; init; }

    /// <summary>作者的浏览器用户代理（同 WordPress 的 <c>comment_agent</c>，最长 254 个字符；「讨论」设置的两份关键词也匹配它）；取不到为 <see langword="null"/>。</summary>
    public string? AuthorUserAgent { get; init; }

    /// <summary>移进回收站或标为垃圾之前的状态（同 WordPress 的 <c>_wp_trash_meta_status</c>）：「恢复」「不是垃圾评论」回到它，没有就回到待审核；不在回收站或垃圾里为 <see langword="null"/>。</summary>
    public string? StatusBefore { get; init; }

    /// <summary>插件挂的字段。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>最后更新时间。</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>乐观并发版本号。</summary>
    public required int Version { get; init; }

    /// <summary>引用。</summary>
    public CommentRef Ref => new(Id, ContentId);

    /// <summary>是否前台可见。</summary>
    public bool IsApproved => Status == CommentStatus.Approved;

    /// <summary>按值比较。</summary>
    /// <param name="other">另一条评论。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(Comment? other) =>
        other is not null
        && Id == other.Id && ContentId == other.ContentId && ParentId == other.ParentId && UserId == other.UserId && AuthorName == other.AuthorName
        && AuthorEmail == other.AuthorEmail && AuthorUrl == other.AuthorUrl && Body == other.Body && Status == other.Status && AuthorIp == other.AuthorIp && IpHash == other.IpHash
        && AuthorUserAgent == other.AuthorUserAgent && StatusBefore == other.StatusBefore && ContentFields.Equal(Fields, other.Fields)
        && CreatedAt == other.CreatedAt && UpdatedAt == other.UpdatedAt && Version == other.Version;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, ContentId, Status, Body, Version);

    /// <summary>转成草稿以便修改后保存。</summary>
    /// <returns>草稿。</returns>
    public CommentDraft ToDraft() => new(ContentId)
    {
        Id = Id,
        Version = Version,
        ParentId = ParentId,
        UserId = UserId,
        AuthorName = AuthorName,
        AuthorEmail = AuthorEmail,
        AuthorUrl = AuthorUrl,
        Body = Body,
        Status = Status,
        Fields = Fields,
    };
}

/// <summary>要保存的评论。新评论 <see cref="Id"/> 为 <see langword="null"/>。</summary>
/// <param name="ContentId">所属内容。</param>
public sealed record CommentDraft(long ContentId)
{
    /// <summary>已有评论的 ID；新评论为 <see langword="null"/>。</summary>
    public long? Id { get; init; }

    /// <summary>读到的版本号。</summary>
    public int Version { get; init; }

    /// <summary>回复的评论。</summary>
    public long? ParentId { get; init; }

    /// <summary>登录用户的 ID；给了就用用户的显示名做作者名。</summary>
    public long? UserId { get; init; }

    /// <summary>作者显示名（访客评论必填）。</summary>
    public string AuthorName { get; init; } = "";

    /// <summary>作者邮箱（访客评论必填）。</summary>
    public string? AuthorEmail { get; init; }

    /// <summary>作者网址（访客评论选填；登录用户的评论取账户的「站点」）。没写协议的补 <c>http://</c>，只认 http(s)。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>改已有评论的提交时间（WordPress 编辑评论页的「提交于」）；<see langword="null"/> 不改。新评论忽略，一律取此刻——除了 <see cref="Imported"/> 的。</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>
    /// 导入来的评论（WXR 导入用）：不套「讨论」设置里对新评论的提交规则（内容关了评论、自动关闭、必须登录、必须填名字和邮箱），
    /// 状态按给的来，<see cref="CreatedAt"/> 也按给的来（没给才取此刻）。修改已有评论时忽略。
    /// </summary>
    public bool Imported { get; init; }

    /// <summary>正文。</summary>
    public string Body { get; init; } = "";

    /// <summary>状态；新评论为 <see langword="null"/> 时由 <c>Comment.InitialStatus</c> 决定（能审核评论的人直接通过，否则待审核）。</summary>
    public string? Status { get; init; }

    /// <summary>作者 IP（存原文与加盐哈希）；修改时忽略。</summary>
    public string? IpAddress { get; init; }

    /// <summary>作者的浏览器用户代理（超过 254 个字符截断）；修改时忽略。</summary>
    public string? UserAgent { get; init; }

    /// <summary>字段值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>本次保存的变更来源（编辑改状态时可显式传入 <see cref="CommentChangeOrigin.Manual"/> 等）。</summary>
    public CommentChangeOrigin Origin { get; init; }

    /// <summary>是否新评论。</summary>
    public bool IsNew => Id is null;
}

/// <summary>评论排序。</summary>
public enum CommentOrder
{
    /// <summary>最早的在前（阅读顺序）。</summary>
    OldestFirst,

    /// <summary>最新的在前（后台）。</summary>
    NewestFirst,
}

/// <summary>评论查询。不可变。</summary>
public sealed record CommentQuery
{
    /// <summary>所属内容的状态；在计数和分页之前过滤，空表示不限。</summary>
    public IReadOnlyList<string> ContentStatuses { get; init; } = [];

    /// <summary>所属内容的类型；在计数和分页之前过滤，空表示不限。</summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = [];

    /// <summary>排除有访问密码的所属内容；在计数和分页之前过滤。</summary>
    public bool ExcludeProtectedContents { get; init; }

    /// <summary>公开集合中的附件留言只取独立附件和父内容已发布的附件。</summary>
    public bool ExcludeRestrictedAttachmentParents { get; init; }

    /// <summary>搜索仅匹配公开作者名、网址和正文，不按邮箱或 IP 匹配。</summary>
    public bool PublicSearchOnly { get; init; }

    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 50;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 500;

    /// <summary>所属内容；<see langword="null"/> 不限。</summary>
    public long? ContentId { get; init; }

    /// <summary>状态；空表示不限。</summary>
    public IReadOnlyList<string> Statuses { get; init; } = [];

    /// <summary>只要某条评论的直接回复。</summary>
    public long? ParentId { get; init; }

    /// <summary>只要顶层评论。</summary>
    public bool TopLevel { get; init; }

    /// <summary>作者名、邮箱、网址、IP 或正文包含（同 WordPress 的评论搜索）。</summary>
    public string? Search { get; init; }

    /// <summary>作者邮箱精确匹配（不分大小写）；<see langword="null"/> 不限。</summary>
    public string? AuthorEmail { get; init; }

    /// <summary>发表评论的用户；<see langword="null"/> 不限。</summary>
    public long? UserId { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>排序。</summary>
    public CommentOrder Order { get; init; } = CommentOrder.OldestFirst;

    /// <summary>
    /// 游标起点（仅取 <c>Id &gt; AfterId</c> 的评论并严格按 <c>Id</c> 升序返回，忽略 <see cref="Page"/> 偏移）。
    /// 适用于后台批处理与存量扫描，避免边扫边改状态造成分页漏行或深分页退化。
    /// </summary>
    public long? AfterId { get; init; }

    /// <summary>
    /// 是否计算符合条件的总条数；后台游标扫描等无需总数的场景设为 <see langword="false"/> 可跳过 <c>COUNT(*)</c> 查询，
    /// 此时 <see cref="CommentPage.Total"/> 返回 <c>-1</c>。
    /// </summary>
    public bool IncludeTotal { get; init; } = true;

    /// <summary>某条内容的评论。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <returns>查询。</returns>
    public static CommentQuery For(long contentId) => new() { ContentId = contentId };

    /// <summary>只要这些状态。</summary>
    /// <param name="statuses">状态。</param>
    /// <returns>查询。</returns>
    public CommentQuery WithStatus(params IReadOnlyList<string> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return this with { Statuses = [.. statuses] };
    }

    /// <summary>分页。</summary>
    /// <param name="page">页码。</param>
    /// <param name="size">每页条数。</param>
    /// <returns>查询。</returns>
    public CommentQuery Paged(int page, int size = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return this with { Page = page, PageSize = Math.Min(size, MaxPageSize) };
    }
}

/// <summary>一页评论。</summary>
/// <param name="Items">本页评论。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record CommentPage(IReadOnlyList<Comment> Items, int Page, int PageSize, int Total)
{
    /// <summary>总页数。</summary>
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

/// <summary>评论树的一个节点：评论与它的回复（按时间）。</summary>
/// <param name="Comment">评论。</param>
/// <param name="Replies">回复。</param>
public sealed record CommentNode(Comment Comment, IReadOnlyList<CommentNode> Replies);

/// <summary>保存评论的结果。</summary>
public sealed record CommentSaveResult
{
    private CommentSaveResult()
    {
    }

    /// <summary>是否没存成（校验不通过、被否决或被静默丢弃）。保持 <c>!Vetoed =&gt; Comment is not null</c> 契约。</summary>
    public bool Vetoed => Comment is null;

    /// <summary>是否被反垃圾等插件静默丢弃（未落库，但前台表单按通用成功跳转且不回写错误明细）。</summary>
    public bool Discarded { get; private init; }

    /// <summary>保存后的评论；没存成为 <see langword="null"/>。</summary>
    public Comment? Comment { get; private init; }

    /// <summary>原因；成功或静默丢弃时为空。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="comment">保存后的评论。</param>
    /// <returns>结果。</returns>
    public static CommentSaveResult Saved(Comment comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        return new CommentSaveResult { Comment = comment };
    }

    /// <summary>没存成。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>结果。</returns>
    public static CommentSaveResult Rejected(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return new CommentSaveResult { Messages = messages };
    }

    /// <summary>静默丢弃（未入库，无错误提示明细）。</summary>
    /// <returns>结果。</returns>
    public static CommentSaveResult Discard() => new() { Discarded = true };
}

/// <summary>新评论提交前置准入校验，可否决（限流、嵌套深度、IP 封禁等在反垃圾云调用前拦截）。</summary>
/// <param name="Draft">规范化后的新评论草稿（正文尚未清洗）。</param>
/// <param name="Content">所属内容。</param>
public sealed record CommentSubmitting(CommentDraft Draft, Content Content) : VetoableArgs
{
    /// <summary>贯穿本次 <see cref="ICommentStore.SaveAsync"/> 调用链的唯一操作标识。</summary>
    public Guid OperationId { get; init; }
}

/// <summary>保存评论前，可否决或静默丢弃（反垃圾插件可在此阻断或丢弃）。</summary>
/// <param name="Draft">即将保存的草稿（正文已清洗，状态已定）。</param>
/// <param name="Before">修改前的评论；新建为 <see langword="null"/>。</param>
/// <param name="Content">所属内容。</param>
public sealed record CommentSaving(CommentDraft Draft, Comment? Before, Content Content) : VetoableArgs
{
    /// <summary>贯穿本次 <see cref="ICommentStore.SaveAsync"/> 调用链的唯一操作标识。</summary>
    public Guid OperationId { get; init; }

    /// <summary>是否已标记为静默丢弃；若同时被 <see cref="VetoableArgs.Veto"/> 否决，则普通否决优先。</summary>
    public bool IsDiscarded { get; private set; }

    /// <summary>标记本次提交静默丢弃（不入库，前台表单不展示拒绝原因）。</summary>
    public void Discard() => IsDiscarded = true;
}

/// <summary><c>Comment.Normalize</c> 的上下文。</summary>
/// <param name="Before">修改前的评论；新建为 <see langword="null"/>。</param>
/// <param name="Content">所属内容。</param>
public sealed record CommentNormalizing(Comment? Before, Content Content)
{
    /// <summary>调用方在进入 <c>Comment.Normalize</c> 前是否已显式指定了 <see cref="CommentDraft.Status"/>。</summary>
    public bool HasExplicitStatus { get; init; }

    /// <summary>贯穿本次 <see cref="ICommentStore.SaveAsync"/> 调用链的唯一操作标识。</summary>
    public Guid OperationId { get; init; }
}

/// <summary>评论保存后。</summary>
/// <param name="Comment">保存后的评论。</param>
/// <param name="Before">修改前的评论；新建为 <see langword="null"/>。</param>
/// <param name="IsNew">是否新建。</param>
public sealed record CommentSaved(Comment Comment, Comment? Before, bool IsNew)
{
    /// <summary>贯穿本次 <see cref="ICommentStore.SaveAsync"/> 调用链的唯一操作标识。</summary>
    public Guid OperationId { get; init; }
}

/// <summary>评论状态迁移。</summary>
/// <param name="Comment">迁移后的评论。</param>
/// <param name="From">原状态；新建为 <see langword="null"/>。</param>
/// <param name="To">新状态。</param>
public sealed record CommentStatusChanged(Comment Comment, string? From, string To)
{
    /// <summary>本次状态迁移的来源分类。</summary>
    public CommentChangeOrigin Origin { get; init; }
}

/// <summary>评论钩子。带键的钩子以所属内容的类型为键：<c>CommentHooks.Saved.For("post")</c>。</summary>
public static class CommentHooks
{
    /// <summary>
    /// 新评论提交前置准入（静态格式校验通过后、<c>Normalize</c> 之前），可否决。
    /// 限流、嵌套深度、IP 封禁等低成本准入检查挂这里，避免被拒请求继续消耗反垃圾云端调用。
    /// </summary>
    public static readonly KeyedActionHook<CommentSubmitting> Submitting = new("comment.submitting");

    /// <summary>
    /// 校验通过之后、定状态之前：可改写草稿（名字、邮箱、网址、正文已规范化，正文尚未清洗）。新评论的 <c>Status</c> 为
    /// <see langword="null"/> 表示调用方没指定、要由规则决定——「讨论」设置的分类规则（评论模块）就在这里把它填上；
    /// 反垃圾插件要取服务、做 I/O 也挂这里。
    /// 相当于 WordPress 的 <c>preprocess_comment</c>。
    /// </summary>
    public static readonly KeyedAsyncFilterHook<CommentDraft, CommentNormalizing> Normalize = new("comment.normalize");

    /// <summary>新评论的初始状态（同步、不取服务）：调用方没指定状态时，以 <c>Normalize</c> 给的状态（没给则「能审核评论的人直接通过，其他人待审核」）为输入，可改成 spam。相当于 WordPress 的 <c>pre_comment_approved</c>。</summary>
    public static readonly KeyedFilterHook<string, CommentDraft> InitialStatus = new("comment.initial-status");

    /// <summary>保存前，可否决或静默丢弃。</summary>
    public static readonly KeyedActionHook<CommentSaving> Saving = new("comment.saving");

    /// <summary>保存后。相当于 WordPress 的 <c>comment_post</c> / <c>edit_comment</c>。</summary>
    public static readonly KeyedActionHook<CommentSaved> Saved = new("comment.saved");

    /// <summary>状态迁移（含新建）。相当于 WordPress 的 <c>transition_comment_status</c>。</summary>
    public static readonly KeyedActionHook<CommentStatusChanged> StatusChanged = new("comment.status-changed");

    /// <summary>彻底删除后。相当于 WordPress 的 <c>deleted_comment</c>。</summary>
    public static readonly KeyedActionHook<CommentRef> Deleted = new("comment.deleted");
}

/// <summary>支持按乐观并发版本与状态前置条件原子更新状态和删除评论的扩展存储接口。</summary>
public interface IVersionedCommentStore
{
    /// <summary>按预期版本号与可选原状态原子修改评论状态，维护版本、修改时间与 <see cref="Comment.StatusBefore"/>，并在提交后触发 <c>Comment.StatusChanged</c>。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="expectedVersion">调用方读到的并发版本号。</param>
    /// <param name="status">目标状态。</param>
    /// <param name="expectedStatus">可选的预期当前状态；不为空且与库中状态不一致时抛出 <see cref="ContentConflictException"/>。</param>
    /// <param name="origin">本次变更的来源分类。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后的评论快照。</returns>
    /// <exception cref="ContentNotFoundException">评论不存在。</exception>
    /// <exception cref="ContentConflictException">版本号或预期状态已变化。</exception>
    /// <exception cref="ContentException">目标状态未知。</exception>
    Task<Comment> SetStatusVersionAsync(
        long id,
        int expectedVersion,
        string status,
        string? expectedStatus = null,
        CommentChangeOrigin origin = CommentChangeOrigin.Unknown,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 按预期版本号与可选状态原子删除评论；<paramref name="leafOnly"/> 为 <see langword="true"/> 时在同一事务内锁父行并确认无子回复后再删除。
    /// </summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="expectedVersion">调用方读到的并发版本号。</param>
    /// <param name="expectedStatus">可选的预期当前状态。</param>
    /// <param name="leafOnly">为 <see langword="true"/> 时若存在子回复则不删除并返回 <see langword="false"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已删除返回 <see langword="true"/>；评论不存在或因 <paramref name="leafOnly"/> 跳过返回 <see langword="false"/>。</returns>
    /// <exception cref="ContentConflictException">版本号或预期状态已变化。</exception>
    Task<bool> DeleteVersionAsync(
        long id,
        int expectedVersion,
        string? expectedStatus = null,
        bool leafOnly = false,
        CancellationToken cancellationToken = default);
}

/// <summary>评论的读写入口。请求作用域服务。</summary>
public interface ICommentStore
{
    /// <summary>保存（新建或修改）：内容要存在、已发布且开了评论（含「讨论」设置的规则）；访客要有名字和邮箱（除非设置不要求）；正文非空并按行内白名单清洗；<c>Comment.Normalize</c> 可改写草稿，<c>Comment.Saving</c> 可否决。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    /// <exception cref="ContentNotFoundException">修改的评论不存在。</exception>
    /// <exception cref="ContentConflictException">版本号已过时。</exception>
    Task<CommentSaveResult> SaveAsync(CommentDraft draft, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>评论；不存在为 <see langword="null"/>。</returns>
    Task<Comment?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>查询一页。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<CommentPage> QueryAsync(CommentQuery query, CancellationToken cancellationToken = default);

    /// <summary>某条内容已通过的评论树（前台用），按时间。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>顶层评论及其回复。</returns>
    Task<IReadOnlyList<CommentNode>> TreeAsync(long contentId, CancellationToken cancellationToken = default);

    /// <summary>一批内容各有多少条已通过的评论。</summary>
    /// <param name="contentIds">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容 ID → 条数；没有评论的不在结果里。</returns>
    Task<IReadOnlyDictionary<long, int>> CountsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default);

    /// <summary>改状态（审核、标垃圾、进回收站、恢复），触发 <c>Comment.StatusChanged</c>。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="status">新状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改后的评论。</returns>
    /// <exception cref="ContentNotFoundException">评论不存在。</exception>
    /// <exception cref="ContentException">状态未知。</exception>
    Task<Comment> SetStatusAsync(long id, string status, CancellationToken cancellationToken = default);

    /// <summary>改状态并附带变更来源分类，触发 <c>Comment.StatusChanged</c>。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="status">新状态。</param>
    /// <param name="origin">本次变更的来源分类。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改后的评论。</returns>
    /// <exception cref="ContentNotFoundException">评论不存在。</exception>
    /// <exception cref="ContentException">状态未知。</exception>
    Task<Comment> SetStatusWithOriginAsync(long id, string status, CommentChangeOrigin origin, CancellationToken cancellationToken = default) =>
        SetStatusAsync(id, status, cancellationToken);

    /// <summary>彻底删除（回复一并删除），触发 <c>Comment.Deleted</c>。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>执行后台删除动作。正常评论先移入回收站，垃圾及回收站评论永久删除。返回动作前的评论，缺失时返回空。</summary>
    /// <remarks>自定义存储可重写此方法以原子地检查状态和执行删除；核心存储使用同一条记录的并发版本。</remarks>
    async Task<Comment?> TrashOrDeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var before = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (before is null)
        {
            return null;
        }

        if (CommentStatus.CanPermanentlyDelete(before.Status))
        {
            return await DeleteAsync(id, cancellationToken).ConfigureAwait(false) ? before : null;
        }

        await SetStatusAsync(id, CommentStatus.Trashed, cancellationToken).ConfigureAwait(false);
        return before;
    }
}
