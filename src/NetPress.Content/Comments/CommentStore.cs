using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Kernel.Http;
using NetPress.Media;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Comments;

/// <summary>
/// <see cref="ICommentStore"/> 的 EF 实现，请求作用域。写入路径：内容可读且开了评论（含「讨论」设置的规则）→ 作者（登录用户或访客）→
/// <c>Comment.Normalize</c>（可改写草稿）→ 状态（调用方给的，否则 <c>Comment.InitialStatus</c>）→ 正文清洗 → <c>Comment.Saving</c>（可否决）→
/// 并发检查并写库 → <c>Comment.Saved</c> / <c>StatusChanged</c>。
/// </summary>
public sealed partial class CommentStore : ICommentThreadStore, ICommentLocationStore, IVersionedCommentStore
{
    private const int MaxBodyLength = 20000;

    /// <summary>作者 IP 最长多少个字符（列宽，同 WordPress 的 <c>comment_author_IP</c>）。</summary>
    private const int MaxIpLength = 100;

    /// <summary>浏览器用户代理最长多少个字符（同 WordPress 的 <c>comment_agent</c>，wp_new_comment 截到 254）。</summary>
    private const int MaxUserAgentLength = 254;

    private readonly NetPressDbContext _db;
    private readonly IContentStore _contents;
    private readonly IContentTypeRegistry _types;
    private readonly IUserDirectory _users;
    private readonly ICurrentUser _currentUser;
    private readonly ICapabilityChecker _capabilities;
    private readonly IRichTextSanitizer _sanitizer;
    private readonly IHooks _hooks;
    private readonly ILogger<CommentStore> _logger;
    private readonly ISiteOptions? _siteOptions;
    private readonly TimeProvider _time;
    private readonly IObjectCache? _cache;
    private readonly ICommentPendingAccess? _pendingAccess;
    private readonly IContentAuthorizer? _authorizer;
    private readonly IContentPasswordGate? _passwords;
    private readonly IAttachmentPageAccess? _attachmentPages;
    private string? _salt;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="currentUser">当前用户。</param>
    /// <param name="capabilities">能力判定。</param>
    /// <param name="sanitizer">富文本清洗。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="logger">日志。</param>
    /// <param name="siteOptions">站点选项（「讨论」设置：必须登录、名字邮箱、自动关闭）；没有就按缺省。</param>
    /// <param name="time">时钟（算自动关闭）。</param>
    /// <param name="cache">内容页面与全站评论缓存的失效通知。</param>
    /// <param name="pendingAccess">当前请求已验证的本人待审凭据；没有时不接受匿名扩读。</param>
    /// <param name="authorizer">私密文章的读取授权。</param>
    /// <param name="passwords">当前请求的内容密码授权。</param>
    /// <param name="attachmentPages">附件的父内容访问授权。</param>
    public CommentStore(
        NetPressDbContext db,
        IContentStore contents,
        IContentTypeRegistry types,
        IUserDirectory users,
        ICurrentUser currentUser,
        ICapabilityChecker capabilities,
        IRichTextSanitizer sanitizer,
        IHooks hooks,
        ILogger<CommentStore> logger,
        ISiteOptions? siteOptions = null,
        TimeProvider? time = null,
        IObjectCache? cache = null,
        ICommentPendingAccess? pendingAccess = null,
        IContentAuthorizer? authorizer = null,
        IContentPasswordGate? passwords = null,
        IAttachmentPageAccess? attachmentPages = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(sanitizer);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _cache = cache;
        _pendingAccess = pendingAccess;
        _authorizer = authorizer;
        _passwords = passwords;
        _attachmentPages = attachmentPages;
        _contents = contents;
        _types = types;
        _users = users;
        _currentUser = currentUser;
        _capabilities = capabilities;
        _sanitizer = sanitizer;
        _hooks = hooks;
        _logger = logger;
        _siteOptions = siteOptions;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<CommentSaveResult> SaveAsync(CommentDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var content = await _contents.GetAsync(draft.ContentId, cancellationToken) ?? throw new ContentNotFoundException(draft.ContentId);
        var type = _types.Find(content.Type) ?? throw new ContentException($"内容类型 {content.Type} 没有注册");

        CommentRecord? row = null;
        Comment? before = null;
        if (draft.Id is { } id)
        {
            row = await _db.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"评论 {id} 不存在");
            if (row.ContentId != draft.ContentId)
            {
                throw new ContentException($"评论 {id} 属于内容 {row.ContentId}，不能挪到 {draft.ContentId}");
            }

            if (row.Version != draft.Version)
            {
                throw new ContentConflictException($"评论 {id} 已被别人修改（草稿里的版本号 {draft.Version} 已过时），请重新读取后再改");
            }

            before = Map(row);
        }

        var errors = new List<string>();
        var discussion = _siteOptions is null ? new DiscussionSettings() : await _siteOptions.DiscussionAsync(cancellationToken);
        // 导入来的评论（WXR）不套对新评论的提交规则：原站当时能发，这里就照收
        var submitting = before is null && !draft.Imported;
        var publicSubmission = submitting && !_currentUser.Principal.IsSystem();
        var effectiveStatus = content.Status;
        if (publicSubmission && content.Type == MediaContentType.Name)
        {
            if (_siteOptions is null || !(await _siteOptions.MediaAsync(cancellationToken)).AttachmentPagesEnabled ||
                _attachmentPages is null || await _attachmentPages.FindAsync(content.Id, _currentUser.Principal, cancellationToken) is not { } attachment)
            {
                throw new ContentNotFoundException(draft.ContentId);
            }

            effectiveStatus = attachment.ParentStatus;
        }
        if (submitting && content.Status == ContentStatus.Private &&
            !(type.IsPublic && _currentUser.IsAuthenticated && _currentUser.Id is > 0 &&
                _authorizer is not null && await _authorizer.CanAsync(_currentUser.Principal, ContentOperation.Read, content, cancellationToken)))
        {
            throw new ContentNotFoundException(draft.ContentId);
        }

        if (!type.Supports.HasFlag(ContentFeature.Comments))
        {
            errors.Add($"内容类型 {type.Name} 不开放评论");
        }
        else if (submitting && effectiveStatus is not (ContentStatus.Published or ContentStatus.Private))
        {
            errors.Add("内容未发布，不能评论");
        }
        else if (publicSubmission && (_passwords?.IsLocked(content) ?? content.IsProtected))
        {
            errors.Add("这条内容已关闭评论");
        }
        else if (submitting && !content.CommentsOpen)
        {
            errors.Add("这条内容已关闭评论");
        }
        else if (submitting && CommentRules.IsAutoClosed(content, discussion.AutoCloseDays, _time))
        {
            errors.Add("这条内容已关闭评论");   // 「讨论」设置：自动关闭发布 N 天后的评论
        }

        if (submitting && draft.UserId is null && discussion.RequireLogin)
        {
            errors.Add("必须登录才能发表评论");
        }

        var authorName = draft.AuthorName.Trim();
        var authorEmail = draft.AuthorEmail?.Trim();
        string? authorUrl = null;
        if (draft.UserId is { } userId)
        {
            var user = await _users.GetAsync(userId, cancellationToken);
            if (user is null)
            {
                errors.Add($"用户 {userId} 不存在");
            }
            else
            {
                // 同 WordPress：登录用户的评论记账户的名字、邮箱与「站点」
                authorName = user.DisplayName;
                authorEmail = user.Email;
                authorUrl = user.Website;
            }
        }
        else
        {
            if (!WebsiteUrl.TryNormalize(draft.AuthorUrl, out authorUrl, out var urlError))
            {
                errors.Add(urlError!);
            }

            // 导入的评论同 WordPress 导入器：不套「必须填名字和邮箱」，没名字的记成匿名
            var requireNameEmail = discussion.RequireNameEmail && !draft.Imported;
            if (authorName.Length == 0 && !requireNameEmail)
            {
                authorName = "匿名";   // 「讨论」设置不要求名字和邮箱时同 WordPress 的 Anonymous
            }
            else if (authorName.Length == 0)
            {
                errors.Add("访客评论必须填名字");
            }
            else if (authorName.Length > 200)
            {
                errors.Add("名字最长 200 个字符");
            }

            if (string.IsNullOrEmpty(authorEmail))
            {
                if (requireNameEmail)
                {
                    errors.Add("访客评论必须填邮箱");
                }
            }
            else if (!MailAddress.TryCreate(authorEmail, out var address) || address.Address != authorEmail)
            {
                errors.Add("邮箱不合法");
            }
        }

        var body = draft.Body.Trim();
        if (body.Length == 0)
        {
            errors.Add("评论不能为空");
        }
        else if (body.Length > MaxBodyLength)
        {
            errors.Add($"评论最长 {MaxBodyLength} 个字符");
        }

        if (draft.ParentId is { } parentId)
        {
            var parent = await _db.Comments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == parentId, cancellationToken);
            if (parent is null || parent.ContentId != draft.ContentId || publicSubmission && parent.Status != CommentStatus.Approved)
            {
                errors.Add($"回复的评论 {parentId} 不存在或不属于这条内容");
            }
            else if (draft.Id == parentId)
            {
                errors.Add("评论不能回复自己");
            }
            else if (draft.Id is { } editingId)
            {
                var visited = new HashSet<long> { editingId };
                long? cursor = parent.ParentId;
                for (var step = 0; cursor is { } ancestorId && step < AncestorTraversal.MaximumDepth; step++)
                {
                    if (!visited.Add(ancestorId))
                    {
                        errors.Add("评论不能形成循环回复");
                        break;
                    }

                    cursor = await _db.Comments.AsNoTracking().Where(c => c.Id == ancestorId).Select(static c => c.ParentId).SingleOrDefaultAsync(cancellationToken);
                }
            }
        }

