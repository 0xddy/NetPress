using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Hooks;

namespace NetPress.Media;

/// <summary>
/// 媒体内容删除提交参与者：无论从媒体库还是通用内容存储（如 <c>DELETE /api/v1/content/media/{id}</c>）删除 <c>media</c> 内容，
/// 都在同一事务内清理引用它的特色图外键并递增引用内容的版本号与更新时间，事务提交后再清理物理文件、失效内容缓存并触发 <see cref="MediaHooks.Deleted"/>。
/// </summary>
internal sealed class MediaDeleteParticipant(
    NetPressDbContext db,
    IFileStoreResolver files,
    IHooks hooks,
    TimeProvider time,
    ILogger<MediaLibrary> logger,
    IObjectCache? cache = null) : IContentCommitParticipant
{
    public ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken)
    {
        if (!string.Equals(content.Type, MediaContentType.Name, StringComparison.Ordinal))
        {
            return ValueTask.CompletedTask;
        }

        return PrepareCoreAsync(content.Id, db, files, hooks, time, logger, cache, cancellationToken);
    }

    internal static async ValueTask PrepareCoreAsync(
        long id,
        NetPressDbContext db,
        IFileStoreResolver files,
        IHooks hooks,
        TimeProvider time,
        ILogger<MediaLibrary> logger,
        IObjectCache? cache,
        CancellationToken cancellationToken)
    {
        var file = await db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(f => f.ContentId == id, cancellationToken);
        var contentRow = file is null
            ? null
            : await db.Contents.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        var item = file is not null && contentRow is not null ? MediaLibrary.MapRecord(contentRow, file, files) : null;
        var paths = file is null ? [] : MediaLibrary.CollectFilePaths(file);
        var storage = file?.Storage;

        var now = time.GetUtcNow().UtcDateTime;
        var affected = await db.Contents.AsNoTracking()
            .Where(c => c.FeaturedMediaId == id)
            .Select(static c => new { c.Id, c.Type })
            .ToListAsync(cancellationToken);
        if (affected.Count > 0)
        {
            await db.Contents
                .Where(c => c.FeaturedMediaId == id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(static c => c.FeaturedMediaId, (long?)null)
                    .SetProperty(static c => c.Version, static c => c.Version + 1)
                    .SetProperty(static c => c.UpdatedAt, now), cancellationToken);
            // 释放同一作用域内已跟踪的引用内容行，防止后续读取/保存继续命中旧版本号快照
            var affectedIds = affected.Select(static a => a.Id).ToHashSet();
            foreach (var entry in db.ChangeTracker.Entries<NetPress.Data.Entities.ContentRecord>().Where(e => affectedIds.Contains(e.Entity.Id)).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }

        await db.AfterSaveAsync(async token =>
        {
            if (affected.Count > 0 && cache is not null)
            {
                cache.RemoveByTag(CacheTags.Contents);
                cache.RemoveByTag(CacheTags.AnyType);
                foreach (var affectedType in affected.Select(static a => a.Type).Distinct(StringComparer.Ordinal))
                {
                    cache.RemoveByTag(CacheTags.Type(affectedType));
                }

                foreach (var affectedItem in affected)
                {
                    cache.RemoveByTag(CacheTags.Content(affectedItem.Id));
                }
            }

            if (item is not null && storage is not null)
            {
                var store = files.GetRequired(storage);
                foreach (var path in paths)
                {
                    try
                    {
                        await store.DeleteAsync(path, token);
                    }
                    catch (IOException ex)
                    {
                        MediaLog.DeleteFileFailed(logger, ex, path);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        MediaLog.DeleteFileFailed(logger, ex, path);
                    }
                }

                MediaLog.Deleted(logger, id, item.Path);
                await hooks.DoAsync(MediaHooks.Deleted, item, token);
            }
        }, cancellationToken);
    }
}
