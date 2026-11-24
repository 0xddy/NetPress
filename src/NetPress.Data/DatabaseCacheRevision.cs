using System.Data;
using System.Data.Common;
using System.Globalization;
using NetPress.Diagnostics;

namespace NetPress.Data;

/// <summary>可检查其他连接已提交写入的数据库提供者。没有这种能力的提供者不启用共享的页面缓存。</summary>
public interface IDatabaseCacheRevisionProvider
{
    /// <summary>为当前 Shell 创建只读观察连接。观察者与 Shell 一起释放。</summary>
    /// <param name="connectionString">站点连接串。</param>
    DatabaseCacheRevision CreateCacheRevision(string connectionString);
}

/// <summary>数据库提供者对公开输出的事务版本支持。不同观察连接可比较同一持久计数。</summary>
public interface IPublicPageRevisionProvider
{
    /// <summary>创建本 Shell 使用的公开输出观察者。</summary>
    /// <param name="connectionString">站点连接串。</param>
    DatabaseCacheRevision CreatePageRevision(string connectionString);
}

/// <summary>同一已提交快照内的公开版本及上一次必须立即失效的版本。</summary>
/// <param name="Revision">当前公开版本。</param>
/// <param name="ImmediateRevision">页面创建版本须大于或等于此值才可继续使用。</param>
public readonly record struct PublicOutputVersion(long Revision, long ImmediateRevision);

/// <summary>按顺序比较同一连接上读取的数据库标记，返回本 Shell 内单调递增的缓存代数。</summary>
public sealed class DatabaseCacheRevision(DbConnection connection, string query) : IDisposable
{
    private readonly SemaphoreSlim _reader = new(1, 1);
    private string? _previous;
    private long _generation;
    private long _startedRead;
    private long _completedRead;
    private long? _immediateRevision;
    private readonly string? _observedTable;
    private readonly bool _hasEditorial;

    private DatabaseCacheRevision(DbConnection connection, string query, string observedTable, bool hasEditorial) : this(connection, query)
    {
        _observedTable = observedTable;
        _hasEditorial = hasEditorial;
    }

    /// <summary>观察迁移安装的公开输出计数。业务写和计数在同一事务中提交，多个节点读到相同版本。</summary>
    /// <param name="connection">由观察者独占并负责释放的连接。</param>
    public static DatabaseCacheRevision ForPublicPages(DbConnection connection) =>
        new(connection, $"SELECT CASE WHEN observing = 1 THEN revision ELSE 0 END FROM {PublicOutputRevisionTables.Name} WHERE id = 1", PublicOutputRevisionTables.Name, hasEditorial: true);

    /// <summary>观察指定惰性版本计数表（首次实际读取时把 <c>observing</c> 置 1）。</summary>
    /// <param name="connection">由观察者独占并负责释放的连接。</param>
    /// <param name="tableName">版本表名（需包含 <c>id</c>、<c>revision</c> 与 <c>observing</c> 列）。</param>
    public static DatabaseCacheRevision ForObservedCounter(DbConnection connection, string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        return new(connection, $"SELECT CASE WHEN observing = 1 THEN revision ELSE 0 END FROM {tableName} WHERE id = 1", tableName, hasEditorial: false);
    }

    /// <summary>读取已提交视图。连接重开后即使底层标记相同，也从新代开始。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async ValueTask<long> ReadAsync(CancellationToken cancellationToken = default) =>
        (await ReadAsync(includeEditorial: false, cancellationToken)).Revision;

    /// <summary>在同一条读取中取得页面版本和普通编辑边界。尚未升级的数据库保持立即失效。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async ValueTask<PublicOutputVersion> ReadPageVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await ReadAsync(_hasEditorial, cancellationToken);
        }
        catch (DbException) when (_hasEditorial && !cancellationToken.IsCancellationRequested)
        {
            var revision = await ReadAsync(cancellationToken);
            return new PublicOutputVersion(revision, revision);
        }
    }

    private async ValueTask<PublicOutputVersion> ReadAsync(bool includeEditorial, CancellationToken cancellationToken)
    {
        var startedAtEntry = Volatile.Read(ref _startedRead);
        await _reader.WaitAsync(cancellationToken);
        try
        {
            // 只有在本次调用进入后才开始的成功查询，才能覆盖本次观察。
            // 已经开始的查询可能看不到调用进入前刚提交的写入。
            if (_completedRead > startedAtEntry && (!includeEditorial || _immediateRevision.HasValue))
                return new PublicOutputVersion(_generation, _immediateRevision ?? _generation);
            var read = Interlocked.Increment(ref _startedRead);
            if (connection.State != ConnectionState.Open)
            {
                _previous = null;
                await connection.OpenAsync(cancellationToken);
            }
            await using var command = connection.CreateCommand();
            _immediateRevision = null;
            if (_observedTable is { } table)
            {
                var version = await ReadVersionAsync(command, includeEditorial, cancellationToken);
                if (version.Revision == 0)
                {
                    // 首个实际缓存请求激活观察。数据库负责等候此前已经写入、尚未提交的业务事务。
                    command.CommandText = $"UPDATE {table} SET observing = 1 WHERE id = 1 AND observing = 0";
                    await command.ExecuteObservedNonQueryAsync(cancellationToken);
                    version = await ReadVersionAsync(command, includeEditorial, cancellationToken);
                    if (version.Revision < 1)
                        throw new InvalidOperationException("数据库未能启用缓存版本。");
                }
                _generation = version.Revision;
                if (includeEditorial)
                    _immediateRevision = version.ImmediateRevision;
            }
            else
            {
                command.CommandText = query;
                var value = await command.ExecuteObservedScalarAsync(cancellationToken);
                if (value is null or DBNull)
                    throw new InvalidOperationException("数据库未返回有效的缓存版本。");
                var marker = Convert.ToString(value, CultureInfo.InvariantCulture);
                if (!string.Equals(marker, _previous, StringComparison.Ordinal))
                {
                    _previous = marker;
                    _generation++;
                }
            }
            _completedRead = read;
            return new PublicOutputVersion(_generation, _immediateRevision ?? _generation);
        }
        catch (DbException)
        {
            _previous = null;
            await connection.CloseAsync();
            throw;
        }
        finally
        {
            _reader.Release();
        }
    }

    private async ValueTask<PublicOutputVersion> ReadVersionAsync(DbCommand command, bool includeEditorial, CancellationToken cancellationToken)
    {
        if (!includeEditorial)
        {
            command.CommandText = query;
            var value = await command.ExecuteObservedScalarAsync(cancellationToken);
            if (value is null or DBNull)
                throw new InvalidOperationException("数据库未返回有效的公开输出版本。");
            var revision = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            return new PublicOutputVersion(revision, revision);
        }
        command.CommandText = $"""
            SELECT CASE WHEN observing = 1 THEN revision ELSE 0 END,
                   CASE WHEN editorial_revision = revision THEN editorial_base ELSE revision END
            FROM {PublicOutputRevisionTables.Name} WHERE id = 1
            """;
        await using var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("数据库未返回有效的公开输出版本。");
        return new PublicOutputVersion(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        connection.Dispose();
        _reader.Dispose();
    }
}