        if (draft.Status is { } givenStatus && !CommentStatus.IsKnown(givenStatus))
        {
            errors.Add($"评论状态「{givenStatus}」未知");
        }

        if (errors.Count > 0)
        {
            return CommentSaveResult.Rejected(errors);
        }

        var operationId = Guid.CreateVersion7();
        var explicitStatus = draft.Status;
        draft = draft with
        {
            AuthorName = authorName,
            AuthorEmail = authorEmail,
            AuthorUrl = authorUrl,
            Body = body,
            IpAddress = before is null ? Clip(ClientAddresses.Normalize(draft.IpAddress), MaxIpLength) : null,
            UserAgent = before is null ? Clip(draft.UserAgent?.Trim(), MaxUserAgentLength) : null,
        };

        // Comment.Submitting：新评论前置准入校验（限流、嵌套深度、封禁等），排在 Normalize 与反垃圾云调用之前。
        if (before is null)
        {
            var submittingArgs = new CommentSubmitting(draft, content) { OperationId = operationId };
            await _hooks.DoAsync(CommentHooks.Submitting.For(type.Name), submittingArgs, cancellationToken);
            if (submittingArgs.IsVetoed)
            {
                return CommentSaveResult.Rejected(submittingArgs.VetoReasons);
            }
        }

