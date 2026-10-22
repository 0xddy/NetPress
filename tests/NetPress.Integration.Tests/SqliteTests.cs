using Microsoft.Data.Sqlite;
using NetPress.Data.Sqlite;

namespace NetPress.Integration.Tests;

public sealed class SqliteTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"netpress-test-{Guid.NewGuid():N}.db");

    [Fact]
    public Task 迁移后能读写设置与站点描述() =>
        DatabaseAssertions.迁移后能读写设置与站点描述(new SqliteDatabaseProvider(), $"Data Source={_path}", TestContext.Current.CancellationToken);

    [Fact]
    public Task 内容保存查询与前台请求() =>
        DatabaseAssertions.内容保存查询与前台请求(new SqliteDatabaseProvider(), $"Data Source={_path}", TestContext.Current.CancellationToken);

    [Fact]
    public Task 插件自建表的迁移与读写() =>
        DatabaseAssertions.插件自建表的迁移与读写(new SqliteDatabaseProvider(), $"Data Source={_path}", TestContext.Current.CancellationToken);

    [Fact]
    public Task 站点描述存储往返() =>
        DatabaseAssertions.站点描述存储往返(new SqliteDatabaseProvider(), $"Data Source={_path}", TestContext.Current.CancellationToken);

    [Fact]
    public void 能力描述()
    {
        var features = new SqliteDatabaseProvider().Features;

        Assert.False(features.SupportsJsonContainment);
        Assert.False(features.SupportsSkipLocked);
        Assert.False(features.SupportsConcurrentWriters);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        return ValueTask.CompletedTask;
    }
}
