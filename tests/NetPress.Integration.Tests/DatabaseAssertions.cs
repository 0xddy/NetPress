using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;

namespace NetPress.Integration.Tests;

/// <summary>两种数据库共用的用例。新增用例写在这里，SQLite 与 PostgreSQL 的测试类各调用一次。</summary>
internal static class DatabaseAssertions
{
    public static async Task 能连接并初始化(IDatabaseProvider provider, string connectionString, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection().AddNetPressData(provider, connectionString).BuildServiceProvider(validateScopes: true);
        await using (services)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();

            await db.Database.EnsureCreatedAsync(cancellationToken);

            Assert.True(await db.Database.CanConnectAsync(cancellationToken));
            Assert.Same(provider.Features, scope.ServiceProvider.GetRequiredService<IDatabaseFeatures>());
            Assert.Equal(provider.Name, scope.ServiceProvider.GetRequiredService<IDatabaseProvider>().Name);
        }
    }
}
