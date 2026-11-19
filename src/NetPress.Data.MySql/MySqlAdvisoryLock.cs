using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MySql.Data.MySqlClient;
using NetPress.Diagnostics;
using NetPress.Plugins;

namespace NetPress.Data.MySql;

/// <summary>连接级命名锁；锁名包含数据库，专用非池化连接保证断开即释放。</summary>
public sealed class MySqlAdvisoryLock(string connectionString) : IDistributedLock
{
    /// <inheritdoc />
    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var settings = new MySqlConnectionStringBuilder(connectionString) { Pooling = false };
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(settings.Database + ":" + name)));
        settings.Database = ""; // 核心首次迁移可以创建尚不存在的数据库。
        var connection = new MySqlConnection(settings.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new MySqlCommand("SELECT GET_LOCK(@name, 1)", connection);
            command.Parameters.AddWithValue("@name", key);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await command.ExecuteObservedScalarAsync(cancellationToken);
                if (result is null or DBNull)
                    throw new InvalidOperationException("MySQL 无法取得命名锁。");
                if (Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1)
                    return connection;
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
