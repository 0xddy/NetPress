using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Integration.Tests;

/// <summary>SQLite：能力描述；同库迁移与存储往返、内容与前台、插件自建表；独立站点验收文章形式接口与并发；任务租约与去重。</summary>
public sealed class SqliteTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"netpress-test-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => $"Data Source={_path}";

    [Fact]
    public async Task 并发缓存检查合并排队查询但仍观察入场前的提交()
    {
        var cancellation = Ct;
        var provider = new SqliteDatabaseProvider();
        var options = new DbContextOptionsBuilder<NetPressDbContext>();
        provider.Configure(options, ConnectionString);
        await using var database = new NetPressDbContext(options.Options, TimeProvider.System);
        await database.Database.OpenConnectionAsync(cancellation);
        var writer = database.Database.GetDbConnection();
        await using var write = writer.CreateCommand();
        write.CommandText = "PRAGMA main.journal_mode";
        Assert.Equal("wal", await write.ExecuteScalarAsync(cancellation));
        write.CommandText = "PRAGMA main.synchronous";
        Assert.Equal(1L, await write.ExecuteScalarAsync(cancellation));
        write.CommandText = "PRAGMA busy_timeout";
        Assert.Equal(5000L, await write.ExecuteScalarAsync(cancellation));
        write.CommandText = "CREATE TABLE revision_probe (value INTEGER)";
        await write.ExecuteNonQueryAsync(cancellation);

        var reader = new SqliteConnection(ConnectionString);
        using var observation = new DatabaseCacheRevision(reader, "SELECT capture(data_version) FROM pragma_data_version");
        using var release = new ManualResetEventSlim();
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        reader.CreateFunction("capture", (long version) =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                captured.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10), cancellation))
                    throw new TimeoutException();
            }
            return version;
        });
        var first = Task.Run(async () => await observation.ReadAsync(cancellation), cancellation);
        Task<long>[] queued;
        long oldGeneration;
        try
        {
            await captured.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            write.CommandText = "INSERT INTO revision_probe VALUES (1)";
            await write.ExecuteNonQueryAsync(cancellation);
            queued = Enumerable.Range(0, 16).Select(_ => observation.ReadAsync(cancellation).AsTask()).ToArray();
        }
        finally
        {
            release.Set();
            oldGeneration = await first;
        }
        Assert.All(await Task.WhenAll(queued), current => Assert.Equal(oldGeneration + 1, current));
        Assert.Equal(2, reads);
        Assert.Equal(oldGeneration + 1, await observation.ReadAsync(cancellation));
        Assert.Equal(3, reads);
    }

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

        await 文章形式的真实接口与并发首次分配();
    }

    [Fact]
    public Task 双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"netpress-dualnode-{Guid.NewGuid():N}.db");
        return RunAsync(dbPath, Ct);

        static async Task RunAsync(string path, CancellationToken ct)
        {
            try
            {
                await PluginMarketplaceDualNodeAssertions.双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚(
                    new SqliteDatabaseProvider(),
                    $"Data Source={path}",
                    ct);
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    var file = path + suffix;
                    if (File.Exists(file))
                    {
                        try
                        {
                            File.Delete(file);
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
        }
    }

    private static async Task 文章形式的真实接口与并发首次分配()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(PostsPlugin)], cancellationToken: Ct);
        async Task<ClaimsPrincipal> User(string name, string role)
        {
            var saved = await site.Users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.test", Roles = [role] }, "secret-pass-1", Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return NetPressClaims.ForUser(saved.User!.Id, name);
        }
        var author = await User("format-author", CoreRoles.Author);
        var subscriber = await User("format-subscriber", CoreRoles.Subscriber);
        var editor = await User("format-editor", CoreRoles.Editor);
        async Task<JsonElement> Request(string method, string path, object? body, ClaimsPrincipal? user, int expected)
        {
            var response = await site.SendAsync(new TestRequest(path)
            {
                Method = method,
                User = user,
                Body = body is null ? null : JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
                ContentType = "application/json",
            }, Ct);
            Assert.True(response.StatusCode == expected, $"{method} {path}: {response.StatusCode}, {response.Body}");
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }
        Task<JsonElement> Create(string title) => Request("POST", "/api/v1/content/post", new { title }, author, 201);
        Task<JsonElement> Update(long id, object body) => Request("PUT", $"/api/v1/content/post/{id}", body, author, 200);
        Task<JsonElement> Read(long id) => Request("GET", $"/api/v1/content/post/{id}?include=false", null, author, 200);
        async Task<int> FormatTerms()
        {
            await using var scope = site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<NetPressDbContext>().Terms.CountAsync(t => t.Taxonomy == PostFormats.Taxonomy, Ct);
        }

        // 无写权限的请求不得顺便创建形式术语。
        var beforeDenied = await FormatTerms();
        await Request("POST", "/api/v1/content/post", new { title = "拒绝", format = "audio" }, subscriber, 403);
        await Request("POST", "/api/v1/content/post", new { title = "匿名", format = "audio" }, null, 401);
        Assert.Equal(beforeDenied, await FormatTerms());

        var first = await Create("形式并发甲");
        var second = await Create("形式并发乙");
        var id = first.GetProperty("id").GetInt64();
        var secondId = second.GetProperty("id").GetInt64();
        Assert.Equal("standard", first.GetProperty("format").GetString());
        // 不同请求作用域首次分配同一形式，落库只能有一个 canonical 术语。
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<JsonElement> ConcurrentUpdate(long contentId)
        {
            await gate.Task.WaitAsync(Ct);
            return await Update(contentId, new { format = "quote" });
        }
        var one = ConcurrentUpdate(id);
        var two = ConcurrentUpdate(secondId);
        gate.SetResult();
        var assigned = await Task.WhenAll(one, two);
        Assert.All(assigned, item => Assert.Equal("quote", item.GetProperty("format").GetString()));
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var term = Assert.Single(await db.Terms.Where(t => t.Taxonomy == PostFormats.Taxonomy).ToListAsync(Ct));
            Assert.Equal("post-format-quote", term.Slug);
            Assert.Equal(2, await db.ContentTerms.CountAsync(t => t.TermId == term.Id && (t.ContentId == id || t.ContentId == secondId), Ct));
        }

        var category = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "形式验收分类", Slug = "format-category" }, Ct)).Term!;
        var tag = (await site.Terms.SaveAsync(new TermDraft("tag") { Name = "形式验收标签", Slug = "format-tag" }, Ct)).Term!;
        var visibleTerms = new Dictionary<string, long[]> { ["category"] = [category.Id], ["tag"] = [tag.Id] };
        var legacy = await Update(id, new { title = "旧客户端", terms = visibleTerms });
        Assert.Equal("quote", legacy.GetProperty("format").GetString());
        Assert.False(legacy.TryGetProperty("termDetails", out _));
        var version = legacy.GetProperty("version").GetInt32();
        var beforeAutosave = await FormatTerms();
        await Request("POST", $"/api/v1/content/post/{id}/autosave", new { title = "自动保存", format = "video", terms = new Dictionary<string, long[]>() }, author, 200);
        var afterAutosave = await Read(id);
        Assert.Equal("quote", afterAutosave.GetProperty("format").GetString());
        Assert.Equal(version, afterAutosave.GetProperty("version").GetInt32());
        Assert.Equal("旧客户端", afterAutosave.GetProperty("title").GetString());
        Assert.Equal(beforeAutosave, await FormatTerms());

        // 全部九种形式往返，省略 include 时也要有 format，但不得泄漏 termDetails。
        foreach (var format in PostFormats.All)
        {
            var updated = await Update(id, new { format });
            Assert.Equal(format, updated.GetProperty("format").GetString());
            var read = await Read(id);
            Assert.Equal(format, read.GetProperty("format").GetString());
            Assert.False(read.TryGetProperty("termDetails", out _));
            Assert.Equal(category.Id, read.GetProperty("terms").GetProperty("category")[0].GetInt64());
            Assert.Equal(tag.Id, read.GetProperty("terms").GetProperty("tag")[0].GetInt64());
        }
        var count = await FormatTerms();
        await Request("PUT", $"/api/v1/content/post/{id}", new { format = "unsupported" }, author, 422);
        await Request("POST", "/api/v1/content/page", new { title = "页面形式拒绝", format = "quote" }, editor, 422);
        await Request("PUT", $"/api/v1/content/post/{id}", new { format = "chat" }, subscriber, 403);
        Assert.Equal(count, await FormatTerms());
        Assert.Equal("audio", (await Read(id)).GetProperty("format").GetString());
        var cleared = await Update(id, new { format = "standard" });
        Assert.Equal("standard", cleared.GetProperty("format").GetString());
        var clearedTerms = cleared.GetProperty("terms");
        Assert.True(!clearedTerms.TryGetProperty(PostFormats.Taxonomy, out var formats) || formats.GetArrayLength() == 0);
        Assert.Equal(category.Id, clearedTerms.GetProperty("category")[0].GetInt64());
        Assert.Equal(tag.Id, clearedTerms.GetProperty("tag")[0].GetInt64());

        var list = await Request("GET", "/api/v1/content/post?status=draft&include=false", null, author, 200);
        var items = list.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("standard", items.Single(i => i.GetProperty("id").GetInt64() == id).GetProperty("format").GetString());
        Assert.Equal("quote", items.Single(i => i.GetProperty("id").GetInt64() == secondId).GetProperty("format").GetString());
        Assert.All(items, item => Assert.False(item.TryGetProperty("termDetails", out _)));

        var created = await Request("POST", "/api/v1/content/post", new { title = "直接新建引语", format = "quote", terms = visibleTerms }, author, 201);
        Assert.Equal("quote", created.GetProperty("format").GetString());
        Assert.Equal(category.Id, created.GetProperty("terms").GetProperty("category")[0].GetInt64());
        Assert.Equal(tag.Id, created.GetProperty("terms").GetProperty("tag")[0].GetInt64());
    }

    [Fact]
    public async Task 自动保存覆盖后恢复接口拒绝旧快照并恢复当前快照()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(PostsPlugin)], cancellationToken: Ct);
        const string userName = "snapshot-author";
        var saved = await site.Users.SaveAsync(new UserDraft { UserName = userName, Email = $"{userName}@example.test", Roles = [CoreRoles.Author] }, "secret-pass-1", Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var author = NetPressClaims.ForUser(saved.User!.Id, userName);

        async Task<TestResponse> Request(string method, string path, int expected, string? title = null, string? etag = null)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (etag is not null)
            {
                headers["If-Match"] = etag;
            }
            var response = await site.SendAsync(new TestRequest(path)
            {
                Method = method,
                User = author,
                Body = title is null ? null : JsonSerializer.Serialize(new { title }, JsonSerializerOptions.Web),
                Headers = headers,
            }, Ct);
            Assert.True(response.StatusCode == expected, $"{method} {path}: {response.StatusCode}, {response.Body}");
            return response;
        }

        static JsonElement ReadBody(TestResponse response)
        {
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }

        const string originalTitle = "文章原题";
        const string newTitle = "自动保存乙";
        var creation = await Request("POST", "/api/v1/content/post", StatusCodes.Status201Created, originalTitle);
        var original = ReadBody(creation);
        var originalVersion = original.GetProperty("version").GetInt32();
        var originalEtag = creation.Headers.ETag.ToString();
        Assert.NotEmpty(originalEtag);
        var contentPath = $"/api/v1/content/post/{original.GetProperty("id").GetInt64()}";
        var autosavePath = $"{contentPath}/autosave";
        var first = ReadBody(await Request("POST", autosavePath, StatusCodes.Status200OK, "自动保存甲"));
        var revisionId = first.GetProperty("id").GetInt64();
        var revisionPath = $"{contentPath}/revisions/{revisionId}";
        var oldSnapshot = ReadBody(await Request("GET", revisionPath, StatusCodes.Status200OK));
        Assert.Equal("自动保存甲", oldSnapshot.GetProperty("title").GetString());
        var oldTimestamp = oldSnapshot.GetProperty("createdAt");

        // 冻结的夹具时钟下，覆盖仍应更新同一条修订的时间戳。
        var second = ReadBody(await Request("POST", autosavePath, StatusCodes.Status200OK, newTitle));
        Assert.Equal(revisionId, second.GetProperty("id").GetInt64());
        Assert.True(second.GetProperty("createdAt").GetDateTimeOffset() > oldTimestamp.GetDateTimeOffset());

        var restorePath = $"{revisionPath}/restore";
        await Request("POST", $"{restorePath}?revisionAt={Uri.EscapeDataString(oldTimestamp.GetString()!)}", StatusCodes.Status409Conflict, etag: originalEtag);
        var unchanged = ReadBody(await Request("GET", contentPath, StatusCodes.Status200OK));
        Assert.Equal(originalTitle, unchanged.GetProperty("title").GetString());
        Assert.Equal(originalVersion, unchanged.GetProperty("version").GetInt32());

        var current = ReadBody(await Request("GET", revisionPath, StatusCodes.Status200OK));
        Assert.Equal(newTitle, current.GetProperty("title").GetString());
        var currentTimestamp = Uri.EscapeDataString(current.GetProperty("createdAt").GetString()!);
        var restored = await Request("POST", $"{restorePath}?revisionAt={currentTimestamp}", StatusCodes.Status200OK, etag: originalEtag);
        var reloaded = ReadBody(await Request("GET", contentPath, StatusCodes.Status200OK));
        Assert.Equal(newTitle, reloaded.GetProperty("title").GetString());
        Assert.True(reloaded.GetProperty("version").GetInt32() > originalVersion);

        // 旧客户端省略快照时间时，仍按修订 ID 恢复最新内容。
        const string legacyTitle = "自动保存丙";
        var legacyAutosave = ReadBody(await Request("POST", autosavePath, StatusCodes.Status200OK, legacyTitle));
        var legacyPath = $"{contentPath}/revisions/{legacyAutosave.GetProperty("id").GetInt64()}/restore";
        var legacy = ReadBody(await Request("POST", legacyPath, StatusCodes.Status200OK, etag: restored.Headers.ETag.ToString()));
        Assert.Equal(legacyTitle, legacy.GetProperty("title").GetString());
    }

    [Theory]
    [InlineData("success", 3)]
    [InlineData("failure", 3)]
    [InlineData("failure", 1)]
    [InlineData("cancel", 3)]
    public Task 旧租约结束不能覆盖已被其他执行者领取的任务(string outcome, int maxAttempts) =>
        JobLeaseAssertions.旧租约结束不能覆盖已被其他执行者领取的任务(new SqliteDatabaseProvider(), ConnectionString, outcome, maxAttempts);

    [Fact]
    public Task 并发入队保留唯一任务并释放终态占位() =>
        JobDeduplicationAssertions.并发入队保留唯一任务并释放终态占位(new SqliteDatabaseProvider(), ConnectionString, Ct);

    [Fact]
    public async Task 迁移异常取消_建历史表失败_他方持锁超时与解锁失败均不残留或误删迁移锁()
    {
        var provider = new SqliteDatabaseProvider();
        var dbPath = Path.Combine(Path.GetTempPath(), $"netpress-lock-{Guid.NewGuid():N}.db");
        var fileConnStr = $"Data Source={dbPath}";

        static async Task<long> LockRowCountAsync(SqliteConnection conn, CancellationToken ct)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'";
            if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture) == 0)
            {
                return 0;
            }
            cmd.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsLock\"";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
        }

        try
        {
            // 先以显式关闭 WAL 的配置建文件，再确认只读连接不切换日志，正常插件连接可升级旧库。
            var compatibility = new SqliteDatabaseProvider(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Sqlite:EnableWal"] = "false",
                ["Database:Sqlite:BusyTimeoutMilliseconds"] = "1234",
            }).Build());
            var legacyOptions = new DbContextOptionsBuilder();
            compatibility.Configure(legacyOptions, fileConnStr);
            await using (var legacy = new DbContext(legacyOptions.Options))
            {
                await compatibility.MigrateAsync(legacy, Ct);
                legacy.Database.OpenConnection();
                await using var command = legacy.Database.GetDbConnection().CreateCommand();
                command.CommandText = "PRAGMA busy_timeout";
                Assert.Equal(1234L, await command.ExecuteScalarAsync(Ct));
            }

            var readOnlyOptions = new DbContextOptionsBuilder();
            provider.Configure(readOnlyOptions, fileConnStr + ";Mode=ReadOnly");
            await using (var readOnly = new DbContext(readOnlyOptions.Options))
            {
                await readOnly.Database.OpenConnectionAsync(Ct);
                await using var command = readOnly.Database.GetDbConnection().CreateCommand();
                command.CommandText = "PRAGMA main.journal_mode";
                Assert.Equal("delete", await command.ExecuteScalarAsync(Ct));
            }

            // 1. 事务内异常（命令拦截抛错）、直接调 db.Database.MigrateAsync/Migrate 与私有 :memory: 连接均不残留锁，且后续正常迁移立刻通过。
            await using (var memory = new SqliteConnection("Data Source=:memory:"))
            {
                await memory.OpenAsync(Ct);
                var memOptions = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(memOptions, memory.ConnectionString, "__efmigrations_mem_lock", typeof(SqliteTests).Assembly);
                memOptions.UseSqlite(memory);
                memOptions.AddInterceptors(new FailInTransactionCommandInterceptor());
                await using (var memCtx = new SqliteLockSuccessDbContext(memOptions.Options))
                {
                    var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => memCtx.Database.MigrateAsync(Ct));
                    Assert.Equal("mem-tx-boom", ex.Message);
                    Assert.Equal(0, await LockRowCountAsync(memory, Ct));
                }

                var memOkOptions = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(memOkOptions, memory.ConnectionString, "__efmigrations_mem_lock", typeof(SqliteTests).Assembly);
                memOkOptions.UseSqlite(memory);
                await using var memOkCtx = new SqliteLockSuccessDbContext(memOkOptions.Options);
                await memOkCtx.Database.MigrateAsync(Ct);
                Assert.Equal(0, await LockRowCountAsync(memory, Ct));
            }

            // 2. 文件库：Migration.Up 失败（异步/同步）、事务内取消与插件 UseInternalServiceProvider 路径均清锁且不阻断后续迁移。
            var pluginServices = provider.CreatePluginServiceProvider();
            try
            {
                var failBuilder = new DbContextOptionsBuilder<SqliteLockFailingDbContext>();
                provider.Configure(failBuilder, fileConnStr, "__efmigrations_fail_lock", typeof(SqliteTests).Assembly);
                failBuilder.UseInternalServiceProvider(pluginServices);
                await using (var failCtx = new SqliteLockFailingDbContext(failBuilder.Options))
                {
                    var asyncEx = await Assert.ThrowsAsync<InvalidOperationException>(() => failCtx.Database.MigrateAsync(Ct));
                    Assert.Equal("up-boom", asyncEx.Message);
                    var syncEx = Assert.Throws<InvalidOperationException>(() => failCtx.Database.Migrate());
                    Assert.Equal("up-boom", syncEx.Message);
                }

                // 取消发生在迁移事务内（在 CREATE TABLE 执行时触发取消并抛 OperationCanceledException，事务回滚不提前提交）
                using var cancelSource = new CancellationTokenSource();
                var cancelBuilder = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(cancelBuilder, fileConnStr, "__efmigrations_cancel_lock", typeof(SqliteTests).Assembly);
                cancelBuilder.AddInterceptors(new CancelInTransactionCommandInterceptor(cancelSource));
                await using (var cancelCtx = new SqliteLockSuccessDbContext(cancelBuilder.Options))
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelCtx.Database.MigrateAsync(cancelSource.Token));
                }

                // 3. 建历史表阶段失败（取锁后、未进事务 finally 前）
                var historyFailBuilder = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(historyFailBuilder, fileConnStr, "__efmigrations_histfail_lock", typeof(SqliteTests).Assembly);
                historyFailBuilder.AddInterceptors(new FailHistoryCreateInterceptor());
                await using (var histFailCtx = new SqliteLockSuccessDbContext(historyFailBuilder.Options))
                {
                    var histEx = await Assert.ThrowsAsync<InvalidOperationException>(() => histFailCtx.Database.MigrateAsync(Ct));
                    Assert.Equal("history-create-boom", histEx.Message);
                }

                await using var checkConn = new SqliteConnection(fileConnStr);
                await checkConn.OpenAsync(Ct);
                Assert.Equal(0, await LockRowCountAsync(checkConn, Ct));

                // 随后正常迁移立即可获得锁并完成。
                var okBuilder = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(okBuilder, fileConnStr, "__efmigrations_ok_lock", typeof(SqliteTests).Assembly);
                okBuilder.UseInternalServiceProvider(pluginServices);
                await using (var okCtx = new SqliteLockSuccessDbContext(okBuilder.Options))
                {
                    await provider.MigrateAsync(okCtx, Ct);
                }
                Assert.Equal(0, await LockRowCountAsync(checkConn, Ct));

                // 无迁移类的插件也只初始化一次历史表；重建 Shell 不能引起 data_version 变化。
                var emptyBuilder = new DbContextOptionsBuilder();
                provider.Configure(emptyBuilder, fileConnStr, "__efmigrations_empty", typeof(SqliteTests).Assembly);
                await using var empty = new DbContext(emptyBuilder.Options);
                await provider.MigrateAsync(empty, Ct);
                Assert.True(await empty.GetService<IHistoryRepository>().ExistsAsync(Ct));
                using var observer = provider.CreateCacheRevision(fileConnStr);
                var version = await observer.ReadAsync(Ct);
                await provider.MigrateAsync(empty, Ct);
                await using (var rebuilt = new SqliteLockSuccessDbContext(okBuilder.Options))
                {
                    await provider.MigrateAsync(rebuilt, Ct);
                }
                Assert.Equal(version, await observer.ReadAsync(Ct));

                // 写事务未结束时，另一连接仍能读取上一次提交的快照，且插件检查完全无需写锁。
                await using (var writer = checkConn.CreateCommand())
                {
                    writer.CommandText = "BEGIN EXCLUSIVE; INSERT INTO np_lock_probe_ok VALUES (1)";
                    await writer.ExecuteNonQueryAsync(Ct);
                    await using var rebuilt = new SqliteLockSuccessDbContext(okBuilder.Options);
                    rebuilt.Database.OpenConnection();
                    await using var read = rebuilt.Database.GetDbConnection().CreateCommand();
                    read.CommandText = "SELECT COUNT(*) FROM np_lock_probe_ok";
                    Assert.Equal(0L, await read.ExecuteScalarAsync(Ct));
                    await provider.MigrateAsync(rebuilt, Ct);
                    Assert.Equal(version, await observer.ReadAsync(Ct));
                    writer.CommandText = "COMMIT";
                    await writer.ExecuteNonQueryAsync(Ct);
                    Assert.Equal(1L, await read.ExecuteScalarAsync(Ct));
                    Assert.True(await observer.ReadAsync(Ct) > version);
                }

                // EF Core 10 事务后 seeder 抛错时同样释放迁移锁。
                var seederFailBuilder = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(seederFailBuilder, fileConnStr, "__efmigrations_ok_lock", typeof(SqliteTests).Assembly);
                seederFailBuilder.UseAsyncSeeding((_, _, _) => throw new InvalidOperationException("seeder-boom"));
                await using (var seederFailCtx = new SqliteLockSuccessDbContext(seederFailBuilder.Options))
                {
                    var seederEx = await Assert.ThrowsAsync<InvalidOperationException>(() => seederFailCtx.Database.MigrateAsync(Ct));
                    Assert.Equal("seeder-boom", seederEx.Message);
                }
                Assert.Equal(0, await LockRowCountAsync(checkConn, Ct));

                // 4. 他方连接持锁时等待超时，绝不误删他方 token（异步 + 同步）。
                await using (var holderCmd = checkConn.CreateCommand())
                {
                    holderCmd.CommandText = """
                        CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" ("Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY, "Timestamp" TEXT NOT NULL);
                        DELETE FROM "__EFMigrationsLock";
                        INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, 'other-owner#123');
                        """;
                    await holderCmd.ExecuteNonQueryAsync(Ct);
                }

                var contenderBuilder = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(contenderBuilder, fileConnStr, "__efmigrations_contend_lock", typeof(SqliteTests).Assembly);
                contenderBuilder.EnableSqliteMigrationLocking(TimeSpan.FromMilliseconds(250));
                await using (var contender = new SqliteLockSuccessDbContext(contenderBuilder.Options))
                {
                    await Assert.ThrowsAsync<TimeoutException>(() => contender.Database.MigrateAsync(Ct));
                    Assert.Throws<TimeoutException>(() => contender.Database.Migrate());
                }

                await using (var verifyTokenCmd = checkConn.CreateCommand())
                {
                    verifyTokenCmd.CommandText = "SELECT \"Timestamp\" FROM \"__EFMigrationsLock\" WHERE \"Id\" = 1";
                    Assert.Equal("other-owner#123", Convert.ToString(await verifyTokenCmd.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
                    verifyTokenCmd.CommandText = "DELETE FROM \"__EFMigrationsLock\"; DROP TABLE IF EXISTS \"np_lock_probe_ok\";";
                    await verifyTokenCmd.ExecuteNonQueryAsync(Ct);
                }

                // 5. 主体成功但释放锁阶段失败 -> 明确抛出 InvalidOperationException，不静默返回成功。
                var releaseFailBuilder = new DbContextOptionsBuilder<SqliteLockSuccessDbContext>();
                provider.Configure(releaseFailBuilder, fileConnStr, "__efmigrations_relfail_lock", typeof(SqliteTests).Assembly);
                releaseFailBuilder.AddInterceptors(new FailLockDeleteInterceptor());
                await using (var releaseFailCtx = new SqliteLockSuccessDbContext(releaseFailBuilder.Options))
                {
                    var relEx = await Assert.ThrowsAsync<InvalidOperationException>(() => releaseFailCtx.Database.MigrateAsync(Ct));
                    Assert.Contains("未能确认释放迁移锁", relEx.Message, StringComparison.Ordinal);
                }

                // 清理测试拦截留下的锁行
                await using (var cleanupCmd = checkConn.CreateCommand())
                {
                    cleanupCmd.CommandText = "DELETE FROM \"__EFMigrationsLock\"";
                    await cleanupCmd.ExecuteNonQueryAsync(Ct);
                }
            }
            finally
            {
                (pluginServices as IDisposable)?.Dispose();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var file = dbPath + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }

    private sealed class FailInTransactionCommandInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("np_lock_probe_ok", StringComparison.Ordinal))
            {
                Assert.NotNull(command.Transaction);
                throw new InvalidOperationException("mem-tx-boom");
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CancelInTransactionCommandInterceptor(CancellationTokenSource cts) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("np_lock_probe_ok", StringComparison.Ordinal))
            {
                Assert.NotNull(command.Transaction);
                cts.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FailHistoryCreateInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("__efmigrations_histfail_lock", StringComparison.Ordinal)
                && command.CommandText.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("history-create-boom");
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FailLockDeleteInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("DELETE FROM", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("__EFMigrationsLock", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("lock-delete-boom");
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    public sealed class SqliteLockFailingDbContext(DbContextOptions<SqliteLockFailingDbContext> options) : DbContext(options);

    [DbContext(typeof(SqliteLockFailingDbContext))]
    [Migration("20261208000001_Failing")]
    public sealed class SqliteLockFailingMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            throw new InvalidOperationException("up-boom");
    }

    public sealed class SqliteLockSuccessDbContext(DbContextOptions<SqliteLockSuccessDbContext> options) : DbContext(options);

    [DbContext(typeof(SqliteLockSuccessDbContext))]
    [Migration("20261208000002_Ok")]
    public sealed class SqliteLockSuccessMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "np_lock_probe_ok",
                columns: table => new { id = table.Column<long>(nullable: false) },
                constraints: table => table.PrimaryKey("pk_np_lock_probe_ok", static x => x.id));
        }

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropTable("np_lock_probe_ok");
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        return ValueTask.CompletedTask;
    }
}
