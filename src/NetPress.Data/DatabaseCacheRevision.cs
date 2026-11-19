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

/// <summary>按顺序比较同一连接上读取的数据库标记，返回本 Shell 内单调递增的缓存代数。</summary>
public sealed class DatabaseCacheRevision(DbConnection connection, string query) : IDisposable
{
    private readonly SemaphoreSlim _reader = new(1, 1);
    private string? _previous;
    private long _generation;
    private long _startedRead;
    private long _completedRead;
    private readonly bool _sharedCounter;

    private DatabaseCacheRevision(DbConnection connection, string query, bool sharedCounter) : this(connection, query) =>
        _sharedCounter = sharedCounter;

    /// <summary>观察迁移安装的公开输出计数。业务写和计数在同一事务中提交，多个节点读到相同版本。</summary>
    /// <param name="connection">由观察者独占并负责释放的连接。</param>
    public static DatabaseCacheRevision ForPublicPages(DbConnection connection) =>
        new(connection, $"SELECT CASE WHEN observing = 1 THEN revision ELSE 0 END FROM {PublicOutputRevisionTables.Name} WHERE id = 1", true);

    /// <summary>读取已提交视图。连接重开后即使底层标记相同，也从新代开始。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async ValueTask<long> ReadAsync(CancellationToken cancellationToken = default)
    {
        var startedAtEntry = Volatile.Read(ref _startedRead);
        await _reader.WaitAsync(cancellationToken);
        try
        {
            // 只有在本次调用进入后才开始的成功查询，才能覆盖本次观察。
            // 已经开始的查询可能看不到调用进入前刚提交的写入。
            if (_completedRead > startedAtEntry)
                return _generation;
            var read = Interlocked.Increment(ref _startedRead);
            if (connection.State != ConnectionState.Open)
            {
                _previous = null;
                await connection.OpenAsync(cancellationToken);
            }
            await using var command = connection.CreateCommand();
            command.CommandText = query;
            var value = await command.ExecuteObservedScalarAsync(cancellationToken);
            if (value is null or DBNull)
                throw new InvalidOperationException("数据库未返回有效的缓存版本。");
            if (_sharedCounter)
            {
                _generation = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                if (_generation == 0)
                {
                    // 首个实际缓存请求激活观察。数据库负责等候此前已经写入、尚未提交的业务事务。
                    command.CommandText = $"UPDATE {PublicOutputRevisionTables.Name} SET observing = 1 WHERE id = 1 AND observing = 0";
                    await command.ExecuteObservedNonQueryAsync(cancellationToken);
                    command.CommandText = query;
                    _generation = Convert.ToInt64(await command.ExecuteObservedScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
                    if (_generation < 1)
                        throw new InvalidOperationException("数据库未能启用公开输出版本。");
                }
            }
            else
            {
                var marker = Convert.ToString(value, CultureInfo.InvariantCulture);
                if (!string.Equals(marker, _previous, StringComparison.Ordinal))
                {
                    _previous = marker;
                    _generation++;
                }
            }
            _completedRead = read;
            return _generation;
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

    /// <inheritdoc />
    public void Dispose()
    {
        connection.Dispose();
        _reader.Dispose();
    }
}
