using NetPress.Data.PostgreSql;
using Testcontainers.PostgreSql;

namespace NetPress.Integration.Tests;

/// <summary>PostgreSQL（Testcontainers）：能力描述；同一个库上依次跑迁移与设置 / 站点描述读写、站点描述存储往返、内容保存查询与前台请求、插件自建表；任务租约与去重。Docker 不可用时跳过。</summary>
public sealed class PostgreSqlTests : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (!DockerProbe.IsAvailable)
        {
            return;
        }

        _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await _container.StartAsync(Ct);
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

        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        var connectionString = _container.GetConnectionString();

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
    public async Task 旧租约结束不能覆盖已被其他执行者领取的任务(string outcome, int maxAttempts)
    {
        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        await JobLeaseAssertions.旧租约结束不能覆盖已被其他执行者领取的任务(new PostgreSqlDatabaseProvider(), _container.GetConnectionString(), outcome, maxAttempts);
    }

    [Fact]
    public async Task 并发入队保留唯一任务并释放终态占位()
    {
        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        await JobDeduplicationAssertions.并发入队保留唯一任务并释放终态占位(new PostgreSqlDatabaseProvider(), _container.GetConnectionString(), Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
