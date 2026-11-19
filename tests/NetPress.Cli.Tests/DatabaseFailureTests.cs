using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;

namespace NetPress.Cli.Tests;

/// <summary>同一 CLI 站点区分未迁移、真实查询故障与修复后的描述恢复。</summary>
public sealed class DatabaseFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 未迁移使用默认描述_已迁移库查询失败必须报错_修复后读取原描述()
    {
        using var site = new CliTestSite();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        await using var runtime = CliRuntime.Create(
            new CliSettings(site.DataDirectory, "sqlite", null, false, CliTestSite.RepositoryRoot), output, error);

        var initial = await runtime.CurrentDescriptorAsync(Ct);
        Assert.False(initial.Stored);
        Assert.Equal(0, initial.Descriptor.Version);

        Assert.NotEmpty(await runtime.MigrateAsync(Ct));
        await runtime.Descriptors.SaveAsync(initial.Descriptor with { Version = 1 }, Ct);
        var stored = await runtime.CurrentDescriptorAsync(Ct);
        Assert.True(stored.Stored);
        Assert.Equal(1, stored.Descriptor.Version);

        // 迁移历史仍在，描述表暂时不可用；真实查询故障不可伪装成未安装站点。
        await using var scope = runtime.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE shell_descriptors RENAME TO scenario_saved_descriptors", Ct);
        var failure = await Assert.ThrowsAsync<SqliteException>(() => runtime.CurrentDescriptorAsync(Ct));
        Assert.Equal(1, failure.SqliteErrorCode);
        Assert.Contains("shell_descriptors", failure.Message, StringComparison.Ordinal);
        var command = await site.RunAsync("plugin", "list");
        Assert.Equal(1, command.ExitCode);
        Assert.Contains("shell_descriptors", command.Error, StringComparison.Ordinal);

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE scenario_saved_descriptors RENAME TO shell_descriptors", Ct);
        var recovered = await runtime.CurrentDescriptorAsync(Ct);
        Assert.True(recovered.Stored);
        Assert.Equal(stored.Descriptor.Version, recovered.Descriptor.Version);
        Assert.Equal(stored.Descriptor.Plugins, recovered.Descriptor.Plugins);
        Assert.Equal(0, (await site.RunAsync("plugin", "list")).ExitCode);

        // 连接无法打开也必须保留数据库异常，而不能回落到默认描述。
        var connection = new SqliteConnectionStringBuilder { DataSource = site.DataDirectory }.ToString();
        await using var unavailable = CliRuntime.Create(
            new CliSettings(site.DataDirectory, "sqlite", connection, false, CliTestSite.RepositoryRoot), output, error);
        var connectionFailure = await Assert.ThrowsAsync<SqliteException>(() => unavailable.CurrentDescriptorAsync(Ct));
        Assert.Contains(connectionFailure.SqliteErrorCode, new[] { 10, 14 }); // 平台分别返回 I/O 错误或无法打开。
    }
}
