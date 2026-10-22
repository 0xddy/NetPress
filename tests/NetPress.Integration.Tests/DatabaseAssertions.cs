using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Integration.Tests;

/// <summary>两种数据库共用的用例。新增用例写在这里，SQLite 与 PostgreSQL 的测试类各调用一次。</summary>
internal static class DatabaseAssertions
{
    public static async Task 迁移后能读写设置与站点描述(IDatabaseProvider provider, string connectionString, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection().AddNetPressData(provider, connectionString).BuildServiceProvider(validateScopes: true);
        await using (services)
        {
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                Assert.Same(provider.Features, scope.ServiceProvider.GetRequiredService<IDatabaseFeatures>());

                await db.Database.MigrateAsync(cancellationToken);

                Assert.Contains(await db.Database.GetAppliedMigrationsAsync(cancellationToken), static m => m.EndsWith("_Initial", StringComparison.Ordinal));
                Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));
                Assert.Equal(["settings", "shell_descriptors", "sites"], db.Model.GetEntityTypes().Select(static e => e.GetTableName()).Order(StringComparer.Ordinal));
                Assert.Equal("primary_url", db.Model.FindEntityType(typeof(SiteRecord))!.FindProperty(nameof(SiteRecord.PrimaryUrl))!.GetColumnName());

                var site = new SiteRecord
                {
                    Uid = Guid.CreateVersion7(),
                    Name = "测试站",
                    PrimaryUrl = "https://example.test",
                    Locale = "zh-CN",
                    TimeZone = "Asia/Shanghai",
                };
                db.Sites.Add(site);
                db.Settings.Add(new SettingRecord { Key = "netpress.general", Value = """{"title":"NetPress"}""" });
                db.ShellDescriptors.Add(new ShellDescriptorRecord { Version = 1, Plugins = """[{"id":"netpress.posts","version":"0.1.0"}]""", Theme = "aurora" });
                await db.SaveChangesAsync(cancellationToken);

                Assert.True(site.Id > 0);
                Assert.Equal(0, site.Version);
                Assert.Equal(DateTimeKind.Utc, site.CreatedAt.Kind);
                Assert.Equal(site.CreatedAt, site.UpdatedAt);
            }

            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();

                var setting = await db.Settings.SingleAsync(s => s.Key == "netpress.general", cancellationToken);
                using (var json = JsonDocument.Parse(setting.Value))
                {
                    Assert.Equal("NetPress", json.RootElement.GetProperty("title").GetString());
                }

                Assert.Equal(DateTimeKind.Utc, setting.CreatedAt.Kind);
                Assert.Null(setting.Owner);

                setting.Value = """{"title":"NetPress 2"}""";
                await db.SaveChangesAsync(cancellationToken);
                Assert.Equal(1, setting.Version);
                Assert.True(setting.UpdatedAt >= setting.CreatedAt);

                var descriptor = await db.ShellDescriptors.SingleAsync(cancellationToken);
                Assert.Equal(ShellDescriptorRecord.SingletonId, descriptor.Id);
                Assert.Equal("aurora", descriptor.Theme);
                Assert.Equal(1, descriptor.Version);
                using var plugins = JsonDocument.Parse(descriptor.Plugins);
                Assert.Equal("netpress.posts", plugins.RootElement[0].GetProperty("id").GetString());

                Assert.Equal("测试站", (await db.Sites.SingleAsync(cancellationToken)).Name);
            }

            // 乐观并发：两个上下文改同一行，后保存者得到冲突而不是静默覆盖
            await using (var first = services.CreateAsyncScope())
            await using (var second = services.CreateAsyncScope())
            {
                var db1 = first.ServiceProvider.GetRequiredService<NetPressDbContext>();
                var db2 = second.ServiceProvider.GetRequiredService<NetPressDbContext>();
                var s1 = await db1.Settings.SingleAsync(s => s.Key == "netpress.general", cancellationToken);
                var s2 = await db2.Settings.SingleAsync(s => s.Key == "netpress.general", cancellationToken);

                s1.Value = """{"title":"first"}""";
                await db1.SaveChangesAsync(cancellationToken);
                s2.Value = """{"title":"second"}""";

                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db2.SaveChangesAsync(cancellationToken));
                Assert.Equal(2, s1.Version);
            }
        }
    }
}
