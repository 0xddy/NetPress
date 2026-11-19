using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Menus;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>菜单位置和回退的请求内查询复用，以及作用域与写入边界。</summary>
public sealed class MenuResolutionQueryTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task 同作用域共用位置和回退查询且写入后读取新菜单(string engine)
    {
        var capture = new MenuSelectCapture();
        await using var database = engine == "postgresql"
            ? await ContentQueryDatabase.CreateExternalPostgreSqlAsync(Ct, capture)
            : await ContentQueryDatabase.CreateAsync(engine == "mysql", "NETPRESS_MENU_RESOLUTION_POSTGRES", capture, Ct);
        await using var factory = new SiteFactory(database.Provider, database.ConnectionString);
        await using var site = await factory.CreateAsync([], cancellationToken: Ct);
        Menu slugMenu;
        Menu newestMenu;
        await using (var seed = site.CreateScope())
        {
            var menus = seed.ServiceProvider.GetRequiredService<IMenuStore>();
            slugMenu = await SaveAsync(menus, "Z Slug primary", "primary");
            await SaveAsync(menus, "A Assigned primary", "assigned", "primary");
            newestMenu = await SaveAsync(menus, "M Newest menu", "newest", "footer");
        }

        if (engine != "sqlite" && Environment.GetEnvironmentVariable("NETPRESS_MEASURE_MENU") == "1")
            await MeasureNavigationAsync(site, capture, engine);

        await using (var first = site.CreateScope())
        {
            capture.Reset();
            await AssertResolvedAsync(first.ServiceProvider.GetRequiredService<IMenuStore>(), "A Assigned primary", "A Assigned primary");
            Assert.Equal(1, capture.Count);
        }

        await using var second = site.CreateScope();
        var store = second.ServiceProvider.GetRequiredService<IMenuStore>();
        capture.Reset();
        await AssertResolvedAsync(store, "A Assigned primary", "A Assigned primary");
        Assert.Equal(1, capture.Count);

        // 取消显式主位置后，回退到 slug，再在同一作用域改掉该 slug。
        await store.AssignLocationsAsync(new Dictionary<string, long?>(StringComparer.Ordinal) { ["primary"] = null }, Ct);
        capture.Reset();
        await AssertResolvedAsync(store, null, "Z Slug primary");
        Assert.InRange(capture.Count, 0, 1);

        var saved = await store.SaveAsync(slugMenu.ToDraft() with { Slug = "formerly-primary" }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        capture.Reset();
        await AssertResolvedAsync(store, null, "M Newest menu");
        Assert.InRange(capture.Count, 0, 1);

        // 外层事务读到的分配会回滚，不能留在同一作用域的渲染快照里。
        var db = second.ServiceProvider.GetRequiredService<NetPressDbContext>();
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await store.AssignLocationsAsync(new Dictionary<string, long?>(StringComparer.Ordinal) { ["primary"] = slugMenu.Id }, Ct);
            await AssertResolvedAsync(store, "Z Slug primary", "Z Slug primary");
            await transaction.RollbackAsync(Ct);
        }
        await AssertResolvedAsync(store, null, "M Newest menu");

        Assert.True(await store.DeleteAsync(newestMenu.Id, Ct));
        Assert.Empty(await store.ResolveAsync("footer", Ct));
        Assert.Equal("A Assigned primary", Assert.Single(await store.ResolveFallbackAsync(Ct)).Label);
    }

    private async Task MeasureNavigationAsync(TestSite site, MenuSelectCapture capture, string engine)
    {
        const int warmup = 20;
        var samples = new double[80];
        var reads = 0;
        for (var iteration = 0; iteration < warmup + samples.Length; iteration++)
        {
            await using var scope = site.CreateScope();
            var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
            // 两版都在连接打开后计时，只测同一渲染作用域的菜单读取。
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await db.Database.OpenConnectionAsync(Ct);
            capture.Reset();
            var start = Stopwatch.GetTimestamp();
            await menus.ResolveAsync("primary", Ct);
            await menus.ResolveAsync("footer", Ct);
            await menus.ResolveFallbackAsync(Ct);
            if (iteration >= warmup)
            {
                samples[iteration - warmup] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                reads += capture.Count;
            }
        }
        Array.Sort(samples);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"MENU_PERF engine={engine} samples={samples.Length} reads={reads} p50_ms={(samples[39] + samples[40]) / 2:F3} p95_ms={samples[75]:F3}"));
    }

    private static async Task<Menu> SaveAsync(IMenuStore menus, string name, string slug, params string[] locations)
    {
        var result = await menus.SaveAsync(new MenuDraft
        {
            Name = name,
            Slug = slug,
            Locations = locations,
            Items = [new MenuItemDraft(MenuItemKinds.Url) { Label = name, Url = "/" + slug }],
        }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return Assert.IsType<Menu>(result.Menu);
    }

    private static async Task AssertResolvedAsync(IMenuStore store, string? primary, string fallback)
    {
        var primaryItems = await store.ResolveAsync("primary", Ct);
        if (primary is null)
            Assert.Empty(primaryItems);
        else
            Assert.Equal(primary, Assert.Single(primaryItems).Label);

        Assert.Equal("M Newest menu", Assert.Single(await store.ResolveAsync("footer", Ct)).Label);
        Assert.Empty(await store.ResolveAsync("unassigned", Ct));
        Assert.Equal(fallback, Assert.Single(await store.ResolveFallbackAsync(Ct)).Label);
    }

    private sealed class MenuSelectCapture : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            CountSelect(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            CountSelect(command);
            return ValueTask.FromResult(result);
        }

        private void CountSelect(DbCommand command)
        {
            var sql = command.CommandText.AsSpan().TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                (sql.Contains("FROM \"menus\"", StringComparison.OrdinalIgnoreCase) ||
                 sql.Contains("FROM `menus`", StringComparison.OrdinalIgnoreCase) ||
                 sql.Contains("FROM menus ", StringComparison.OrdinalIgnoreCase)))
            {
                Interlocked.Increment(ref _count);
            }
        }
    }
}
