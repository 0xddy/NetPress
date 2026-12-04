using NetPress.Caching;

namespace NetPress.Data;

/// <summary>记录当前进程经过宿主数据库上下文已提交公开写入的单调序号，供入口极速缓存避免热命中查库。</summary>
public sealed class LocalDatabaseWriteTracker
{
    private long _sequence;

    /// <summary>单调递增的本地写序号。</summary>
    public long Sequence => Volatile.Read(ref _sequence);

    /// <summary>标记发生了一次已提交且影响公开输出的数据库写入。</summary>
    public void NotifyWrite() => Interlocked.Increment(ref _sequence);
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
