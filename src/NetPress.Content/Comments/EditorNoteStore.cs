using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;

namespace NetPress.Comments;

/// <summary>私有批注 EF 存储；仅此服务解除普通评论过滤，并立即限定为批注。</summary>
internal sealed class EditorNoteStore(NetPressDbContext db, IContentStore contents, IContentTypeRegistry types,
    IUserDirectory users, IRichTextSanitizer sanitizer, TimeProvider time, IStringLocalizer translator) : IEditorNoteStore
{
    private const string StatusKey = "_wp_note_status";
    private IQueryable<CommentRecord> Notes => db.Comments.IgnoreQueryFilters().Where(static row => row.IsEditorNote);

    public async ValueTask<IReadOnlyDictionary<long, int>> CountThreadsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        if (contentIds.Count == 0)
        {
            return new Dictionary<long, int>();
        }
        return await Notes.Where(row => row.ParentId == null && contentIds.Contains(row.ContentId))
            .GroupBy(static row => row.ContentId)
            .Select(static group => new { Id = group.Key, Count = group.Count() })
            .ToDictionaryAsync(static item => item.Id, static item => item.Count, cancellationToken);
    }

    public async ValueTask<CommentPage> QueryAsync(long contentId, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, CommentQuery.MaxPageSize);
        var query = Notes.AsNoTracking().Where(row => row.ContentId == contentId);
        var total = await query.CountAsync(cancellationToken);
        var skip = Math.Min((long)(page - 1) * pageSize, int.MaxValue);
        var rows = await query.OrderBy(static row => row.CreatedAt).ThenBy(static row => row.Id)
            .Skip((int)skip).Take(pageSize).ToListAsync(cancellationToken);
        return new CommentPage(rows.Select(Map).ToArray(), page, pageSize, total);
    }

    public async ValueTask<Comment?> GetAsync(long contentId, long id, CancellationToken cancellationToken = default)
    {
        var row = await Notes.AsNoTracking().SingleOrDefaultAsync(row => row.ContentId == contentId && row.Id == id, cancellationToken);
        return row is null ? null : Map(row);
    }

    public async ValueTask<Comment> SaveAsync(CommentDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var content = await contents.GetAsync(draft.ContentId, cancellationToken)
            ?? throw new ContentNotFoundException(translator["EditorNotes.ContentMissing"]);
        if (types.Find(content.Type)?.Supports.HasFlag(ContentFeature.EditorNotes) != true)
        {
            throw new ContentException(translator["EditorNotes.Unsupported"]);
        }

        var row = draft.Id is { } id
            ? await Notes.SingleOrDefaultAsync(row => row.ContentId == draft.ContentId && row.Id == id, cancellationToken)
                ?? throw new ContentNotFoundException(translator["EditorNotes.Missing"])
            : null;
        if (row is not null && row.Version != draft.Version)
        {
            throw new ContentConflictException(row.Id, draft.Version);
        }
        if (row is not null && !draft.Imported && row.Fields.Contains(StatusKey, StringComparison.Ordinal))
        {
            throw new ContentException(translator["EditorNotes.StatusRecordCannotBeEdited"]);
        }

        var status = draft.Status ?? row?.Status ?? CommentStatus.Pending;
        if (status is not (CommentStatus.Pending or CommentStatus.Approved) || draft.Body.Length > 20000)
        {
            throw new ContentException(translator["EditorNotes.Invalid"]);
        }

        var parentId = row is null ? draft.ParentId : row.ParentId;
        CommentRecord? parent = null;
        if (parentId is { } parentKey)
        {
            parent = await Notes.SingleOrDefaultAsync(note => note.Id == parentKey && note.ContentId == draft.ContentId, cancellationToken);
            if (parent is null || parent.ParentId is not null || !draft.Imported && parent.Status == CommentStatus.Approved)
            {
                throw new ContentException(translator["EditorNotes.ReplyUnavailable"]);
            }
        }

        if (row is not null && row.Status == CommentStatus.Approved && status == CommentStatus.Approved && !draft.Imported)
        {
            throw new ContentException(translator["EditorNotes.ReopenBeforeEditing"]);
        }

        var changedStatus = row is not null && row.Status != status;
        var body = sanitizer.SanitizeInline(draft.Body);
        var action = draft.Imported && draft.Fields.TryGetValue(StatusKey, out var supplied) && supplied.ValueKind == JsonValueKind.String
            && supplied.GetString() is "resolved" or "reopen" ? supplied.GetString() : null;
        if (string.IsNullOrWhiteSpace(body) && !changedStatus && (parentId is null || action is null))
        {
            throw new ContentException(translator["EditorNotes.Empty"]);
        }

        var author = draft.UserId is { } authorId ? await users.GetAsync(authorId, cancellationToken) : null;
        var authorName = author?.DisplayName ?? draft.AuthorName;
        if (string.IsNullOrWhiteSpace(authorName) || authorName.Length > 200)
        {
            throw new ContentException(translator["EditorNotes.AuthorInvalid"]);
        }

        if (row is null)
        {
            row = new CommentRecord
            {
                ContentId = draft.ContentId,
                ParentId = parentId,
                IsEditorNote = true,
                UserId = author?.Id,
                AuthorName = authorName,
                Body = body,
                Status = status,
                Fields = action is null ? "{}" : Fields(action),
                CreatedAt = draft.Imported && draft.CreatedAt is { } created ? created.UtcDateTime : time.GetUtcNow().UtcDateTime,
                Version = 1,
            };
            db.Comments.Add(row);
        }
        else
        {
            if (changedStatus && parentId is not null)
            {
                throw new ContentException(translator["EditorNotes.RootStatusOnly"]);
            }

            if (!changedStatus)
            {
                row.Body = body;
            }
            row.Status = status;
            if (changedStatus && !draft.Imported)
            {
                db.Comments.Add(new CommentRecord
                {
                    ContentId = row.ContentId,
                    ParentId = row.Id,
                    IsEditorNote = true,
                    UserId = author?.Id,
                    AuthorName = authorName,
                    Body = status == CommentStatus.Approved ? "" : body,
                    Status = status,
                    Fields = Fields(status == CommentStatus.Approved ? "resolved" : "reopen"),
                    Version = 1,
                });
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ContentConflictException(translator["EditorNotes.Conflict"], ex);
        }

        return Map(row);
    }

    public async ValueTask<bool> DeleteAsync(long contentId, long id, int version, CancellationToken cancellationToken = default)
    {
        var row = await Notes.SingleOrDefaultAsync(row => row.Id == id && row.ContentId == contentId, cancellationToken);
        if (row is null)
        {
            return false;
        }

        if (row.Version != version)
        {
            throw new ContentConflictException(id, version);
        }

        if (row.ParentId is { } parentId && await Notes.AnyAsync(parent => parent.Id == parentId
            && parent.Status == CommentStatus.Approved, cancellationToken))
        {
            throw new ContentException(translator["EditorNotes.ResolvedReplyCannotBeDeleted"]);
        }

        if (row.Fields.Contains(StatusKey, StringComparison.Ordinal))
        {
            throw new ContentException(translator["EditorNotes.StatusRecordCannotBeDeleted"]);
        }

        db.Comments.Remove(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ContentConflictException(translator["EditorNotes.Conflict"], ex);
        }

        return true;
    }

    private static string Fields(string action) => JsonSerializer.Serialize(
        new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [StatusKey] = JsonSerializer.SerializeToElement(action) },
        BlockTreeJsonContext.Default.DictionaryStringJsonElement);

    private static Comment Map(CommentRecord row) => new()
    {
        Id = row.Id,
        ContentId = row.ContentId,
        ParentId = row.ParentId,
        UserId = row.UserId,
        AuthorName = row.AuthorName,
        Body = row.Body,
        Status = row.Status,
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
        UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)),
        Version = row.Version,
        Fields = JsonSerializer.Deserialize(row.Fields, BlockTreeJsonContext.Default.DictionaryStringJsonElement)
            ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal),
    };
}
