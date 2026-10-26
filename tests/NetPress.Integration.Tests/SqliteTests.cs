using Microsoft.Data.Sqlite;
using NetPress.Data.Sqlite;

namespace NetPress.Integration.Tests;

/// <summary>SQLite：能力描述；同一个库上依次跑迁移与设置 / 站点描述读写、站点描述存储往返、内容保存查询与前台请求、插件自建表；任务租约。</summary>
public sealed class SqliteTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"netpress-test-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => $"Data Source={_path}";

    [Fact]
    public async Task 能力描述_迁移与设置站点描述_存储往返_内容与前台_插件自建表()
    {
        // —— 步骤：能力描述 ——
        var provider = new SqliteDatabaseProvider();
        var features = provider.Features;

        Assert.False(features.SupportsJsonContainment);
        Assert.False(features.SupportsSkipLocked);
        Assert.False(features.SupportsConcurrentWriters);

        // —— 步骤：迁移后能读写设置与站点描述（要一个空库） ——
        await DatabaseAssertions.迁移后能读写设置与站点描述(provider, ConnectionString, Ct);

        // —— 步骤：站点描述存储往返 ——
        await DatabaseAssertions.站点描述存储往返(provider, ConnectionString, Ct);

        // —— 步骤：内容保存查询与前台请求 ——
        await DatabaseAssertions.内容保存查询与前台请求(provider, ConnectionString, Ct);

        // —— 步骤：插件自建表的迁移与读写 ——
        await DatabaseAssertions.插件自建表的迁移与读写(provider, ConnectionString, Ct);
    }

    [Theory]
    [InlineData("success", 3)]
    [InlineData("failure", 3)]
    [InlineData("failure", 1)]
    [InlineData("cancel", 3)]
    public Task 旧租约结束不能覆盖已被其他执行者领取的任务(string outcome, int maxAttempts) =>
        JobLeaseAssertions.旧租约结束不能覆盖已被其他执行者领取的任务(new SqliteDatabaseProvider(), ConnectionString, outcome, maxAttempts);

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        return ValueTask.CompletedTask;
    }
}
