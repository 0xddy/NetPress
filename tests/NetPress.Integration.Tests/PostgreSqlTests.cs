using NetPress.Data.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NetPress.Integration.Tests;

/// <summary>PostgreSQL：同库迁移、设置及描述、内容、前台和插件自建表；任务租约与去重。支持外部测试服务器和 Testcontainers。</summary>
public sealed class PostgreSqlTests : IAsyncLifetime
{
    private const string ExternalConnectionVariable = "NETPRESS_TEST_POSTGRES";
    private readonly string _databaseName = $"np_test_{Guid.NewGuid():N}";
    private PostgreSqlContainer? _container;
    private string? _admin;
    private string? _connectionString;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable(ExternalConnectionVariable);
        if (!string.IsNullOrWhiteSpace(external))
        {
            var connection = new NpgsqlConnectionStringBuilder(external) { Pooling = false };
            if (string.IsNullOrWhiteSpace(connection.Database))
                connection.Database = "postgres";
            var admin = connection.ConnectionString;
            await ExecuteAsync(admin, $"CREATE DATABASE \"{_databaseName}\"", Ct);
            _admin = admin;
            connection.Database = _databaseName;
            _connectionString = connection.ConnectionString;
        }
        else if (DockerProbe.IsAvailable)
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _container.StartAsync(Ct);
            _connectionString = _container.GetConnectionString();
        }
    }

    [Fact]
    public async Task 能力描述_迁移与设置站点描述_存储往返_内容与前台_插件自建表()
    {
        // —— 步骤：能力描述（不要数据库） ——
        var provider = new PostgreSqlDatabaseProvider();
        var features = provider.Features;

        Assert.True(features.SupportsJsonContainment);
        Assert.True(features.SupportsSkipLocked);
        Assert.True(features.SupportsConcurrentWriters);

        var connectionString = GetConnectionString();

        // —— 步骤：迁移后能读写设置与站点描述（要一个空库） ——
        await DatabaseAssertions.迁移后能读写设置与站点描述(provider, connectionString, Ct);

        // —— 步骤：站点描述存储往返 ——
        await DatabaseAssertions.站点描述存储往返(provider, connectionString, Ct);

        // —— 步骤：内容保存查询与前台请求 ——
        await DatabaseAssertions.内容保存查询与前台请求(provider, connectionString, Ct);

        // —— 步骤：插件自建表的迁移与读写 ——
        await DatabaseAssertions.插件自建表的迁移与读写(provider, connectionString, Ct);
    }

    [Theory]
    [InlineData("success", 3)]
    [InlineData("failure", 3)]
    [InlineData("failure", 1)]
    [InlineData("cancel", 3)]
    public Task 旧租约结束不能覆盖已被其他执行者领取的任务(string outcome, int maxAttempts) =>
        JobLeaseAssertions.旧租约结束不能覆盖已被其他执行者领取的任务(new PostgreSqlDatabaseProvider(), GetConnectionString(), outcome, maxAttempts);

    [Fact]
    public Task 并发入队保留唯一任务并释放终态占位() =>
        JobDeduplicationAssertions.并发入队保留唯一任务并释放终态占位(new PostgreSqlDatabaseProvider(), GetConnectionString(), Ct);

    [Fact]
    public async Task 双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚()
    {
        var baseConn = GetConnectionString();
        var builder = new NpgsqlConnectionStringBuilder(baseConn) { Pooling = false };
        var dbName = $"np_dual_{Guid.NewGuid():N}";
        var adminConn = _admin ?? new NpgsqlConnectionStringBuilder(baseConn) { Database = "postgres", Pooling = false }.ConnectionString;
        await ExecuteAsync(adminConn, $"CREATE DATABASE \"{dbName}\"", Ct);
        try
        {
            builder.Database = dbName;
            await PluginMarketplaceDualNodeAssertions.双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚(
                new PostgreSqlDatabaseProvider(),
                builder.ConnectionString,
                Ct);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(adminConn, $"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE)", CancellationToken.None);
        }
    }

    private string GetConnectionString()
    {
        if (_connectionString is null)
            Assert.Skip($"未设置 {ExternalConnectionVariable} 且 Docker 不可用，跳过 PostgreSQL 集成测试。");
        return _connectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_admin is not null)
            await ExecuteAsync(_admin, $"DROP DATABASE IF EXISTS \"{_databaseName}\"", CancellationToken.None);
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
