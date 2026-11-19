using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;

namespace NetPress.Contents;

/// <summary>专用作用域使回滚后的 EF 跟踪状态不会进入本次导入的下一条内容。</summary>
internal sealed class ContentGroupCreator(IServiceScopeFactory scopes, NetPressDbContext callerDatabase) : IContentGroupCreator
{
    public async Task<IReadOnlyList<Content>> CreateGroupAsync(int count,
        Func<IReadOnlyList<long>, IReadOnlyList<ContentDraft>> prepareDrafts, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentNullException.ThrowIfNull(prepareDrafts);
        if (callerDatabase.Database.CurrentTransaction is not null)
            throw new ContentException("已有写事务时不能另行提交一组新内容。");
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (services.GetService<IContentIdReservation>() is not { } allocator ||
            services.GetRequiredService<IContentStore>() is not ContentStore store)
        {
            throw new ContentException("当前内容存储不支持整组创建。");
        }
        return await store.CreateGroupAsync(allocator, count, prepareDrafts, cancellationToken);
    }
}