        // Comment.Normalize：插件可改写草稿；新评论的 Status 还是调用方给的（null = 由规则定），「讨论」设置的分类规则在这里填上。
        // IP 与浏览器用户代理只在新建时记，先照 WordPress wp_new_comment 归一（IP 滤字符、UA 截到 254），关键词也按归一后的匹配
        draft = await _hooks.ApplyAsync(
            CommentHooks.Normalize.For(type.Name),
            draft,
            new CommentNormalizing(before, content) { HasExplicitStatus = explicitStatus is not null, OperationId = operationId },
            cancellationToken);

        string status;
        if (before is not null)
        {
            status = draft.Status ?? before.Status;
        }
        else if (explicitStatus is not null)
        {
            status = draft.Status ?? explicitStatus;
        }
        else
        {
            var canModerate = await _capabilities.HasAsync(_currentUser.Principal, Users.Capabilities.CommentsModerate, cancellationToken);
            status = _hooks.Apply(CommentHooks.InitialStatus.For(type.Name), draft.Status ?? (canModerate ? CommentStatus.Approved : CommentStatus.Pending), draft);
        }

        if (!CommentStatus.IsKnown(status))
        {
            return CommentSaveResult.Rejected([$"评论状态「{status}」未知"]);
        }

        draft = draft with { Body = _sanitizer.SanitizeInline(draft.Body), Status = status };
        if (string.IsNullOrWhiteSpace(draft.Body))
        {
            return CommentSaveResult.Rejected(["评论不能为空"]);
        }

