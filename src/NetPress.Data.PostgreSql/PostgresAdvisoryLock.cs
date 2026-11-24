using NetPress.Diagnostics;
using NetPress.Plugins;
using Npgsql;

namespace NetPress.Data.PostgreSql;

/// <summary>PostgreSQL 咨询锁实现的跨实例互斥：锁名哈希成 64 位键，<c>pg_advisory_lock</c> 占着一条连接直到释放。</summary>
/// <param name="connectionString">连接串。</param>
public sealed class PostgresAdvisoryLock(string connectionString) : IDistributedLock
{
    /// <inheritdoc />
    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using (var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(current_schema() || ':' || @name, 0))", connection))
            {
                command.Parameters.AddWithValue("name", name);
                await command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            return new Handle(connection, name);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class Handle(NpgsqlConnection connection, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended(current_schema() || ':' || @name, 0))", connection);
                command.Parameters.AddWithValue("name", name);
                await command.ExecuteObservedNonQueryAsync();
            }
            finally
            {
                await connection.DisposeAsync();   // 连接关了锁也就放了
            }
        }
    }
}
