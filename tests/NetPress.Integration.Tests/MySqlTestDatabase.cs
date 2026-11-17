using MySql.Data.MySqlClient;
using Testcontainers.MySql;

namespace NetPress.Integration.Tests;

/// <summary>优先使用外部 MySQL 的用例专属数据库，否则启动独立的 MySQL 8.4 容器。</summary>
internal sealed class MySqlTestDatabase : IAsyncDisposable
{
    private const string ExternalConnectionVariable = "NETPRESS_TEST_MYSQL";
    private readonly string _name = $"np_test_{Guid.NewGuid():N}";
    private MySqlContainer? _container;
    private string? _admin;
    private string? _connectionString;

    /// <summary>建库；没有配置外部连接且 Docker 不可用时保留未启动状态。</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var external = Environment.GetEnvironmentVariable(ExternalConnectionVariable);
        if (!string.IsNullOrWhiteSpace(external))
        {
            var connection = new MySqlConnectionStringBuilder(external) { Database = "", Pooling = false };
            var admin = connection.ConnectionString;
            // 数据库名仅由内部生成；从不在传入连接的数据库内建表或删库。
            await ExecuteAsync(admin, $"CREATE DATABASE `{_name}` CHARACTER SET utf8mb4", cancellationToken);
            _admin = admin;
            connection.Database = _name;
            _connectionString = connection.ConnectionString;
        }
        else if (DockerProbe.IsAvailable)
        {
            _container = new MySqlBuilder("mysql:8.4").Build();
            await _container.StartAsync(cancellationToken);
            _connectionString = new MySqlConnectionStringBuilder(_container.GetConnectionString()) { Pooling = false }.ConnectionString;
        }
    }

    /// <summary>取得连接串；缺少外部连接和 Docker 时跳过用例。</summary>
    public string GetConnectionString()
    {
        if (_connectionString is null)
            Assert.Skip($"未设置 {ExternalConnectionVariable} 且 Docker 不可用，跳过 MySQL 集成测试。");
        return _connectionString;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_admin is not null)
            await ExecuteAsync(_admin, $"DROP DATABASE IF EXISTS `{_name}`", CancellationToken.None);
        if (_container is not null)
            await _container.DisposeAsync();
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