        var saving = new CommentSaving(draft, before, content) { OperationId = operationId };
        await _hooks.DoAsync(CommentHooks.Saving.For(type.Name), saving, cancellationToken);
        if (saving.IsVetoed)
        {
            return CommentSaveResult.Rejected(saving.VetoReasons);
        }

        if (saving.IsDiscarded)
        {
            return CommentSaveResult.Discard();
        }

        draft = saving.Draft;
        if (row is null)
        {
            row = new CommentRecord
            {
                ContentId = draft.ContentId,
                ParentId = draft.ParentId,
                UserId = draft.UserId,
                AuthorName = draft.AuthorName,
                AuthorEmail = draft.AuthorEmail,
                AuthorUrl = draft.AuthorUrl,
                Body = draft.Body,
                Status = draft.Status!,
                AuthorIp = draft.IpAddress is { Length: > 0 } address ? address.Trim() : null,
                IpHash = draft.IpAddress is { Length: > 0 } ip ? await HashIpAsync(ip, cancellationToken) : null,
                AuthorUserAgent = Clip(draft.UserAgent?.Trim(), MaxUserAgentLength),
                Fields = SerializeFields(draft.Fields),
            };
            if (draft.Imported && draft.CreatedAt is { } importedAt)
            {
                // 保留原站的提交时间；DbContext 盖时间戳时见到已填的 CreatedAt 就不动
                row.CreatedAt = importedAt.UtcDateTime;
            }

            _db.Comments.Add(row);
        }
        else
        {
            row.ParentId = draft.ParentId;
            row.UserId = draft.UserId;
            row.AuthorName = draft.AuthorName;
            row.AuthorEmail = draft.AuthorEmail;
            row.AuthorUrl = draft.AuthorUrl;
            row.Body = draft.Body;
            if (row.Status != draft.Status)
            {
                // 编辑页把状态改成垃圾（或改出垃圾）也照「移进来记原状态、移出去清掉」，「不是垃圾评论」才回得去
                row.StatusBefore = StatusBeforeFor(before!, draft.Status!);
            }

            row.Status = draft.Status!;
            row.Fields = SerializeFields(draft.Fields);
            if (draft.CreatedAt is { } createdAt)
            {
                row.CreatedAt = createdAt.UtcDateTime;
            }
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _db.Entry(row).State = EntityState.Detached;
            throw new ContentConflictException($"评论 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }

        var comment = Map(row);
        InvalidateReadCaches(row.ContentId, affectPublic: comment.IsApproved || before?.IsApproved == true);
        ContentLog.CommentSaved(_logger, comment.Id, comment.ContentId, comment.Status);
        await _hooks.DoAsync(CommentHooks.Saved.For(type.Name), new CommentSaved(comment, before, before is null) { OperationId = operationId }, cancellationToken);
        if (before is null || before.Status != comment.Status)
        {
            await _hooks.DoAsync(
                CommentHooks.StatusChanged.For(type.Name),
                new CommentStatusChanged(comment, before?.Status, comment.Status) { Origin = draft.Origin },
                cancellationToken);
        }

        return CommentSaveResult.Saved(comment);
    }

    /// <inheritdoc />
    public async Task<Comment?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Comments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<CommentPage> QueryAsync(CommentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, CommentQuery.MaxPageSize);
        var source = _db.Comments.AsNoTracking().AsQueryable();
        if (query.ContentStatuses.Count > 0 || query.ContentTypes.Count > 0 || query.ExcludeProtectedContents)
        {
            var statuses = query.ContentStatuses;
            var types = query.ContentTypes;
            if (_contents is ContentStore core)
            {
                var allowed = core.CommentContentIds(types, statuses);
                source = source.Where(comment => allowed.Contains(comment.ContentId));
            }
            source = source.Where(comment => _db.Contents.Any(content => content.Id == comment.ContentId
                && (statuses.Count == 0 || statuses.Contains(content.Status))
                && (types.Count == 0 || types.Contains(content.Type))
                && (!query.ExcludeProtectedContents || content.Password == null)));
        }
        if (query.ContentId is { } contentId)
        {
            source = source.Where(c => c.ContentId == contentId);
        }

        if (query.ExcludeRestrictedAttachmentParents)
        {
            source = source.Where(comment => !_db.Contents.Any(owner => owner.Id == comment.ContentId && owner.Type == MediaContentType.Name) ||
                _db.MediaFiles.Any(file => file.ContentId == comment.ContentId && (file.AttachedTo == null ||
                    !_db.Contents.Any(parent => parent.Id == file.AttachedTo && parent.Status != ContentStatus.Published))));
        }

        if (query.Statuses.Count > 0)
        {
            var statuses = query.Statuses;
            source = source.Where(c => statuses.Contains(c.Status));
        }

        if (query.TopLevel)
        {
            source = source.Where(c => c.ParentId == null);
        }
        else if (query.ParentId is { } parentId)
        {
            source = source.Where(c => c.ParentId == parentId);
        }

        if (query.UserId is { } userId)
        {
            source = source.Where(c => c.UserId == userId);
        }

        if (query.AuthorEmail is { } authorEmail && authorEmail.Trim() is { Length: > 0 } email)
        {
            var lowered = email.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // EF 把 ToLower() 翻成 SQL 的 LOWER()，与区域性无关
            source = source.Where(c => c.AuthorEmail != null && c.AuthorEmail.ToLower() == lowered);
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            // 同 WP_Comment_Query 的搜索列：名字、邮箱、网址、IP、正文
            source = source.Where(c => EF.Functions.Like(ContentSearchFunctions.Fold(c.AuthorName)!, pattern, DatabaseDialect.LikeEscape)
                || (!query.PublicSearchOnly && c.AuthorEmail != null && EF.Functions.Like(ContentSearchFunctions.Fold(c.AuthorEmail)!, pattern, DatabaseDialect.LikeEscape))
                || (c.AuthorUrl != null && EF.Functions.Like(ContentSearchFunctions.Fold(c.AuthorUrl)!, pattern, DatabaseDialect.LikeEscape))
                || (!query.PublicSearchOnly && c.AuthorIp != null && EF.Functions.Like(ContentSearchFunctions.Fold(c.AuthorIp)!, pattern, DatabaseDialect.LikeEscape))
                || EF.Functions.Like(ContentSearchFunctions.Fold(c.Body)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (query.AfterId is { } afterId)
        {
            source = source.Where(c => c.Id > afterId);
            var totalCount = query.IncludeTotal ? await source.CountAsync(cancellationToken) : -1;
            var cursorRows = await source.OrderBy(static c => c.Id).Take(size).ToListAsync(cancellationToken);
            return new CommentPage([.. cursorRows.Select(Map)], 1, size, totalCount);
        }

        var total = query.IncludeTotal ? await source.CountAsync(cancellationToken) : -1;
        var offset = (long)(page - 1) * size;
        if (query.IncludeTotal && offset >= total)
            return new CommentPage([], page, size, total);
        source = query.Order == CommentOrder.NewestFirst
            ? source.OrderByDescending(static c => c.CreatedAt).ThenByDescending(static c => c.Id)
            : source.OrderBy(static c => c.CreatedAt).ThenBy(static c => c.Id);
        var rows = await source.Skip((int)offset).Take(size).ToListAsync(cancellationToken);
        return new CommentPage([.. rows.Select(Map)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CommentNode>> TreeAsync(long contentId, CancellationToken cancellationToken = default)
    {
        return (await QueryThreadAsync(new CommentThreadQuery(contentId), cancellationToken).ConfigureAwait(false)).Items;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, int>> CountsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);
        if (contentIds.Count == 0)
        {
            return new Dictionary<long, int>();
        }

        return await _db.Comments.AsNoTracking()
            .Where(c => contentIds.Contains(c.ContentId) && c.Status == CommentStatus.Approved)
            .GroupBy(static c => c.ContentId)
            .Select(static g => new { ContentId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(static x => x.ContentId, static x => x.Count, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Comment> SetStatusAsync(long id, string status, CancellationToken cancellationToken = default) =>
        SetStatusWithOriginAsync(id, status, CommentChangeOrigin.Unknown, cancellationToken);

    /// <inheritdoc />
    public async Task<Comment> SetStatusWithOriginAsync(long id, string status, CommentChangeOrigin origin, CancellationToken cancellationToken = default)
    {
        if (!CommentStatus.IsKnown(status))
        {
            throw new ContentException($"评论状态「{status}」未知");
        }

        var row = await _db.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"评论 {id} 不存在");
        return await SetStatusAsync(row, status, origin, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Comment> SetStatusVersionAsync(
        long id,
        int expectedVersion,
        string status,
        string? expectedStatus = null,
        CommentChangeOrigin origin = CommentChangeOrigin.Unknown,
        CancellationToken cancellationToken = default)
    {
        if (!CommentStatus.IsKnown(status))
        {
            throw new ContentException($"评论状态「{status}」未知");
        }

        if (expectedStatus is not null && !CommentStatus.IsKnown(expectedStatus))
        {
            throw new ContentException($"评论状态「{expectedStatus}」未知");
        }

        var row = await _db.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"评论 {id} 不存在");
        if (row.Version != expectedVersion || (expectedStatus is not null && !string.Equals(row.Status, expectedStatus, StringComparison.Ordinal)))
        {
            _db.Entry(row).State = EntityState.Detached;
            throw new ContentConflictException($"评论 {id} 已被别人修改，请重新读取后再操作");
        }

        return await SetStatusAsync(row, status, origin, cancellationToken);
    }

    private async Task<Comment> SetStatusAsync(CommentRecord row, string status, CommentChangeOrigin origin, CancellationToken cancellationToken)
    {
        var before = Map(row);
        if (before.Status == status)
        {
            return before;
        }

        row.StatusBefore = StatusBeforeFor(before, status);
        row.Status = status;
        await SaveModerationAsync(row, cancellationToken);
        InvalidateReadCaches(row.ContentId, affectPublic: before.Status == CommentStatus.Approved || status == CommentStatus.Approved);
        var comment = Map(row);
        var type = (await _db.Contents.AsNoTracking().Where(c => c.Id == row.ContentId).Select(static c => c.Type).FirstOrDefaultAsync(cancellationToken)) ?? "";
        await _hooks.DoAsync(CommentHooks.StatusChanged.For(type), new CommentStatusChanged(comment, before.Status, status) { Origin = origin }, cancellationToken);
        return comment;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        await DeleteRowAsync(row, cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteVersionAsync(
        long id,
        int expectedVersion,
        string? expectedStatus = null,
        bool leafOnly = false,
        CancellationToken cancellationToken = default)
    {
        if (expectedStatus is not null && !CommentStatus.IsKnown(expectedStatus))
        {
            throw new ContentException($"评论状态「{expectedStatus}」未知");
        }

        var isSqlite = _db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
        if (isSqlite)
        {
            var snapshot = await _db.Comments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (snapshot is null)
            {
                return false;
            }

            if (snapshot.Version != expectedVersion || (expectedStatus is not null && !string.Equals(snapshot.Status, expectedStatus, StringComparison.Ordinal)))
            {
                throw new ContentConflictException($"评论 {id} 已被别人修改，请重新读取后再操作");
            }

            var type = (await _db.Contents.AsNoTracking().Where(c => c.Id == snapshot.ContentId).Select(static c => c.Type).FirstOrDefaultAsync(cancellationToken)) ?? "";
            var deleted = leafOnly
                ? await _db.Comments
                    .Where(c => c.Id == id && c.Version == expectedVersion && (expectedStatus == null || c.Status == expectedStatus) && !_db.Comments.Any(child => child.ParentId == c.Id))
                    .ExecuteDeleteAsync(cancellationToken)
                : await _db.Comments
                    .Where(c => c.Id == id && c.Version == expectedVersion && (expectedStatus == null || c.Status == expectedStatus))
                    .ExecuteDeleteAsync(cancellationToken);

            if (deleted == 0)
            {
                var current = await _db.Comments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
                if (current is null)
                {
                    return false;
                }

                if (current.Version != expectedVersion || (expectedStatus is not null && !string.Equals(current.Status, expectedStatus, StringComparison.Ordinal)))
                {
                    throw new ContentConflictException($"评论 {id} 已被别人修改，请重新读取后再操作");
                }

                if (leafOnly && await _db.Comments.AsNoTracking().AnyAsync(child => child.ParentId == id, cancellationToken))
                {
                    return false;
                }

                return false;
            }

            InvalidateReadCaches(snapshot.ContentId, affectPublic: true);
            await _hooks.DoAsync(CommentHooks.Deleted.For(type), new CommentRef(snapshot.Id, snapshot.ContentId), cancellationToken);
            return true;
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
        var lockedIds = await _db.Database.SqlQuery<long>($"SELECT id FROM comments WHERE id = {id} FOR UPDATE").ToListAsync(cancellationToken);
        if (lockedIds.Count == 0)
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return false;
        }

        var lockedRow = await _db.Comments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (lockedRow is null)
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return false;
        }

        if (lockedRow.Version != expectedVersion || (expectedStatus is not null && !string.Equals(lockedRow.Status, expectedStatus, StringComparison.Ordinal)))
        {
            throw new ContentConflictException($"评论 {id} 已被别人修改，请重新读取后再操作");
        }

        if (leafOnly && await _db.Comments.AsNoTracking().AnyAsync(child => child.ParentId == id, cancellationToken))
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return false;
        }

        var contentType = (await _db.Contents.AsNoTracking().Where(c => c.Id == lockedRow.ContentId).Select(static c => c.Type).FirstOrDefaultAsync(cancellationToken)) ?? "";
        var removed = await _db.Comments
            .Where(c => c.Id == id && c.Version == expectedVersion && (expectedStatus == null || c.Status == expectedStatus))
            .ExecuteDeleteAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        if (removed == 0)
        {
            throw new ContentConflictException($"评论 {id} 已被别人修改，请重新读取后再操作");
        }

        InvalidateReadCaches(lockedRow.ContentId, affectPublic: true);
        await _hooks.DoAsync(CommentHooks.Deleted.For(contentType), new CommentRef(lockedRow.Id, lockedRow.ContentId), cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<Comment?> TrashOrDeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var before = Map(row);
        if (CommentStatus.CanPermanentlyDelete(before.Status))
        {
            await DeleteRowAsync(row, cancellationToken);
        }
        else
        {
            await SetStatusAsync(row, CommentStatus.Trashed, CommentChangeOrigin.Manual, cancellationToken);
        }

        return before;
    }

    private async Task DeleteRowAsync(CommentRecord row, CancellationToken cancellationToken)
    {
        var type = (await _db.Contents.AsNoTracking().Where(c => c.Id == row.ContentId).Select(static c => c.Type).FirstOrDefaultAsync(cancellationToken)) ?? "";
        // 数据库执行级联。条件不匹配时父评论与所有回复都保留，本作用域也没有待删除的回复。
        var deleted = await _db.Comments.Where(c => c.Id == row.Id && c.Version == row.Version && c.Status == row.Status)
            .ExecuteDeleteAsync(cancellationToken);
        _db.Entry(row).State = EntityState.Detached;
        if (deleted == 0)
        {
            throw new ContentConflictException($"评论 {row.Id} 已被别人修改，请重新读取后再操作");
        }

        InvalidateReadCaches(row.ContentId, affectPublic: true);
        await _hooks.DoAsync(CommentHooks.Deleted.For(type), new CommentRef(row.Id, row.ContentId), cancellationToken);
    }

    private async Task SaveModerationAsync(CommentRecord row, CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _db.Entry(row).State = EntityState.Detached;
            throw new ContentConflictException($"评论 {row.Id} 已被别人修改，请重新读取后再操作", ex);
        }
    }

    private static Comment Map(CommentRecord row) => new()
    {
        Id = row.Id,
        ContentId = row.ContentId,
        ParentId = row.ParentId,
        UserId = row.UserId,
        AuthorName = row.AuthorName,
        AuthorEmail = row.AuthorEmail,
        AuthorUrl = row.AuthorUrl,
        Body = row.Body,
        Status = row.Status,
        AuthorIp = row.AuthorIp,
        IpHash = row.IpHash,
        AuthorUserAgent = row.AuthorUserAgent,
        StatusBefore = row.StatusBefore,
        Fields = DeserializeFields(row.Fields),
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
        UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)),
        Version = row.Version,
    };

    private static string SerializeFields(IReadOnlyDictionary<string, JsonElement> fields) =>
        fields.Count == 0 ? "{}" : JsonSerializer.Serialize(new Dictionary<string, JsonElement>(fields), BlockTreeJsonContext.Default.DictionaryStringJsonElement);

    private static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>
    /// 改状态后要记下的「之前的状态」（同 WordPress 的 <c>_wp_trash_meta_status</c>）：移进垃圾或回收站记下原状态（在回收站里标垃圾记下的是 trashed）；
    /// 移出去清掉；回到记着的那个状态（垃圾 ↔ 回收站之间的「恢复」）也清掉——wp_untrash_comment / wp_unspam_comment 设完状态就删这条记录。
    /// </summary>
    private static string? StatusBeforeFor(Comment before, string status) =>
        (status is CommentStatus.Spam or CommentStatus.Trashed) && status != before.StatusBefore ? before.Status : null;

    /// <summary>截到最长这么多个字符（不劈开代理对）；空白为 <see langword="null"/>。</summary>
    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.Length <= max)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[max - 1]) ? max - 1 : max;
        return value[..length];
    }

    /// <summary>IP 只存哈希：以站点 UID 做盐，同一站点内可比对、跨站点不可反查。</summary>
    private async Task<string> HashIpAsync(string ip, CancellationToken cancellationToken)
    {
        _salt ??= (await _db.Sites.AsNoTracking().OrderBy(static s => s.Id).Select(static s => s.Uid).FirstOrDefaultAsync(cancellationToken)).ToString("N");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(_salt + "|" + ip.Trim())));
    }
    private void InvalidateReadCaches(long contentId, bool affectPublic)
    {
        _threadReads.Clear();
        _locationReads.Clear();
        if (affectPublic)
        {
            _cache?.RemoveByTag(CacheTags.Content(contentId));
            _cache?.RemoveByTag(CacheTags.Comments);
        }
    }

}
