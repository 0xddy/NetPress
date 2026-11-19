using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.Plugins;
using NetPress.Documents;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

/// <summary>文档存储里的报名单：两个索引字段（邮箱、城市）。</summary>
public sealed class Signup
{
    public string Email { get; set; } = "";

    public string City { get; set; } = "";

    public int Seats { get; set; }
}

/// <summary>源生成的序列化信息：插件登记文档存储时要给的就是它。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Signup))]
internal sealed partial class DocumentJsonContext : JsonSerializerContext;

/// <summary>
/// 插件文档存储（<c>plugin_documents</c> 表），一个站点走完：按插件隔离与长度上限、往返与覆盖、三个索引列的过滤、分页与排序，
/// 连同插件状态存储与删数据的 EF 实现；插件自建表的表名前缀、迁移历史表名与中立列类型是纯单元。
/// </summary>
public sealed class DocumentStoreTests
{
    private const string PluginA = "acme.signups";
    private const string PluginB = "acme.other";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 文档存储隔离往返索引分页与插件状态存储()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = Store(scope, PluginA);
        var other = Store(scope, PluginB);

        // —— 步骤：两个插件各自隔离，且键与集合有长度上限 ——
        await store.SaveAsync("signups", "u1", new Signup { Email = "a@example.com" }, Ct);
        await other.SaveAsync("signups", "u1", new Signup { Email = "b@example.com" }, Ct);

        Assert.Equal("a@example.com", (await store.GetAsync("signups", "u1", Ct))!.Email);
        Assert.Equal("b@example.com", (await other.GetAsync("signups", "u1", Ct))!.Email);
        Assert.Equal(1, await store.CountAsync("signups", cancellationToken: Ct));

        Assert.True(await other.DeleteAsync("signups", "u1", Ct));
        Assert.Equal(1, await store.CountAsync("signups", cancellationToken: Ct));

