using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using NetPress.Caching;

namespace NetPress.Data;

/// <summary>记录当前进程经过宿主数据库上下文提交写入的单调序号，供入口极速缓存避免热命中查库。</summary>
public sealed class LocalDatabaseWriteTracker
{
    private long _sequence;

    /// <summary>单调递增的本地写序号。</summary>
    public long Sequence => Volatile.Read(ref _sequence);

    /// <summary>标记发生了一次可能影响公开输出的数据库写入。</summary>
    public void NotifyWrite() => Interlocked.Increment(ref _sequence);
}

internal static class PublicOutputWriteFilter
{
    private static readonly ConditionalWeakTable<IModel, StrongBox<bool>> TrackedModels = new();

    /// <summary>仅当上下文模型中存在至少一张参与公开输出修订追踪的表时，其写入才需要提示入口极速缓存。</summary>
    public static bool ShouldNotify(DbContext? context) =>
        context is null || TrackedModels.GetValue(context.Model, _ => new StrongBox<bool>(
            PublicOutputRevisionTables.Enumerate(context).Any(static item => item.Tracked))).Value;
}

internal sealed class WriteTrackingCommandInterceptor(LocalDatabaseWriteTracker tracker) : DbCommandInterceptor
{
    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        TrackIfMutating(eventData);
        return base.NonQueryExecuted(command, eventData, result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        TrackIfMutating(eventData);
        return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        TrackIfMutating(eventData);
        return base.ReaderExecuted(command, eventData, result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        TrackIfMutating(eventData);
        return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        TrackIfMutating(eventData);
        return base.ScalarExecuted(command, eventData, result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        TrackIfMutating(eventData);
        return base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
    }

    private void TrackIfMutating(CommandExecutedEventData eventData)
    {
        if (eventData.CommandSource == CommandSource.ExecuteSqlRaw
            || (eventData.CommandSource is CommandSource.SaveChanges or CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete
                && PublicOutputWriteFilter.ShouldNotify(eventData.Context)))
        {
            tracker.NotifyWrite();
        }
    }
}

internal sealed class WriteTrackingTransactionInterceptor(LocalDatabaseWriteTracker tracker) : DbTransactionInterceptor
{
    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (PublicOutputWriteFilter.ShouldNotify(eventData.Context))
        {
            tracker.NotifyWrite();
        }
        base.TransactionCommitted(transaction, eventData);
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (PublicOutputWriteFilter.ShouldNotify(eventData.Context))
        {
            tracker.NotifyWrite();
        }
        return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
    }
}

internal sealed class PublicOutputRevisionAdapter(DatabaseCacheRevision? revision, LocalDatabaseWriteTracker tracker) : IPublicOutputRevision
{
    public long LocalWriteSequence => tracker.Sequence;

    public async ValueTask<PublicOutputRevisionSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (revision is null)
        {
            return default;
        }

        var version = await revision.ReadPageVersionAsync(cancellationToken);
        return new PublicOutputRevisionSnapshot(version.Revision, version.ImmediateRevision);
    }
}
