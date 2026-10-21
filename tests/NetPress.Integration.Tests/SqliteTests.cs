using Microsoft.Data.Sqlite;
using NetPress.Data.Sqlite;

namespace NetPress.Integration.Tests;

public sealed class SqliteTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"netpress-test-{Guid.NewGuid():N}.db");

    [Fact]
    public Task 能连接并初始化() =>
        DatabaseAssertions.能连接并初始化(new SqliteDatabaseProvider(), $"Data Source={_path}", TestContext.Current.CancellationToken);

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
