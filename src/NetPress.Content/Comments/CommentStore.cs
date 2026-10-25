using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Comments;

/// <summary>
/// <see cref="ICommentStore"/> 的 EF 实现，请求作用域。写入路径：内容要存在、已发布且开了评论 → 作者（登录用户或访客）→ 正文清洗 →
/// 初始状态（<c>Comment.InitialStatus</c>）→ <c>Comment.Saving</c>（可否决）→ 并发检查并写库 → <c>Comment.Saved</c> / <c>StatusChanged</c>。
/// </summary>
public sealed class CommentStore : ICommentStore
{
    private const int MaxBodyLength = 20000;

    private readonly NetPressDbContext _db;
    private readonly IContentStore _contents;
    private readonly IContentTypeRegistry _types;
    private readonly IUserDirectory _users;
    private readonly ICurrentUser _currentUser;
    private readonly ICapabilityChecker _capabilities;
    private readonly IRichTextSanitizer _sanitizer;
    private readonly IHooks _hooks;
    private readonly ILogger<CommentStore> _logger;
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
    public CommentStore(
        NetPressDbContext db,
        IContentStore contents,
        IContentTypeRegistry types,
        IUserDirectory users,
        ICurrentUser currentUser,
        ICapabilityChecker capabilities,
        IRichTextSanitizer sanitizer,
        IHooks hooks,
        ILogger<CommentStore> logger)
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
        _contents = contents;
        _types = types;
        _users = users;
        _currentUser = currentUser;
        _capabilities = capabilities;
        _sanitizer = sanitizer;
        _hooks = hooks;
        _logger = logger;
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
        if (!type.Supports.HasFlag(ContentFeature.Comments))
        {
            errors.Add($"内容类型 {type.Name} 不开放评论");
        }
        else if (before is null && !content.IsPublished)
        {
            errors.Add("内容未发布，不能评论");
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

            if (authorName.Length == 0)
            {
                errors.Add("访客评论必须填名字");
            }
            else if (authorName.Length > 200)
            {
                errors.Add("名字最长 200 个字符");
            }

            if (string.IsNullOrEmpty(authorEmail))
            {
                errors.Add("访客评论必须填邮箱");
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
            if (parent is null || parent.ContentId != draft.ContentId)
            {
                errors.Add($"回复的评论 {parentId} 不存在或不属于这条内容");
            }
            else if (draft.Id == parentId)
            {
                errors.Add("评论不能回复自己");
            }
        }

        string status;
        if (before is null)
        {
            var canModerate = await _capabilities.HasAsync(_currentUser.Principal, Users.Capabilities.CommentsModerate, cancellationToken);
            status = draft.Status ?? _hooks.Apply(CommentHooks.InitialStatus.For(type.Name), canModerate ? CommentStatus.Approved : CommentStatus.Pending, draft);
        }
        else
        {
            status = draft.Status ?? before.Status;
        }

        if (!CommentStatus.IsKnown(status))
        {
            errors.Add($"评论状态「{status}」未知");
        }

        if (errors.Count > 0)
        {
            return CommentSaveResult.Rejected(errors);
        }

        draft = draft with
        {
            AuthorName = authorName,
            AuthorEmail = authorEmail,
            AuthorUrl = authorUrl,
            Body = _sanitizer.SanitizeInline(body),
            Status = status,
        };

        var saving = new CommentSaving(draft, before, content);
        await _hooks.DoAsync(CommentHooks.Saving.For(type.Name), saving, cancellationToken);
        if (saving.IsVetoed)
        {
            return CommentSaveResult.Rejected(saving.VetoReasons);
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
                Fields = SerializeFields(draft.Fields),
            };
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
            throw new ContentConflictException($"评论 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }

        var comment = Map(row);
        ContentLog.CommentSaved(_logger, comment.Id, comment.ContentId, comment.Status);
        await _hooks.DoAsync(CommentHooks.Saved.For(type.Name), new CommentSaved(comment, before, before is null), cancellationToken);
        if (before is null || before.Status != comment.Status)
        {
            await _hooks.DoAsync(CommentHooks.StatusChanged.For(type.Name), new CommentStatusChanged(comment, before?.Status, comment.Status), cancellationToken);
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
        if (query.ContentId is { } contentId)
        {
            source = source.Where(c => c.ContentId == contentId);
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

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + EscapeLike(query.Search.Trim()) + "%";
            // 同 WP_Comment_Query 的搜索列：名字、邮箱、网址、IP、正文
            source = source.Where(c => EF.Functions.Like(c.AuthorName, pattern, "\\")
                || (c.AuthorEmail != null && EF.Functions.Like(c.AuthorEmail, pattern, "\\"))
                || (c.AuthorUrl != null && EF.Functions.Like(c.AuthorUrl, pattern, "\\"))
                || (c.AuthorIp != null && EF.Functions.Like(c.AuthorIp, pattern, "\\"))
                || EF.Functions.Like(c.Body, pattern, "\\"));
        }

        var total = await source.CountAsync(cancellationToken);
        source = query.Order == CommentOrder.NewestFirst
            ? source.OrderByDescending(static c => c.CreatedAt).ThenByDescending(static c => c.Id)
            : source.OrderBy(static c => c.CreatedAt).ThenBy(static c => c.Id);
        var rows = await source.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new CommentPage([.. rows.Select(Map)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CommentNode>> TreeAsync(long contentId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.Comments.AsNoTracking()
            .Where(c => c.ContentId == contentId && c.Status == CommentStatus.Approved)
            .OrderBy(static c => c.CreatedAt).ThenBy(static c => c.Id)
            .ToListAsync(cancellationToken);
        var byParent = rows.ToLookup(static r => r.ParentId);
        return Build(null);

        List<CommentNode> Build(long? parentId) => [.. byParent[parentId].Select(r => new CommentNode(Map(r), Build(r.Id)))];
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
    public async Task<Comment> SetStatusAsync(long id, string status, CancellationToken cancellationToken = default)
    {
        if (!CommentStatus.IsKnown(status))
        {
            throw new ContentException($"评论状态「{status}」未知");
        }

        var row = await _db.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"评论 {id} 不存在");
        var before = Map(row);
        if (before.Status == status)
        {
            return before;
        }

        row.Status = status;
        await _db.SaveChangesAsync(cancellationToken);
        var comment = Map(row);
        var type = (await _db.Contents.AsNoTracking().Where(c => c.Id == row.ContentId).Select(static c => c.Type).FirstOrDefaultAsync(cancellationToken)) ?? "";
        await _hooks.DoAsync(CommentHooks.StatusChanged.For(type), new CommentStatusChanged(comment, before.Status, status), cancellationToken);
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

        var type = (await _db.Contents.AsNoTracking().Where(c => c.Id == row.ContentId).Select(static c => c.Type).FirstOrDefaultAsync(cancellationToken)) ?? "";
        _db.Comments.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
        await _hooks.DoAsync(CommentHooks.Deleted.For(type), new CommentRef(row.Id, row.ContentId), cancellationToken);
        return true;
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

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>IP 只存哈希：以站点 UID 做盐，同一站点内可比对、跨站点不可反查。</summary>
    private async Task<string> HashIpAsync(string ip, CancellationToken cancellationToken)
    {
        _salt ??= (await _db.Sites.AsNoTracking().OrderBy(static s => s.Id).Select(static s => s.Uid).FirstOrDefaultAsync(cancellationToken)).ToString("N");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(_salt + "|" + ip.Trim())));
    }
}
