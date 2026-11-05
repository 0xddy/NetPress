using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Users;
using NodaTime;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>同站走完日期分桶、过滤、身份缓存与失效；默认 SQLite，PostgreSQL 必须显式开启。</summary>
public sealed class ContentDateStoreTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 日期聚合保留过滤权限缓存并由数据库一次分桶()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wordpress-local-date.json"), Ct));
        var reference = fixture.RootElement;
        output.WriteLine($"应用时区={SiteTime.Version} PHP={reference.GetProperty("phpVersion").GetString()} PHP时区={reference.GetProperty("timeZoneVersion").GetString()}");
        var referenceCases = reference.GetProperty("cases").EnumerateArray().ToArray();
        Assert.NotEmpty(referenceCases);
        foreach (var sample in referenceCases)
        {
            var id = sample.GetProperty("zone").GetString()!;
            var at = new DateTimeOffset(Utc(sample.GetProperty("utc").GetString()!));
            Assert.Equal(sample.GetProperty("local").GetString(), SiteTime.LocalClock(at, id).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
            Assert.Equal(sample.GetProperty("offset").GetInt32(), SiteTime.UtcOffset(at, id).TotalSeconds);
            Assert.Equal(sample.GetProperty("abbreviation").GetString(), SiteTime.Abbreviation(at, id));
            Assert.Equal(sample.GetProperty("daylight").GetBoolean(), SiteTime.IsDaylightSaving(at, id));
            Assert.Equal(sample.GetProperty("formatted").GetString(), WordPressDateFormat.Format(at, id, CultureInfo.InvariantCulture, "Y-m-d\\TH:i:s Z T I"));
            Assert.Equal(sample.GetProperty("machine").GetString(), WordPressDateFormat.Format(at, id, CultureInfo.InvariantCulture, "c"));
            Assert.Equal(sample.GetProperty("unix").GetString(), WordPressDateFormat.Format(at, id, CultureInfo.InvariantCulture, "U"));
        }
        Assert.Equal("UTC", SiteTime.ZoneId("unknown/time-zone"));
        Assert.Equal(SiteTime.LocalClock(new DateTimeOffset(Utc("1985-12-31T18:29:59Z")), "Asia/Kathmandu"),
            SiteTime.LocalClock(new DateTimeOffset(Utc("1985-12-31T18:29:59Z")), "Nepal Standard Time"));
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_CONTENT_DATES_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        var capture = new DateSqlCapture();
        IDatabaseProvider inner = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new DateProvider(inner, capture), container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ContentDateFilterPlugin)], cancellationToken: Ct);
        var rows = int.TryParse(Environment.GetEnvironmentVariable("NETPRESS_CONTENT_DATES_ROWS"), CultureInfo.InvariantCulture, out var requested) ? requested : 2000;
        Assert.InRange(rows, 100, 1_000_000);
        var samples = new[]
        {
            Utc("2023-12-31T15:59:59Z"), Utc("2023-12-31T16:00:00Z"),
            Utc("2023-12-31T18:14:59Z"), Utc("2023-12-31T18:15:00Z"),
            Utc("2024-01-01T04:59:59Z"), Utc("2024-01-01T05:00:00Z"),
            Utc("2024-02-29T23:59:59Z"), Utc("2024-03-01T00:00:00Z"),
            Utc("2024-03-10T04:59:59Z"), Utc("2024-03-10T05:00:00Z"),
            Utc("2024-03-10T06:59:59Z"), Utc("2024-03-10T07:00:00Z"),
            Utc("2024-11-03T03:59:59Z"), Utc("2024-11-03T04:00:00Z"),
            Utc("2024-11-03T05:59:59Z"), Utc("2024-11-03T06:00:00Z"),
            DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
            DateTime.SpecifyKind(DateTime.MaxValue.AddTicks(-9), DateTimeKind.Utc),
            // 加德满都 1986 年元旦从 00:00 跳到 00:15；哈瓦那午夜回拨重复一小时。
            Utc("1985-12-31T18:29:59Z"), Utc("1985-12-31T18:30:00Z"), Utc("1985-12-31T18:45:00Z"),
            Utc("2024-11-03T04:00:00Z"), Utc("2024-11-03T04:59:59Z"),
            Utc("2024-11-03T05:00:00Z"), Utc("2024-11-03T05:59:59Z"),
            Utc("1899-12-31T18:18:43Z"), Utc("1899-12-31T18:18:44Z"),
            Utc("2011-12-30T09:59:59Z"), Utc("2011-12-30T10:00:00Z"),
        };
        var records = new List<ContentRecord>(rows);
        var statuses = new[] { ContentStatus.Published, ContentStatus.Private, ContentStatus.Draft, ContentStatus.Scheduled };
        long termId;
        await using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            termId = (await terms.SaveAsync(new TermDraft("category") { Name = "日期分类", Slug = "date-fixture" }, Ct)).Term!.Id;
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            for (var start = 0; start < rows; start += 2000)
            {
                var batch = new List<ContentRecord>();
                for (var i = start; i < Math.Min(rows, start + 2000); i++)
                {
                    var date = i < samples.Length ? samples[i] : Utc("2023-12-01T00:00:00Z").AddHours(i * 11L % 15000);
                    var record = new ContentRecord
                    {
                        Uid = Guid.CreateVersion7(),
                        Type = "post",
                        Status = statuses[i % 4],
                        Slug = $"date-{i}",
                        Title = i < samples.Length ? "visible" : i % 13 == 0 ? "blocked" : i % 7 == 0 ? "hidden" : "visible",
                        Body = "[]",
                        Fields = "{}",
                        Locale = "zh-CN",
                        AuthorId = i % 2 + 7,
                        // 极值用发布时间，避免 DateTime.MinValue 被保存拦截器当作未初始化创建时间。
                        PublishedAt = i is not (16 or 17) && (i % 5 == 0 || i is 19 or 23) ? null : date,
                        CreatedAt = date == DateTime.MinValue ? Utc("2000-01-01T00:00:00Z") : date,
                    };
                    batch.Add(record);
                }
                db.Contents.AddRange(batch);
                await db.SaveChangesAsync(Ct);
                db.ContentTerms.AddRange(batch.Where(static r => long.Parse(r.Slug.AsSpan(5), CultureInfo.InvariantCulture) % 3 == 0)
                    .Select(r => new ContentTermRecord { ContentId = r.Id, TermId = termId }));
                await db.SaveChangesAsync(Ct);
                records.AddRange(batch);
                db.ChangeTracker.Clear();
            }
            await transaction.CommitAsync(Ct);
        }

        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        var all = ContentQuery.For("post") with { NoCache = true };
        var zone = DateTimeZone.Utc;
        try
        {
            SetIdentity("read:restricted");
            foreach (var zoneId in new[] { "Asia/Shanghai", "America/New_York", "Asia/Kathmandu", "America/Havana", "Pacific/Apia", "UTC" })
            {
                var settings = site.Services.GetRequiredService<SiteStore>();
                var current = (await settings.LoadAsync(Ct))!;
                await settings.SaveAsync(current.Name, current.PrimaryUrl, current.Locale, zoneId, current.Description, Ct);
                site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
                Assert.Equal(zoneId, site.Shell.Services.GetRequiredService<ISiteInfo>().Current.TimeZone);
                zone = DateTimeZoneProviders.Tzdb[SiteTime.ZoneId(zoneId)];
                foreach (var unit in Enum.GetValues<ContentDateUnit>())
                {
                    var watch = Stopwatch.StartNew();
                    var actual = await ReadAsync(all, unit);
                    watch.Stop();
                    AssertBuckets(records.Where(Visible), unit, actual);
                    output.WriteLine($"{inner.Name} zone={zoneId} unit={unit} rows={rows} buckets={actual.Count} elapsed={watch.Elapsed.TotalMilliseconds:F2}ms SQL=单条GROUP BY，无正文");
                    var zoneCached = await ReadAsync(all with { NoCache = false }, unit);
                    Assert.Equal(actual, zoneCached);
                    Assert.Same(zoneCached, await ReadAsync(all with { NoCache = false }, unit, expectSql: false));
                }

                // 过滤也按本地日期独立计算；年/月保留全部日桶，并涵盖空发布时间的创建时间回退。
                foreach (var date in new[]
                {
                    new DateOnly(1, 1, 1), new DateOnly(9999, 12, 31), new DateOnly(1986, 1, 1),
                    new DateOnly(2024, 11, 3), new DateOnly(2024, 3, 10), new DateOnly(2024, 4, 15),
                    new DateOnly(1899, 12, 31), new DateOnly(1900, 1, 1),
                    new DateOnly(2011, 12, 29), new DateOnly(2011, 12, 30), new DateOnly(2011, 12, 31),
                })
                {
                    var yearRows = records.Where(r => Visible(r) && LocalDate(r).Year == date.Year).ToArray();
                    AssertBuckets(yearRows, ContentDateUnit.Day,
                        await ReadAsync(all with { Year = date.Year }, ContentDateUnit.Day));
                    var monthRows = yearRows.Where(r => LocalDate(r).Month == date.Month).ToArray();
                    AssertBuckets(monthRows, ContentDateUnit.Day,
                        await ReadAsync(all with { Year = date.Year, Month = date.Month }, ContentDateUnit.Day));
                    AssertBuckets(monthRows.Where(r => LocalDate(r).Day == date.Day), ContentDateUnit.Day,
                        await ReadAsync(all with { Year = date.Year, Month = date.Month, Day = date.Day }, ContentDateUnit.Day));
                }
                foreach (var invalid in new[]
                {
                    all with { Year = 0 }, all with { Year = 10000 },
                    all with { Year = 2024, Month = 0 }, all with { Year = 2024, Month = 13 },
                    all with { Year = 2023, Month = 2, Day = 29 }, all with { Year = 2024, Month = 4, Day = 31 },
                    all with { Year = 2024, Month = 1, Day = 0 },
                })
                {
                    Assert.Empty(await ReadAsync(invalid, ContentDateUnit.Day));
                }
                output.WriteLine($"{inner.Name} zone={zoneId} 日期过滤=年/月/日边界、创建回退及无效日期已核对");
            }

            // 状态、私密作者、作者与术语组合必须与正常行管线相交。
            foreach (var status in statuses)
            {
                AssertBuckets(records.Where(r => Visible(r) && r.Status == status), ContentDateUnit.Day,
                    await ReadAsync(all.WithStatus(status), ContentDateUnit.Day));
            }
            AssertBuckets(records.Where(r => Visible(r) && (r.Status != ContentStatus.Private || r.AuthorId == 7)), ContentDateUnit.Day,
                await ReadAsync(all with { PrivateAuthorId = 7 }, ContentDateUnit.Day));
            var filtered = all.WithStatus(ContentStatus.Published).InTermIds("category", termId) with { AuthorId = 7 };
            AssertBuckets(records.Where(r => Visible(r) && r.Status == ContentStatus.Published && r.AuthorId == 7 && long.Parse(r.Slug.AsSpan(5), CultureInfo.InvariantCulture) % 3 == 0),
                ContentDateUnit.Month, await ReadAsync(filtered, ContentDateUnit.Month));
            Assert.Empty(await ReadAsync(all with { Slug = "missing-date" }, ContentDateUnit.Day));

            var baseline = await ReadAsync(all, ContentDateUnit.Day);
            var paged = all with { Page = 999, PageSize = 1, Offset = 200000, Order = ContentOrder.TitleAscending, OrderByField = new FieldOrder("unused", true) };
            Assert.Equal(baseline, await ReadAsync(paged, ContentDateUnit.Day));
            Assert.True(baseline.Count > ContentQuery.DefaultPageSize);

            // 同一用户切换令牌范围：新身份不能复用较宽结果，原身份仍命中缓存。
            var cachedQuery = all with { NoCache = false };
            var broad = await ReadAsync(cachedQuery, ContentDateUnit.Day, expectSql: false);
            Assert.Same(broad, await ReadAsync(cachedQuery, ContentDateUnit.Day, expectSql: false));
            SetIdentity("read:public");
            var narrow = await ReadAsync(cachedQuery, ContentDateUnit.Day);
            AssertBuckets(records.Where(r => Visible(r) && r.Title != "hidden"), ContentDateUnit.Day, narrow);
            Assert.True(narrow.Sum(static r => r.Count) < broad.Sum(static r => r.Count));
            Assert.Same(narrow, await ReadAsync(cachedQuery, ContentDateUnit.Day, expectSql: false));
            SetIdentity("read:restricted");
            Assert.Same(broad, await ReadAsync(cachedQuery, ContentDateUnit.Day, expectSql: false));
            var noCache = await ReadAsync(all, ContentDateUnit.Day);
            Assert.NotSame(broad, noCache);
            Assert.NotSame(noCache, await ReadAsync(all, ContentDateUnit.Day));
            Assert.Equal(broad, noCache);

            accessor.HttpContext = null;
            var saved = await site.Content.SaveAsync(new ContentDraft("post") { Title = "日期新增", Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed);
            SetIdentity("read:restricted");
            var changed = await ReadAsync(cachedQuery, ContentDateUnit.Day);
            Assert.NotSame(broad, changed);
            Assert.Equal(broad.Sum(static b => b.Count) + 1, changed.Sum(static b => b.Count));
            SetIdentity("read:public");
            changed = await ReadAsync(cachedQuery, ContentDateUnit.Day);
            Assert.NotSame(narrow, changed);
            Assert.Equal(narrow.Sum(static b => b.Count) + 1, changed.Sum(static b => b.Count));
        }
        finally
        {
            capture.Active = false;
            accessor.HttpContext = null;
        }

        void SetIdentity(string permission) => accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(NetPressClaims.UserId, "7"), new Claim(NetPressClaims.TokenScopes, permission)], "token")),
        };

        async Task<IReadOnlyList<ContentDateCount>> ReadAsync(ContentQuery query, ContentDateUnit unit, bool expectSql = true)
        {
            capture.Commands.Clear();
            capture.Active = true;
            try
            {
                await using var scope = site.CreateScope();
                var store = Assert.IsAssignableFrom<IContentDateStore>(scope.ServiceProvider.GetRequiredService<IContentStore>());
                var result = await store.QueryDateCountsAsync(query, unit, Ct);
                var groups = capture.Commands.Where(static sql => sql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (expectSql)
                {
                    var sql = Assert.Single(groups);
                    Assert.DoesNotContain("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains(postgres ? "timezone" : "np_local_date", sql, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    Assert.Empty(capture.Commands);
                }
                Assert.All(capture.Commands, static sql => Assert.False(Regex.IsMatch(sql, @"\bbody\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), sql));
                // 术语解析可先读 term；内容表始终只执行一次聚合，桶数不影响命令数。
                Assert.Equal(expectSql ? 1 : 0, capture.Commands.Count(static sql => Regex.IsMatch(sql, "\\bFROM\\s+\"?contents\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
                return result;
            }
            finally { capture.Active = false; }
        }

        void AssertBuckets(IEnumerable<ContentRecord> source, ContentDateUnit unit, IReadOnlyList<ContentDateCount> actual)
        {
            var expected = source.Select(LocalDate)
                .Select(local => unit switch
                {
                    ContentDateUnit.Year => new DateOnly(local.Year, 1, 1),
                    ContentDateUnit.Month => new DateOnly(local.Year, local.Month, 1),
                    _ => local,
                }).GroupBy(static date => date).OrderByDescending(static group => group.Key)
                .Select(static group => new ContentDateCount(group.Key, group.Count())).ToArray();
            Assert.Equal(expected, actual);
        }

        DateOnly LocalDate(ContentRecord row)
        {
            // 直接从原始 UTC Instant 取 TZDB 偏移，独立计算钟面日期，不调用生产转换函数。
            var utc = DateTime.SpecifyKind(row.PublishedAt ?? row.CreatedAt, DateTimeKind.Utc);
            var offset = zone.GetUtcOffset(Instant.FromDateTimeUtc(utc));
            var ticks = utc.Ticks + (long)offset.Seconds * TimeSpan.TicksPerSecond;
            var bounded = ticks < DateTime.MinValue.Ticks ? DateTime.MinValue : ticks > DateTime.MaxValue.Ticks ? DateTime.MaxValue : new DateTime(ticks);
            return DateOnly.FromDateTime(bounded);
        }
    }

    private static bool Visible(ContentRecord row) => row.Title != "blocked";
    private static DateTime Utc(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private sealed class DateProvider(IDatabaseProvider inner, DateSqlCapture capture) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString)
        {
            inner.Configure(options, connectionString);
            options.AddInterceptors(capture);
        }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
        {
            inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly);
            options.AddInterceptors(capture);
        }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }

    private sealed class DateSqlCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

/// <summary>日期场景的表达式权限：隐藏固定行，并按同一用户的令牌范围隔离结果。</summary>
public sealed class ContentDateFilterPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, context) =>
        context.User.HasClaim(NetPressClaims.TokenScopes, "read:restricted") || context.User.IsSystem()
            ? rows.Where(static row => row.Title != "blocked")
            : rows.Where(static row => row.Title != "blocked" && row.Title != "hidden"), id: "date-permissions");
}
