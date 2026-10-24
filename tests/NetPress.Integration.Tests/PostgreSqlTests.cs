using NetPress.Data.PostgreSql;
using Testcontainers.PostgreSql;

namespace NetPress.Integration.Tests;

public sealed class PostgreSqlTests : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public async ValueTask InitializeAsync()
    {
        if (!DockerProbe.IsAvailable)
        {
            return;
        }

        _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await _container.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 迁移后能读写设置与站点描述()
    {
        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        await DatabaseAssertions.迁移后能读写设置与站点描述(new PostgreSqlDatabaseProvider(), _container.GetConnectionString(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 内容保存查询与前台请求()
    {
        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        await DatabaseAssertions.内容保存查询与前台请求(new PostgreSqlDatabaseProvider(), _container.GetConnectionString(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 插件自建表的迁移与读写()
    {
        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        await DatabaseAssertions.插件自建表的迁移与读写(new PostgreSqlDatabaseProvider(), _container.GetConnectionString(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 站点描述存储往返()
    {
        if (_container is null)
        {
            Assert.Skip("Docker 不可用，跳过 PostgreSQL 集成测试。");
        }

        await DatabaseAssertions.站点描述存储往返(new PostgreSqlDatabaseProvider(), _container.GetConnectionString(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void 能力描述()
    {
        var features = new PostgreSqlDatabaseProvider().Features;

        Assert.True(features.SupportsJsonContainment);
        Assert.True(features.SupportsSkipLocked);
        Assert.True(features.SupportsConcurrentWriters);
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

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
