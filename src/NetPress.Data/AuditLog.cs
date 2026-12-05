using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Audit;
using NetPress.Data.Entities;
using NetPress.Kernel.Http;

namespace NetPress.Data;

/// <summary>
/// <see cref="IAuditLog"/> 的 EF 实现（表 <c>audit_log</c>，只追加）。宿主级单例（跨 Shell 重建共享同一队列与消费者），
/// 使用有界内存队列与后台单消费者微批落库：写请求热路径不阻塞在同步数据库事务与刷盘上；
/// <see cref="QueryAsync"/>、<see cref="ActorsAsync"/> 与宿主停机前会自动刷空已入队记录，
/// 保持同进程读写一致并在正常停机或 CLI 退出时不丢日志。
/// </summary>
public sealed class AuditLog(DbContextOptions<NetPressDbContext> dbOptions, TimeProvider time, ILogger<AuditLog>? logger = null) : IAuditLog, IAsyncDisposable
{
    private const int QueueCapacity = 4096;
    private const int BatchSize = 64;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly Channel<QueuedEntry> _channel = Channel.CreateBounded<QueuedEntry>(
        new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite,
        });

    private readonly object _gate = new();
    private readonly List<(long TargetSeq, TaskCompletionSource Waiter)> _flushWaiters = [];
    private long _enqueuedSeq;
    private long _persistedSeq;
    private long _flushRequestedSeq;
    private long _droppedCount;
    private CancellationTokenSource? _batchDelayCts;
    private Task? _consumerTask;
    private bool _disposing;

    /// <inheritdoc />
    public Task AppendAsync(AuditEntryDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Action);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.ObjectType);

        var record = new AuditRecord
        {
            At = (draft.At ?? time.GetUtcNow()).UtcDateTime,
            UserId = draft.UserId,
            UserName = Trim(draft.UserName, 256) ?? "",
            Action = draft.Action,
            ObjectType = draft.ObjectType,
            ObjectId = Trim(draft.ObjectId, 200),
            ObjectTitle = Trim(draft.ObjectTitle, 500),
            Summary = Trim(draft.Summary, 1000) ?? "",
            Details = draft.Details is { } details and not { ValueKind: JsonValueKind.Undefined } ? details.GetRawText() : null,
            // 写入方各取各的（审计模块只能引 SDK，拿到的是原样的 RemoteIpAddress）：落库前统一归一，IPv4 映射地址写回 IPv4
            Ip = Trim(ClientAddresses.Normalize(draft.Ip), 64),
        };

        long dropped = 0;
        lock (_gate)
        {
            if (_disposing)
            {
                return Task.CompletedTask;
            }

            var seq = _enqueuedSeq + 1;
            if (_channel.Writer.TryWrite(new QueuedEntry(seq, record)))
            {
                _enqueuedSeq = seq;
                _consumerTask ??= Task.Run(ConsumeLoopAsync, CancellationToken.None);
                if (_enqueuedSeq - _persistedSeq >= BatchSize)
                {
                    _batchDelayCts?.Cancel();
                }
            }
            else
            {
                _droppedCount++;
                if (_droppedCount == 1 || _droppedCount % 1000 == 0)
                {
                    dropped = _droppedCount;
                }
            }
        }

        if (dropped > 0 && logger is not null)
        {
            AuditQueueLog.QueueOverflow(logger, QueueCapacity, dropped);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await FlushAsync(cancellationToken).ConfigureAwait(false);
        await using var db = new NetPressDbContext(dbOptions, time);
        var rows = Filter(db.AuditLog.AsNoTracking(), query);
        var total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, AuditQuery.MaxPageSize);
        var items = await rows
            .OrderByDescending(static a => a.At).ThenByDescending(static a => a.Id)
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AuditPage([.. items.Select(ToEntry)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditActor>> ActorsAsync(CancellationToken cancellationToken = default)
    {
        await FlushAsync(cancellationToken).ConfigureAwait(false);
        await using var db = new NetPressDbContext(dbOptions, time);
        var groups = await db.AuditLog.AsNoTracking()
            .GroupBy(static a => new { a.UserId, a.UserName })
            .Select(static g => new { g.Key.UserId, g.Key.UserName, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. groups
                .OrderByDescending(static g => g.Count)
                .ThenBy(static g => g.UserName, StringComparer.Ordinal)
                .Select(static g => new AuditActor(g.UserId, g.UserName, g.Count)),
        ];
    }

    /// <summary>等待调用时刻之前已入队的审计记录全部完成落库尝试。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        Task waitTask;
        lock (_gate)
        {
            var target = _enqueuedSeq;
            if (_persistedSeq >= target || _consumerTask is null)
            {
                return Task.CompletedTask;
            }

            if (target > _flushRequestedSeq)
            {
                _flushRequestedSeq = target;
            }

            _batchDelayCts?.Cancel();
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _flushWaiters.Add((target, waiter));
            waitTask = waiter.Task;
        }

        return cancellationToken.CanBeCanceled ? waitTask.WaitAsync(cancellationToken) : waitTask;
    }

    /// <summary>停止接收新记录，并在有限时间内把已入队审计记录排空落库。</summary>
    public async ValueTask DisposeAsync()
    {
        Task? consumer;
        lock (_gate)
        {
            if (_disposing)
            {
                return;
            }

            _disposing = true;
            _channel.Writer.TryComplete();
            _batchDelayCts?.Cancel();
            consumer = _consumerTask;
        }

        if (consumer is not null)
        {
            try
            {
                await consumer.WaitAsync(DisposeFlushTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                if (logger is not null)
                {
                    AuditQueueLog.DisposeFlushTimedOut(logger, DisposeFlushTimeout);
                }
            }
        }
    }

    private async Task ConsumeLoopAsync()
    {
        var batch = new List<AuditRecord>(BatchSize);
        try
        {
            while (await _channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                batch.Clear();
                long batchMaxSeq = 0;

                while (batch.Count < BatchSize && _channel.Reader.TryRead(out var entry))
                {
                    batch.Add(entry.Record);
                    batchMaxSeq = entry.Seq;
                }

                if (batch.Count < BatchSize)
                {
                    CancellationTokenSource? delayCts = null;
                    lock (_gate)
                    {
                        if (!_disposing && _flushRequestedSeq <= _persistedSeq && (_enqueuedSeq - _persistedSeq) < BatchSize)
                        {
                            delayCts = new CancellationTokenSource();
                            _batchDelayCts = delayCts;
                        }
                    }

                    if (delayCts is not null)
                    {
                        try
                        {
                            await Task.Delay(FlushInterval, delayCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // FlushAsync、达到批大小或停机提前唤醒。
                        }
                        finally
                        {
                            lock (_gate)
                            {
                                if (ReferenceEquals(_batchDelayCts, delayCts))
                                {
                                    _batchDelayCts = null;
                                }
                            }

                            delayCts.Dispose();
                        }
                    }

                    while (batch.Count < BatchSize && _channel.Reader.TryRead(out var entry))
                    {
                        batch.Add(entry.Record);
                        batchMaxSeq = entry.Seq;
                    }
                }

                if (batch.Count > 0)
                {
                    await PersistBatchAsync(batch).ConfigureAwait(false);
                    CompletePersisted(batchMaxSeq);
                }
            }
        }
        finally
        {
            CompleteAllWaiters();
        }
    }

    private async Task PersistBatchAsync(List<AuditRecord> batch)
    {
        try
        {
            await using var db = new NetPressDbContext(dbOptions, time);
            db.AuditLog.AddRange(batch);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 审计落库失败仅记录告警，不得中断消费循环或阻塞读取端等待。
            if (logger is not null)
            {
                AuditQueueLog.BatchWriteFailed(logger, batch.Count, exception);
            }
        }
    }

    private void CompletePersisted(long seq)
    {
        List<TaskCompletionSource>? completed = null;
        lock (_gate)
        {
            if (seq > _persistedSeq)
            {
                _persistedSeq = seq;
            }

            for (var i = _flushWaiters.Count - 1; i >= 0; i--)
            {
                if (_flushWaiters[i].TargetSeq <= _persistedSeq)
                {
                    (completed ??= []).Add(_flushWaiters[i].Waiter);
                    _flushWaiters.RemoveAt(i);
                }
            }
        }

        if (completed is not null)
        {
            foreach (var waiter in completed)
            {
                waiter.TrySetResult();
            }
        }
    }

    private void CompleteAllWaiters()
    {
        List<TaskCompletionSource>? remaining = null;
        lock (_gate)
        {
            _persistedSeq = _enqueuedSeq;
            if (_flushWaiters.Count > 0)
            {
                remaining = new List<TaskCompletionSource>(_flushWaiters.Count);
                foreach (var (_, waiter) in _flushWaiters)
                {
                    remaining.Add(waiter);
                }

                _flushWaiters.Clear();
            }
        }

        if (remaining is not null)
        {
            foreach (var waiter in remaining)
            {
                waiter.TrySetResult();
            }
        }
    }

    private readonly record struct QueuedEntry(long Seq, AuditRecord Record);

    private static IQueryable<AuditRecord> Filter(IQueryable<AuditRecord> rows, AuditQuery query)
    {
        if (query.From is { } from)
        {
            var since = from.UtcDateTime;
            rows = rows.Where(a => a.At >= since);
        }

        if (query.To is { } to)
        {
            var until = to.UtcDateTime;
            rows = rows.Where(a => a.At <= until);
        }

        if (query.UserId is { } userId)
        {
            rows = userId == 0 ? rows.Where(static a => a.UserId == null) : rows.Where(a => a.UserId == userId);
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var action = query.Action.Trim();
            rows = rows.Where(a => a.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(query.ObjectType))
        {
            // 写前缀（content）时包含它的全部子类型（content:post…）；写全名（content:post）时精确匹配
            var objectType = query.ObjectType.Trim();
            var prefix = DatabaseDialect.EscapeLike(objectType) + ":%";
            rows = rows.Where(a => a.ObjectType == objectType || EF.Functions.Like(a.ObjectType, prefix, DatabaseDialect.LikeEscape));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            rows = rows.Where(a =>
                EF.Functions.Like(ContentSearchFunctions.Fold(a.Summary)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(a.UserName)!, pattern, DatabaseDialect.LikeEscape)
                || (a.ObjectTitle != null && EF.Functions.Like(ContentSearchFunctions.Fold(a.ObjectTitle)!, pattern, DatabaseDialect.LikeEscape)));
        }

        return rows;
    }

    private static string? Trim(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];

    private static AuditEntry ToEntry(AuditRecord row) => new()
    {
        Id = row.Id,
        At = new DateTimeOffset(row.At, TimeSpan.Zero),
        UserId = row.UserId,
        UserName = row.UserName,
        Action = row.Action,
        ObjectType = row.ObjectType,
        ObjectId = row.ObjectId,
        ObjectTitle = row.ObjectTitle,
        Summary = row.Summary,
        Details = Parse(row.Details),
        Ip = row.Ip,
    };

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

internal static partial class AuditQueueLog
{
    [LoggerMessage(EventId = 450, Level = LogLevel.Warning, Message = "审计日志队列已满（容量 {Capacity}），已累计丢弃 {DroppedCount} 条记录。")]
    public static partial void QueueOverflow(ILogger logger, int capacity, long droppedCount);

    [LoggerMessage(EventId = 451, Level = LogLevel.Warning, Message = "批量写入 {Count} 条审计日志失败。")]
    public static partial void BatchWriteFailed(ILogger logger, int count, Exception exception);

    [LoggerMessage(EventId = 452, Level = LogLevel.Warning, Message = "停机排空审计日志队列超时（{Timeout}）。")]
    public static partial void DisposeFlushTimedOut(ILogger logger, TimeSpan timeout);
}