        await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(new string('c', 101), "u1", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync("signups", new string('k', 201), new Signup(), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CountAsync("", cancellationToken: Ct));

        // —— 步骤：往返与覆盖与删除与计数 ——
        await store.SaveAsync("signups", "u1", new Signup { Email = "a@example.com", City = "北京", Seats = 2 }, Ct);

        var loaded = await store.GetAsync("signups", "u1", Ct);
        Assert.NotNull(loaded);
        Assert.Equal("a@example.com", loaded.Email);
        Assert.Equal("北京", loaded.City);
        Assert.Equal(2, loaded.Seats);
        Assert.Null(await store.GetAsync("signups", "u404", Ct));
        Assert.Null(await store.GetAsync("其他集合", "u1", Ct));

        await store.SaveAsync("signups", "u1", new Signup { Email = "a@example.com", City = "上海", Seats = 5 }, Ct);

        Assert.Equal(1, await store.CountAsync("signups", cancellationToken: Ct));
        Assert.Equal("上海", (await store.GetAsync("signups", "u1", Ct))!.City);

        // 另一个请求改写后，本作用域再次保存原值也必须真正写入，不能误判为没有改动。
        await using (var concurrent = site.CreateScope())
        {
            await Store(concurrent, PluginA).SaveAsync("signups", "u1", new Signup { Email = "changed@example.com", City = "深圳" }, Ct);
        }
        await store.SaveAsync("signups", "u1", new Signup { Email = "a@example.com", City = "上海", Seats = 5 }, Ct);
        Assert.Equal("上海", (await store.GetAsync("signups", "u1", Ct))!.City);
        Assert.Equal(5, (await store.GetAsync("signups", "u1", Ct))!.Seats);

        Assert.True(await store.DeleteAsync("signups", "u1", Ct));
        Assert.False(await store.DeleteAsync("signups", "u1", Ct));
        Assert.Equal(0, await store.CountAsync("signups", cancellationToken: Ct));
        Assert.Null(await store.GetAsync("signups", "u1", Ct));

        // 删掉之后再写同一个键：同一个存储实例（同一个 DbContext）里也要能重新插入
        await store.SaveAsync("signups", "u1", new Signup { Email = "again@example.com", City = "广州" }, Ct);
        Assert.Equal("again@example.com", (await store.GetAsync("signups", "u1", Ct))!.Email);
        Assert.Equal(1, await store.CountAsync("signups", cancellationToken: Ct));

        // —— 步骤：按声明的索引字段过滤，未声明的字段报错 ——
        // 插件索引取值失败后，下一次正常写入不能顺带提交失败文档或覆盖旧文档。
        var failing = scope.ServiceProvider.GetRequiredService<IDocumentStoreFactory>().Create(
            PluginA, DocumentJsonContext.Default.Signup,
            new DocumentIndexes<Signup>().Add("email", static _ => throw new InvalidOperationException("索引取值失败")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.SaveAsync("failures", "new", new Signup { City = "不应保存" }, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.SaveAsync("signups", "u1", new Signup { City = "不应覆盖" }, Ct));
        await store.SaveAsync("failures", "ok", new Signup { City = "正常" }, Ct);
        Assert.Null(await store.GetAsync("failures", "new", Ct));
        Assert.Equal("广州", (await store.GetAsync("signups", "u1", Ct))!.City);

        await store.SaveAsync("signups", "u1", new Signup { Email = "ann@example.com", City = "北京" }, Ct);
        await store.SaveAsync("signups", "u2", new Signup { Email = "amy@example.com", City = "北京" }, Ct);
        await store.SaveAsync("signups", "u3", new Signup { Email = "bob@example.com", City = "上海" }, Ct);
        Assert.Empty(scope.ServiceProvider.GetRequiredService<NetPressDbContext>().ChangeTracker.Entries<DocumentRecord>());

        var beijing = await store.QueryAsync("signups", new DocumentQuery { Field = "city", EqualTo = "北京" }, Ct);
        Assert.Equal(["u1", "u2"], beijing.Select(static e => e.Key).Order(StringComparer.Ordinal));
        Assert.Equal(2, await store.CountAsync("signups", new DocumentQuery { Field = "city", EqualTo = "北京" }, Ct));

        var a = await store.QueryAsync("signups", new DocumentQuery { Field = "email", StartsWith = "a" }, Ct);
        Assert.Equal(["u1", "u2"], a.Select(static e => e.Key).Order(StringComparer.Ordinal));
        Assert.Empty(await store.QueryAsync("signups", new DocumentQuery { Field = "email", StartsWith = "zz" }, Ct));

        // 大小写不敏感地认字段名，但没声明过的字段要报错
        Assert.Equal(1, await store.CountAsync("signups", new DocumentQuery { Field = "City", EqualTo = "上海" }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.QueryAsync("signups", new DocumentQuery { Field = "seats", EqualTo = "2" }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CountAsync("signups", new DocumentQuery { Field = "seats" }, Ct));

        var indexes = new DocumentIndexes<Signup>()
            .Add("one", static s => s.Email)
            .Add("two", static s => s.City)
            .Add("three", static s => s.Seats.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Throws<InvalidOperationException>(() => indexes.Add("four", static s => s.Email));
        Assert.Throws<InvalidOperationException>(() => new DocumentIndexes<Signup>().Add("one", static s => s.Email).Add("ONE", static s => s.City));

        // —— 步骤：分页与排序以及每页上限 ——
        // 默认按最近写入时间倒序：推进时钟，后写的在前
        foreach (var key in new[] { "u1", "u2", "u3" })
        {
            await store.SaveAsync("signups", key, new Signup { Email = key + "@example.com", City = "北京" }, Ct);
            factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var recent = await store.QueryAsync("signups", cancellationToken: Ct);
        Assert.Equal(["u3", "u2", "u1"], recent.Select(static e => e.Key));
        Assert.True(recent[0].UpdatedAt > recent[^1].UpdatedAt);
        Assert.Equal("signups", recent[0].Collection);
        Assert.Equal("u3@example.com", recent[0].Document.Email);

        var byKey = await store.QueryAsync("signups", new DocumentQuery { OrderByKey = true }, Ct);
        Assert.Equal(["u1", "u2", "u3"], byKey.Select(static e => e.Key));

        var page2 = await store.QueryAsync("signups", new DocumentQuery { OrderByKey = true, Page = 2, PageSize = 2 }, Ct);
        Assert.Equal(["u3"], page2.Select(static e => e.Key));

        // 每页条数夹在 1–200：批量灌 201 条，要 500 条也只给 200 条
        var bulk = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        for (var i = 0; i < 201; i++)
        {
            bulk.Documents.Add(new DocumentRecord { PluginId = PluginA, Collection = "bulk", Key = $"k{i:D3}", Json = """{"email":"e@example.com","city":"北京","seats":1}""" });
        }

        await bulk.SaveChangesAsync(Ct);

        Assert.Equal(201, await store.CountAsync("bulk", cancellationToken: Ct));
        Assert.Equal(200, (await store.QueryAsync("bulk", new DocumentQuery { OrderByKey = true, PageSize = 500 }, Ct)).Count);
        Assert.Single(await store.QueryAsync("bulk", new DocumentQuery { OrderByKey = true, Page = 0, PageSize = 0 }, Ct));

        // —— 步骤：插件状态存储往返与卸载删数据 ——
        var states = site.HostServices.GetRequiredService<IPluginStateStore>();
        var eraser = site.HostServices.GetRequiredService<IPluginDataEraser>();
        Assert.IsType<PluginStateStore>(states);
        Assert.IsType<PluginDataEraser>(eraser);

        var now = factory.Fixture.Clock.GetUtcNow();
        await states.SaveAsync(new PluginState(PluginA, SemanticVersion.Parse("1.2.3"), now, now, true), Ct);
        await states.SaveAsync(new PluginState(PluginB, SemanticVersion.Parse("2.0.0"), now, now, true), Ct);

        var state = (await states.LoadAsync(Ct))[PluginA];
        Assert.Equal(SemanticVersion.Parse("1.2.3"), state.Version);
        Assert.True(state.IsActive);
        Assert.Equal(now, state.ActivatedAt);

        await states.SaveAsync(state with { IsActive = false }, Ct);
        var inactive = (await states.LoadAsync(Ct))[PluginA];
        Assert.False(inactive.IsActive);
        Assert.True(await states.TrySuspendAsync(inactive, now, "后台服务失败", Ct));
        var suspended = (await states.LoadAsync(Ct))[PluginA];
        Assert.Equal(now, suspended.SuspendedAt);
        Assert.Equal("后台服务失败", suspended.SuspendedReason);

        // 故障补偿持有旧快照；重新启用及之后再次停用均不能被这次旧故障覆盖。
        var reactivated = state with { ActivatedAt = now.AddSeconds(1) };
        await states.SaveAsync(reactivated, Ct);
        Assert.False(await states.TrySuspendAsync(inactive, now, "过期故障", Ct));
        Assert.Equal(reactivated, (await states.LoadAsync(Ct))[PluginA]);
        await states.SaveAsync(reactivated with { IsActive = false }, Ct);
        Assert.False(await states.TrySuspendAsync(inactive, now, "过期故障", Ct));
        Assert.Null((await states.LoadAsync(Ct))[PluginA].SuspendedAt);
        Assert.True(await states.RemoveAsync(PluginA, Ct));
        Assert.False(await states.RemoveAsync(PluginA, Ct));
        Assert.DoesNotContain(PluginA, (await states.LoadAsync(Ct)).Keys);

        // 删数据：文档、名下的设置、激活状态都没了，别的插件与核心设置还在
        await states.SaveAsync(new PluginState(PluginA, SemanticVersion.Parse("1.2.3"), now, now, true), Ct);
        await using (var seed = site.CreateScope())
        {
            await Store(seed, PluginA).SaveAsync("signups", "u1", new Signup { Email = "a@example.com" }, Ct);
            await Store(seed, PluginB).SaveAsync("signups", "u1", new Signup { Email = "b@example.com" }, Ct);
            var db = seed.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Settings.Add(new SettingRecord { Key = "acme.signups:form", Value = "\"a\"", Owner = PluginA });
            db.Settings.Add(new SettingRecord { Key = "acme.other:form", Value = "\"b\"", Owner = PluginB });
            db.Settings.Add(new SettingRecord { Key = "site.title", Value = "\"核心\"" });
            await db.SaveChangesAsync(Ct);
        }

        await eraser.EraseAsync(PluginA, Ct);

        await using (var check = site.CreateScope())
        {
            var db = check.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Empty(await db.Documents.Where(d => d.PluginId == PluginA).ToListAsync(Ct));
            Assert.Single(await db.Documents.Where(d => d.PluginId == PluginB).ToListAsync(Ct));
            Assert.Empty(await db.Settings.Where(s => s.Owner == PluginA).ToListAsync(Ct));
            Assert.Single(await db.Settings.Where(s => s.Owner == PluginB).ToListAsync(Ct));
            Assert.NotNull(await db.Settings.FirstOrDefaultAsync(s => s.Key == "site.title", Ct));
        }

        var remaining = await states.LoadAsync(Ct);
        Assert.DoesNotContain(PluginA, remaining.Keys);
        Assert.Contains(PluginB, remaining.Keys);
    }

    [Fact]
    public void 插件自建表的前缀迁移历史表名与中立列类型()
    {
        // —— 步骤：表名前缀与迁移历史表名 ——
        Assert.Equal("acme_events_", PluginDbContext.TablePrefixOf("acme.events"));
        Assert.Equal("acme_events_", PluginDbContext.TablePrefixOf("acme-events"));
        Assert.Equal("__efmigrations_acme_events", PluginDbContext.MigrationsHistoryTableOf("acme.events"));
        Assert.Throws<ArgumentException>(() => PluginDbContext.TablePrefixOf(" "));

        using var db = new EventsTestDbContext(Options("acme.events"));

        Assert.Equal("acme.events", db.PluginId);
        Assert.Equal("acme_events_", db.TablePrefix);
        Assert.Equal("acme_events_sessions", db.Model.FindEntityType(typeof(TestSession))!.GetTableName());
        Assert.Equal("acme_events_tags", db.Model.FindEntityType(typeof(TestTag))!.GetTableName());   // 显式已带前缀的不重复加

        // 设计时直接 new 出来（没有插件 ID）：不加前缀
        using var plain = new EventsTestDbContext(new DbContextOptionsBuilder<EventsTestDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.Equal("", plain.PluginId);
        Assert.Equal("sessions", plain.Model.FindEntityType(typeof(TestSession))!.GetTableName());

        // —— 步骤：中立列类型按提供者选 ——
        const string sqlite = "Microsoft.EntityFrameworkCore.Sqlite";

        Assert.Equal("jsonb", PluginColumnTypes.JsonFor(PluginColumnTypes.PostgreSqlProvider));
        Assert.Equal("text", PluginColumnTypes.TextFor(PluginColumnTypes.PostgreSqlProvider));
        Assert.Equal("timestamp with time zone", PluginColumnTypes.TimestampFor(PluginColumnTypes.PostgreSqlProvider));

        Assert.Equal("TEXT", PluginColumnTypes.JsonFor(sqlite));
        Assert.Equal("TEXT", PluginColumnTypes.TextFor(sqlite));
        Assert.Equal("TEXT", PluginColumnTypes.TimestampFor(sqlite));
        Assert.Equal("TEXT", PluginColumnTypes.JsonFor(null));
        Assert.Equal("TEXT", PluginColumnTypes.JsonColumnType(db));
    }

    private static IDocumentStore<Signup> Store(AsyncServiceScope scope, string pluginId) =>
        scope.ServiceProvider.GetRequiredService<IDocumentStoreFactory>().Create(
            pluginId,
            DocumentJsonContext.Default.Signup,
            new DocumentIndexes<Signup>()
                .Add("email", static s => s.Email)
                .Add("city", static s => s.City));

    private static DbContextOptions<EventsTestDbContext> Options(string pluginId)
    {
        var builder = new DbContextOptionsBuilder<EventsTestDbContext>().UseSqlite("Data Source=:memory:");
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(new PluginDbContextOptionsExtension(pluginId));
        return builder.Options;
    }
}

/// <summary>插件自建表的测试上下文：一张表用约定名，一张表显式写了已经带前缀的名字。</summary>
public sealed class EventsTestDbContext(DbContextOptions options) : PluginDbContext(options)
{
    public DbSet<TestSession> Sessions => Set<TestSession>();

    public DbSet<TestTag> Tags => Set<TestTag>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<TestSession>(entity =>
        {
            entity.ToTable("sessions");
            entity.HasKey(static s => s.Id);
        });
        modelBuilder.Entity<TestTag>(entity =>
        {
            entity.ToTable("acme_events_tags");
            entity.HasKey(static t => t.Id);
        });

        // 自己配完再调基类：基类给还没带前缀的表名补前缀
        base.OnModelCreating(modelBuilder);
    }
}

public sealed class TestSession
{
    public int Id { get; set; }

    public string Title { get; set; } = "";
}

public sealed class TestTag
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}
