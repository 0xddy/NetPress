using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.MySql;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Plugins.Redirection;
using NetPress.Plugins.Redirection.Contracts;
using NetPress.Plugins.Redirection.Data;
using NetPress.Plugins.TurboCache;
using NetPress.Routing;
using NetPress.Testing;
using NetPress.Users;
using Npgsql;

namespace NetPress.Contents.Tests;

/// <summary>管理员经公开 API 配置真实插件，前台请求、数据库及后台任务共同验证站点行为。</summary>
public sealed partial class RedirectionScenariosTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static TypePluginSource.Entry Redirection => new(typeof(RedirectionPlugin), Origin: PluginOrigin.Development);

    [Fact]
    public async Task 迁移链接的精确正则查询与分组顺序即时生效()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "在线规则", position: 10);
        var disabled = await GroupAsync(site, users.Admin, "停用组", position: 0, enabled: false);
        var exportOnly = await GroupAsync(site, users.Admin, "Apache 导出", position: 1, module: 2);

        var catalog = await RuleAsync(site, users.Admin, group.Id, "/Catalog", "/destination");
        await AssertRedirectAsync(site, "/CATALOG/", "/destination");
        await RuleAsync(site, users.Admin, group.Id, "/Strict/", "/strict-target", rule => { rule.IgnoreCase = false; rule.IgnoreSlash = false; });
        await AssertRedirectAsync(site, "/Strict/", "/strict-target");
        Assert.Equal(404, (await site.SendAsync("/strict/", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/Strict", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "^/legacy/([0-9]+)/?$", "/articles/$1", rule => { rule.Regex = true; rule.IgnoreCase = true; });
        await AssertRedirectAsync(site, "/LEGACY/42/", "/articles/42");
        await RuleAsync(site, users.Admin, group.Id, "^/go", "https://partner.example", rule => rule.Regex = true);
        await AssertRedirectAsync(site, "/go.evil.com", "https://partner.example/");
        await RuleAsync(site, users.Admin, group.Id, "^/Case/([0-9]+)\\?item=([a-z]+)$", "/items/$1/$2", rule => { rule.Regex = true; rule.IgnoreCase = false; });
        await AssertRedirectAsync(site, "/Case/7?item=book", "/items/7/book");
        Assert.Equal(404, (await site.SendAsync("/case/7?item=book", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/Case/7/?item=book", Ct)).StatusCode);

        // 精确查询是键值多重集：顺序无关，重复数量不能丢，大小写随规则选项。
        await RuleAsync(site, users.Admin, group.Id, "/exact?tag=one&tag=two&Campaign=UP", "/exact-target");
        await AssertRedirectAsync(site, "/EXACT?campaign=up&TAG=two&tag=ONE", "/exact-target");
        Assert.Equal(404, (await site.SendAsync("/exact?tag=one&Campaign=UP", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/exact?tag=one&tag=two&tag=two&Campaign=UP", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/exact?tag=one&tag=two&Campaign=UP&extra=1", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/query-case?Key=Value", "/query-case-target", rule => rule.IgnoreCase = false);
        await AssertRedirectAsync(site, "/query-case?Key=Value", "/query-case-target");
        Assert.Equal(404, (await site.SendAsync("/query-case?key=Value", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/query-case?Key=value", Ct)).StatusCode);

        await RuleAsync(site, users.Admin, group.Id, "/ignore?required=yes", "/ignore-target?fixed=1", rule => rule.Query = "ignore");
        await AssertRedirectAsync(site, "/ignore?required=YES&extra=discarded", "/ignore-target?fixed=1");
        Assert.Equal(404, (await site.SendAsync("/ignore?extra=1", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/pass?required=yes", "/pass-target?UTM=fixed", rule => rule.Query = "pass");
        var passed = await site.SendAsync("/pass?REQUIRED=YES&utm=incoming&extra=one&extra=two", Ct);
        Assert.Equal(301, passed.StatusCode);
        Assert.StartsWith("/pass-target?", passed.Headers.Location.ToString(), StringComparison.Ordinal);
        var passedQuery = QueryHelpers.ParseQuery(new Uri("http://localhost" + passed.Headers.Location).Query);
        Assert.Equal("fixed", passedQuery["utm"].ToString());
        Assert.Equal("YES", passedQuery["required"].ToString());
        Assert.Equal(new[] { "one", "two" }, passedQuery["extra"].ToArray());
        Assert.Equal(3, passedQuery.Count);
        Assert.Equal(404, (await site.SendAsync("/pass?extra=one", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/pass-case?Key=value", "/pass-case-target?key=fixed", rule => { rule.Query = "pass"; rule.IgnoreCase = false; });
        await AssertRedirectAsync(site, "/pass-case?Key=value&key=incoming&tag=a&tag=a", "/pass-case-target?key=fixed&Key=value&tag=a&tag=a");

        // 执行按全局规则顺序；组顺序只改变列表，停用组与服务器导出组不参与执行。
        await RuleAsync(site, users.Admin, disabled.Id, "/ordered", "/disabled");
        await RuleAsync(site, users.Admin, exportOnly.Id, "/ordered", "/apache-only");
        await RuleAsync(site, users.Admin, group.Id, "/ordered", "/later", rule => rule.Position = 20);
        var first = await RuleAsync(site, users.Admin, group.Id, "/ordered", "/first", rule => rule.Position = 5);
        var lastGroup = await GroupAsync(site, users.Admin, "列表靠后的组", position: 100);
        var globalFirst = await RuleAsync(site, users.Admin, lastGroup.Id, "/ordered", "/global-first", rule => rule.Position = 1);
        await AssertRedirectAsync(site, "/ordered", "/global-first");
        globalFirst.Enabled = false;
        _ = await WriteAsync<RedirectRule>(site, users.Admin, "PUT", $"/rules/{globalFirst.Id}", globalFirst);
        await AssertRedirectAsync(site, "/ordered", "/first");
        first.Enabled = false;
        first = await WriteAsync<RedirectRule>(site, users.Admin, "PUT", $"/rules/{first.Id}", first);
        await AssertRedirectAsync(site, "/ordered", "/later");
        group.Enabled = false;
        group = await WriteAsync<RedirectGroup>(site, users.Admin, "PUT", $"/groups/{group.Id}", group);
        Assert.Equal(404, (await site.SendAsync("/ordered", Ct)).StatusCode);
        group.Enabled = true;
        _ = await WriteAsync<RedirectGroup>(site, users.Admin, "PUT", $"/groups/{group.Id}", group);
        await AssertRedirectAsync(site, "/ordered", "/later");
        var stats = await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{catalog.Id}");
        Assert.Equal(1, stats.Hits);
        Assert.NotNull(stats.LastAccess);
        Assert.Equal(1, first.Hits);
    }

    [Fact]
    public async Task 访问条件双分支与五种动作贯通真实页面和身份()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection, typeof(RedirectionScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "访问条件");
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            _ = await contents.SaveAsync(new ContentDraft("page") { Title = "Landing scene", Slug = "landing-scene", Status = ContentStatus.Published }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "Only random article", Slug = "only-random-article", Status = ContentStatus.Published }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "Protected draft", Slug = "protected-draft", Status = ContentStatus.Draft, AuthorId = users.Author.GetUserId() }, Ct);
        }
        async Task ConditionAsync(string path, string match, string name = "", string value = "", bool regex = false) =>
            _ = await RuleAsync(site, users.Admin, group.Id, path, "/matched", rule =>
            {
                rule.Match = match;
                rule.Condition = new RuleCondition { Name = name, Value = value, Regex = regex };
                rule.UnmatchedTarget = "/unmatched";
            });

        await ConditionAsync("/condition/login", "login");
        await AssertRedirectAsync(site, "/condition/login", "/unmatched");
        await AssertRedirectAsync(site, "/condition/login", "/matched", user: users.Author);
        await ConditionAsync("/condition/role", "role", value: CoreRoles.Editor);
        await AssertRedirectAsync(site, "/condition/role", "/matched", user: users.Editor);
        await AssertRedirectAsync(site, "/condition/role", "/unmatched", user: users.Author);
        await ConditionAsync("/condition/capability", "role", value: "content:post:publish");
        await AssertRedirectAsync(site, "/condition/capability", "/matched", user: users.Author);
        await AssertRedirectAsync(site, "/condition/capability", "/unmatched", user: users.Subscriber);
        await ConditionAsync("/condition/referrer", "referrer", value: "^https://search\\.example/", regex: true);
        await AssertRedirectAsync(site, "/condition/referrer", "/matched", headers: ApiClient.Headers(("Referer", "https://search.example/results")));
        await AssertRedirectAsync(site, "/condition/referrer", "/unmatched");
        await ConditionAsync("/condition/agent", "agent", value: "Mobile|Crawler", regex: true);
        await AssertRedirectAsync(site, "/condition/agent", "/matched", headers: ApiClient.Headers(("User-Agent", "Scene Mobile Browser")));
        await AssertRedirectAsync(site, "/condition/agent", "/unmatched", headers: ApiClient.Headers(("User-Agent", "Desktop")));
        await ConditionAsync("/condition/cookie", "cookie", "campaign", "spring");
        await AssertRedirectAsync(site, "/condition/cookie", "/matched", headers: ApiClient.Headers(("Cookie", "campaign=spring; other=value")));
        await AssertRedirectAsync(site, "/condition/cookie", "/unmatched", headers: ApiClient.Headers(("Cookie", "campaign=autumn")));
        await ConditionAsync("/condition/ip", "ip", value: "203.0.113.0/24,2001:db8::/32");
        await AssertRedirectAsync(site, "/condition/ip", "/matched", headers: ApiClient.Headers(("X-Test-Remote-IP", "203.0.113.25")));
        await AssertRedirectAsync(site, "/condition/ip", "/matched", headers: ApiClient.Headers(("X-Test-Remote-IP", "2001:db8::42")));
        await AssertRedirectAsync(site, "/condition/ip", "/unmatched", headers: ApiClient.Headers(("X-Test-Remote-IP", "198.51.100.25")));
        await ConditionAsync("/condition/server", "server", "HTTP_HOST", "localhost");
        await AssertRedirectAsync(site, "/condition/server", "/matched");
        await AssertRedirectAsync(site, "/condition/server", "/unmatched", headers: ApiClient.Headers(("Host", "other.example")));
        await ConditionAsync("/condition/header", "header", "X-Region", "^(EU|APAC)$", regex: true);
        await AssertRedirectAsync(site, "/condition/header", "/matched", headers: ApiClient.Headers(("X-Region", "APAC")));
        await AssertRedirectAsync(site, "/condition/header", "/unmatched", headers: ApiClient.Headers(("X-Region", "US")));
        await ConditionAsync("/condition/custom", "custom", "campaign", "spring");
        await AssertRedirectAsync(site, "/condition/custom", "/matched", headers: ApiClient.Headers(("X-Campaign", "spring")));
        await AssertRedirectAsync(site, "/condition/custom", "/unmatched");
        await ConditionAsync("/condition/language", "language", value: "en");
        await AssertRedirectAsync(site, "/condition/language", "/matched", headers: ApiClient.Headers(("Accept-Language", "fr;q=1,en-GB;q=0.8")));
        await AssertRedirectAsync(site, "/condition/language", "/unmatched", headers: ApiClient.Headers(("Accept-Language", "en;q=0,fr;q=1")));

        // 无匹配分支的条件不接管，正常文章仍由真实内容管线渲染。
        await RuleAsync(site, users.Admin, group.Id, "/landing-scene", "/should-not-match", rule => { rule.Match = "page"; });
        Assert.Equal(200, (await site.SendAsync("/landing-scene", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/missing-page-scene", "/landing-scene", rule => { rule.Match = "page"; rule.Action = "pass"; });
        var recovered = await site.SendAsync("/missing-page-scene", Ct);
        Assert.Equal(200, recovered.StatusCode);
        Assert.Contains("Landing scene", recovered.Body, StringComparison.Ordinal);
        Assert.Empty(recovered.Headers.Location.ToString());
        await RuleAsync(site, users.Admin, group.Id, "/draft-alias", "/protected-draft", rule => rule.Action = "pass");
        Assert.Equal(404, (await site.SendAsync("/draft-alias", Ct)).StatusCode);
        var authorDraft = await site.SendAsync("/draft-alias", users.Author, Ct);
        Assert.Equal(200, authorDraft.StatusCode);
        Assert.Contains("Protected draft", authorDraft.Body, StringComparison.Ordinal);
        await RuleAsync(site, users.Admin, group.Id, "/rewrite-missing", "/no-such-target", rule => rule.Action = "pass");
        Assert.Equal(404, (await site.SendAsync("/rewrite-missing", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/random-scene", "", rule => { rule.Action = "random"; rule.Code = 302; });
        await AssertRedirectAsync(site, "/random-scene", "/only-random-article", code: 302);
        await RuleAsync(site, users.Admin, group.Id, "/gone-scene", "", rule => { rule.Action = "error"; rule.Code = 410; });
        Assert.Equal(410, (await site.SendAsync("/gone-scene", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/do-nothing-scene", "", rule => { rule.Action = "nothing"; rule.Position = 0; });
        await RuleAsync(site, users.Admin, group.Id, "/do-nothing-scene", "/must-not-run", rule => rule.Position = 10);
        Assert.Equal(404, (await site.SendAsync("/do-nothing-scene", Ct)).StatusCode);
        var notFound = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=do-nothing-scene");
        Assert.Empty(notFound.Items);
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mysql")]
    [InlineData("postgres")]
    public async Task 重定向访问日志与命中统计保留首页和公开REST缓存(string database)
    {
        await using var databaseScope = await SceneDatabase.CreateAsync(database, Ct);
        await using var factory = new SiteFactory(databaseScope.Provider, databaseScope.ConnectionString);
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection, typeof(TurboCachePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.SetupComplete = true;
        settings.NotFoundLogDays = 1;
        settings.RedirectLogDays = 1;
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);

        const string api = "/api/netpress.turbo-cache/v1";
        Assert.Equal(200, (await ApiClient.SendAsync(site, "PUT", api + "/settings",
            new { enabled = true, lifetimeSeconds = 600, swrGraceSeconds = 0, restCacheEnabled = true, storage = "memory" },
            users.Admin, cancellationToken: Ct)).StatusCode);

        const string slug = "deleted-cache-article";
        const string title = "Article to remove from cached views";
        const string list = "/api/v1/content/post?pageSize=5";
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post",
            new { slug, title, status = "published" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(201, created.StatusCode);
        var post = ApiClient.Json(created);
        var path = post.GetProperty("url").GetString()!;
        Assert.Contains(title, (await ReadCachedAsync("/", "NetPress; fwd=uri-miss")).Body, StringComparison.Ordinal);
        await ReadCachedAsync("/", "NetPress; hit");
        Assert.Contains(title, (await ReadCachedAsync(list, "NetPress-REST; fwd=uri-miss")).Body, StringComparison.Ordinal);
        await ReadCachedAsync(list, "NetPress-REST; hit");

        Assert.Equal(204, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{post.GetProperty("id").GetInt64()}",
            user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.DoesNotContain(title, (await ReadCachedAsync("/", "NetPress; fwd=uri-miss")).Body, StringComparison.Ordinal);
        Assert.DoesNotContain(title, (await ReadCachedAsync(list, "NetPress-REST; fwd=uri-miss")).Body, StringComparison.Ordinal);

        Assert.Equal(404, (await site.SendAsync(path, Ct)).StatusCode);
        var logs = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/404?search={slug}");
        Assert.Equal(path, Assert.Single(logs.Items).Url);
        await ReadCachedAsync("/", "NetPress; hit");
        await ReadCachedAsync(list, "NetPress-REST; hit");

        var group = await GroupAsync(site, users.Admin, "缓存回归");
        var permanent = await RuleAsync(site, users.Admin, group.Id, "/cache-301", "/", rule => rule.Code = 301);
        var temporary = await RuleAsync(site, users.Admin, group.Id, "/cache-302", "/", rule => rule.Code = 302);
        await ReadCachedAsync("/", "NetPress; fwd=uri-miss");
        await ReadCachedAsync(list, "NetPress-REST; fwd=uri-miss");
        foreach (var rule in new[] { permanent, temporary })
        {
            var redirect = await site.SendAsync(rule.Url, Ct);
            Assert.Equal(rule.Code, redirect.StatusCode);
            Assert.Equal(rule.Target, redirect.Headers.Location.ToString());
            var statistics = await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{rule.Id}");
            Assert.Equal(1, statistics.Hits);
            Assert.NotNull(statistics.LastAccess);
            var redirectLogs = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}");
            Assert.Equal(rule.Code, Assert.Single(redirectLogs.Items).Code);
            await ReadCachedAsync("/", "NetPress; hit");
            await ReadCachedAsync(list, "NetPress-REST; hit");
        }

        temporary.Target = "/?updated=1";
        _ = await WriteAsync<RedirectRule>(site, users.Admin, "PUT", $"/rules/{temporary.Id}", temporary);
        await ReadCachedAsync("/", "NetPress; fwd=uri-miss");
        await ReadCachedAsync(list, "NetPress-REST; fwd=uri-miss");
        var changed = await site.SendAsync(temporary.Url, Ct);
        Assert.Equal(302, changed.StatusCode);
        Assert.Equal(temporary.Target, changed.Headers.Location.ToString());
        await ReadCachedAsync("/", "NetPress; hit");
        await ReadCachedAsync(list, "NetPress-REST; hit");

        async Task<TestResponse> ReadCachedAsync(string url, string status)
        {
            var response = await site.SendAsync(url, Ct);
            Assert.Equal(200, response.StatusCode);
            Assert.Equal(status, response.Headers["Cache-Status"].ToString());
            return response;
        }
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mysql")]
    [InlineData("postgres")]
    public async Task 后台状态写入保留公开缓存而普通插件文档仍使其失效(string provider)
    {
        await using var database = await SceneDatabase.CreateAsync(provider, Ct);
        await using var factory = new SiteFactory(database.Provider, database.ConnectionString);
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection, typeof(TurboCachePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string cacheApi = "/api/netpress.turbo-cache/v1";
        Assert.Equal(200, (await ApiClient.SendAsync(site, "PUT", cacheApi + "/settings",
            new { enabled = true, lifetimeSeconds = 600, swrGraceSeconds = 0, restCacheEnabled = true, storage = "memory" },
            users.Admin, cancellationToken: Ct)).StatusCode);
        await AssertCacheAsync("fwd=uri-miss");
        await AssertCacheAsync("hit");

        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "test-cache-token" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(201, created.StatusCode);
        await AssertCacheAsync("hit");
        var secret = ApiClient.Json(created).GetProperty("secret").GetString()!;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var tokenService = services.GetRequiredService<IAccessTokenService>();
        var authenticated = Assert.IsType<AccessTokenAuthenticated>(await tokenService.AuthenticateAsync(secret, Ct));
        Assert.NotNull(authenticated.Token.LastUsedAt);
        await AssertCacheAsync("hit");
        Assert.True(await tokenService.RevokeAsync(authenticated.Token.Id, cancellationToken: Ct));
        await AssertCacheAsync("hit");

        var db = services.GetRequiredService<NetPressDbContext>();
        Assert.Equal(1, await db.Users.Where(row => row.Id == authenticated.User.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.AccessFailedCount, 1)
                .SetProperty(row => row.ConcurrencyStamp, "new-stamp"), Ct));
        await AssertCacheAsync("hit");
        Assert.Equal(200, (await ApiClient.GetAsync(site, RedirectionIds.Api + "/rss-link", users.Admin, cancellationToken: Ct)).StatusCode);
        await AssertCacheAsync("hit");

        var redirects = services.GetRequiredService<RedirectionDbContext>();
        redirects.ContentUrls.Add(new ContentUrlRow { ContentId = 1, Type = "post", Url = "/internal-snapshot", UpdatedAt = DateTime.UtcNow });
        await redirects.SaveChangesAsync(Ct);
        await AssertCacheAsync("hit");

        var audit = new DocumentRecord { PluginId = "netpress.audit", Collection = "shell", Key = "last", Json = "{}" };
        var visit = new DocumentRecord { PluginId = "netpress.classic-editor", Collection = "last-editor", Key = "1", Json = "{}" };
        db.Documents.AddRange(audit, visit);
        await db.SaveChangesAsync(Ct);
        await AssertCacheAsync("hit");
        audit.Json = """{"version":1}""";
        db.Documents.Remove(visit);
        await db.SaveChangesAsync(Ct);
        await AssertCacheAsync("hit");

        audit.Key = "Last";
        await db.SaveChangesAsync(Ct);
        await AssertCacheAsync("fwd=uri-miss");
        await AssertCacheAsync("hit");
        audit.Key = "last";
        await db.SaveChangesAsync(Ct);
        await AssertCacheAsync("fwd=uri-miss");

        // 条件型重定向规则命中的 URL 在未触发拦截而放行时必须排除公开页面缓存，避免 TurboCache L0 缓存普通 200 而绕过后续条件拦截
        var condGroup = await GroupAsync(site, users.Admin, "条件缓存隔离");
        var condRule = await RuleAsync(site, users.Admin, condGroup.Id, "/", "", rule =>
        {
            rule.Match = "header";
            rule.Condition = new RuleCondition { Name = "X-Block-Access", Value = "deny" };
            rule.Action = "error";
            rule.Code = StatusCodes.Status403Forbidden;
        });
        var allowedHome = await site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, allowedHome.StatusCode);
        Assert.Contains("no-store", allowedHome.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);
        var blockedHome = await site.SendAsync(new TestRequest("/") { Headers = ApiClient.Headers(("X-Block-Access", "deny")) }, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, blockedHome.StatusCode);
        Assert.Equal(200, (await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/rules/bulk", new { action = "delete", ids = new[] { condRule.Id } }, users.Admin, cancellationToken: Ct)).StatusCode);

        async Task AssertCacheAsync(string status)
        {
            var home = await site.SendAsync("/", Ct);
            var list = await site.SendAsync("/api/v1/content/post?pageSize=5", Ct);
            Assert.Equal(200, home.StatusCode);
            Assert.Equal(200, list.StatusCode);
            Assert.Equal($"NetPress; {status}", home.Headers["Cache-Status"].ToString());
            Assert.Equal($"NetPress-REST; {status}", list.Headers["Cache-Status"].ToString());
        }
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mysql")]
    [InlineData("postgres")]
    public async Task 日志命中清理内容监测与分组删除跨数据库保持一致(string database)
    {
        await using var databaseScope = await SceneDatabase.CreateAsync(database, Ct);
        await using var factory = new SiteFactory(databaseScope.Provider, databaseScope.ConnectionString);
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection, typeof(RedirectionScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "日志和监测");
        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        Assert.Equal("none", settings.IpLogging);
        settings.SetupComplete = true;
        settings.RedirectLogDays = 1;
        settings.NotFoundLogDays = 1;
        settings.LogHeaders = true;
        settings.MonitorGroupId = group.Id;
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var rule = await RuleAsync(site, users.Admin, group.Id, "/logged-scene", "/new-location");
        var incoming = ApiClient.Headers(("User-Agent", "Scene Browser"), ("Referer", "https://source.example/article"),
            ("Authorization", "Basic scene-secret"), ("Cookie", "session=scene-secret"), ("X-Test-Remote-IP", "203.0.113.25"));
        await AssertRedirectAsync(site, "/logged-scene", "/new-location", headers: incoming);
        await AssertRedirectAsync(site, "/logged-scene", "/new-location", headers: incoming);
        var logs = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}");
        Assert.Equal(2, logs.Total);
        Assert.All(logs.Items, log =>
        {
            Assert.Equal(rule.Id, log.RuleId);
            Assert.Equal("GET", log.Method);
            Assert.Equal("Scene Browser", log.Agent);
            Assert.Equal("https://source.example/article", log.Referrer);
            Assert.Equal("", log.Ip);
            Assert.Contains(log.Headers, static header => header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) && header.Value == "Scene Browser");
            Assert.DoesNotContain(log.Headers.Values, static value => value.Contains("scene-secret", StringComparison.Ordinal));
        });
        var counted = await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{rule.Id}");
        Assert.Equal(2, counted.Hits);
        Assert.Equal(factory.Fixture.Clock.GetUtcNow().UtcDateTime, counted.LastAccess);
        var grouped = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}&groupBy=url");
        var aggregate = Assert.Single(grouped.Items);
        Assert.Equal(2, aggregate.Count);
        var removedLogs = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/redirect/bulk", new BulkRequest
        {
            Action = "delete",
            Ids = [aggregate.Id],
            Query = new TableQuery { GroupBy = "url", RuleId = rule.Id },
        });
        Assert.Equal(2, removedLogs.GetProperty("affected").GetInt32());
        Assert.Empty((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}")).Items);
        Assert.Equal(2, (await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{rule.Id}")).Hits);

        settings.IpLogging = "anonymize";
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await AssertRedirectAsync(site, "/logged-scene", "/new-location", headers: incoming);
        Assert.Equal("203.0.113.0", (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}")).Items[0].Ip);
        settings.IpLogging = "full";
        settings.IpSource = "X-Forwarded-For";
        settings.TrustedProxies = ["203.0.113.0/24"];
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await AssertRedirectAsync(site, "/logged-scene", "/new-location", headers: ApiClient.Headers(("X-Test-Remote-IP", "203.0.113.25"), ("X-Forwarded-For", "198.51.100.25")));
        Assert.Equal("198.51.100.25", (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}")).Items[0].Ip);
        await AssertRedirectAsync(site, "/logged-scene", "/new-location", headers: ApiClient.Headers(("X-Test-Remote-IP", "192.0.2.25"), ("X-Forwarded-For", "198.51.100.25")));
        Assert.Equal("192.0.2.25", (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}")).Items[0].Ip);
        await AssertRedirectAsync(site, "/logged-scene", "/new-location", headers: ApiClient.Headers(("X-Test-Remote-IP", "203.0.113.25"), ("X-Forwarded-For", "junk, 198.51.100.25")));
        Assert.Equal("198.51.100.25", (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={rule.Id}")).Items[0].Ip);

        // 排除日志只影响记录；命中与最近访问仍然增长。
        var quiet = await RuleAsync(site, users.Admin, group.Id, "/quiet-scene", "/new-location", item => item.ExcludeLogs = true);
        await AssertRedirectAsync(site, "/quiet-scene", "/new-location");
        Assert.Empty((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={quiet.Id}")).Items);
        Assert.Equal(1, (await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{quiet.Id}")).Hits);

        Assert.Equal(404, (await site.SendAsync("/ignore-this-404", Ct)).StatusCode);
        var missing = Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=ignore-this-404")).Items);
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/404/bulk", new BulkRequest { Action = "ignore", Ids = [missing.Id], GroupId = group.Id });
        var beforeIgnored = (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=ignore-this-404")).Total;
        Assert.Equal(404, (await site.SendAsync("/ignore-this-404", Ct)).StatusCode);
        Assert.Equal(beforeIgnored, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=ignore-this-404")).Total);
        Assert.Equal("nothing", Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=ignore-this-404")).Items).Action);
        Assert.Equal(404, (await site.SendAsync("/repair-this-404", Ct)).StatusCode);
        var toRepair = Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=repair-this-404")).Items);
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/404/bulk", new BulkRequest { Action = "redirect", Ids = [toRepair.Id], GroupId = group.Id, Target = "/new-location" });
        await AssertRedirectAsync(site, "/repair-this-404", "/new-location");

        // 只授予日志能力的订阅者能读取日志，不能借「生成规则」越过编辑能力。
        Assert.Equal(200, (await ApiClient.GetAsync(site, RedirectionIds.Api + "/logs/404", users.Subscriber, cancellationToken: Ct)).StatusCode);
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/logs/404/bulk", new BulkRequest { Action = "redirect", Ids = [toRepair.Id], GroupId = group.Id, Target = "/forbidden" }, users.Subscriber, cancellationToken: Ct), 403);

        // 删除分组级联删除规则，但历史访问记录继续可查。
        var temporaryGroup = await GroupAsync(site, users.Admin, "临时活动");
        var removedRule = await RuleAsync(site, users.Admin, temporaryGroup.Id, "/archived-campaign", "/new-location");
        await AssertRedirectAsync(site, "/archived-campaign", "/new-location");
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/groups/bulk", new BulkRequest { Action = "delete", Ids = [temporaryGroup.Id] });
        Assert.Equal(404, (await ApiClient.GetAsync(site, RedirectionIds.Api + $"/rules/{removedRule.Id}", users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={removedRule.Id}")).Items);

        factory.Fixture.Clock.Advance(TimeSpan.FromDays(2));
        await AssertRedirectAsync(site, "/logged-scene", "/new-location");
        Assert.Equal(404, (await site.SendAsync("/fresh-404", Ct)).StatusCode);
        var maintenance = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/maintenance", new { });
        Assert.True(maintenance.GetProperty("queued").GetBoolean());
        Assert.True(await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(max: 100, cancellationToken: Ct) > 0);
        await using (var scope = site.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<RedirectionDbContext>();
            Assert.False(await data.Logs.AnyAsync(row => row.Id == missing.Id, Ct));
            Assert.False(await data.Logs.AnyAsync(row => row.RuleId == removedRule.Id, Ct));
            Assert.Single(await data.Logs.Where(row => row.RuleId == rule.Id).ToListAsync(Ct));
            Assert.Single(await data.Logs.Where(row => row.Url == "/fresh-404").ToListAsync(Ct));
        }

        // 发布后改 slug，由内容事件建立规则；实际命中日志证明不是核心旧 slug 猜测代劳。
        long contentId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var original = (await contents.SaveAsync(new ContentDraft("post") { Title = "Monitored article", Slug = "monitor-original", Status = ContentStatus.Published }, Ct)).Content!;
            contentId = original.Id;
            _ = await contents.SaveAsync(original.ToDraft() with { Slug = "monitor-changed" }, Ct);
        }
        var monitored = Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=monitor-original")).Items);
        Assert.Equal(group.Id, monitored.GroupId);
        Assert.Equal("/monitor-changed", monitored.Target);
        await AssertRedirectAsync(site, "/monitor-original", "/monitor-changed");
        Assert.Equal(1, (await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{monitored.Id}")).Hits);
        Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={monitored.Id}")).Items);
        await using (var scope = site.CreateScope())
            Assert.Equal("/monitor-changed", (await scope.ServiceProvider.GetRequiredService<RedirectionDbContext>().ContentUrls.SingleAsync(row => row.ContentId == contentId, Ct)).Url);

        // 原版关联后缀可独立选择；连续改名时最早的 feed 链接也直接指向最终目标。
        settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.AssociatedRedirects = true;
        settings.AssociatedPath = "feed";
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var current = (await contents.GetAsync(contentId, Ct))!;
            var changed = (await contents.SaveAsync(current.ToDraft() with { Slug = "monitor-final" }, Ct)).Content!;
            _ = await contents.SaveAsync(changed.ToDraft() with { Slug = "monitor-latest" }, Ct);
        }
        await AssertRedirectAsync(site, "/monitor-changed/feed", "/monitor-latest/feed");
        await AssertRedirectAsync(site, "/monitor-original", "/monitor-latest");

        settings.RedirectLogDays = -1;
        settings.NotFoundLogDays = -1;
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var retained = (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/redirect")).Total;
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(30));
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/maintenance", new { });
        _ = await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(max: 100, cancellationToken: Ct);
        Assert.Equal(retained, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/redirect")).Total);
        settings.RedirectLogDays = 0;
        settings.NotFoundLogDays = 0;
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var old404Total = (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404")).Total;
        await AssertRedirectAsync(site, "/logged-scene", "/new-location");
        Assert.Equal(404, (await site.SendAsync("/logging-is-disabled", Ct)).StatusCode);
        Assert.Equal(retained, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/redirect")).Total);
        Assert.Equal(old404Total, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404")).Total);
    }

    [Fact]
    public async Task 监测任务重放和回收站校准保留未变化的重定向规则版本()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.MonitorTrash = true;
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);

        Content renamed;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var original = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "Monitored retry",
                Slug = "monitored-retry",
                Status = ContentStatus.Published,
            }, Ct)).Content!;
            renamed = (await contents.SaveAsync(original.ToDraft() with { Slug = "monitored-current" }, Ct)).Content!;
        }

        var rule = Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=monitored-retry")).Items);
        Assert.True(rule.Enabled);
        Assert.Equal("/monitored-current", rule.Target);
        var path = $"/rules/{rule.Id}";
        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        Assert.True(await runner.RunPendingAsync(max: 100, cancellationToken: Ct) > 0);
        Assert.Equal(rule.Version, (await GetAsync<RedirectRule>(site, users.Admin, path)).Version);

        await using (var scope = site.CreateScope())
            _ = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(renamed.ToDraft() with { Status = ContentStatus.Trashed }, Ct);

        var disabled = await GetAsync<RedirectRule>(site, users.Admin, path);
        Assert.False(disabled.Enabled);
        Assert.Equal("/", disabled.Target);
        Assert.True(disabled.Version > rule.Version);
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/maintenance", new { });
        Assert.True(await runner.RunPendingAsync(max: 100, cancellationToken: Ct) > 0);
        Assert.Equal(disabled.Version, (await GetAsync<RedirectRule>(site, users.Admin, path)).Version);
    }

    [Fact]
    public async Task 导入预览重复策略原子失败和并发权限防伪守住写入边界()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "导入迁移");
        var initial = await RuleAsync(site, users.Admin, group.Id, "/versioned-rule", "/before-edit");
        await AssertRedirectAsync(site, "/versioned-rule", "/before-edit");
        var staleRule = Copy(initial);
        initial.Target = "/after-edit";
        initial.Hits = 700;
        initial.LastAccess = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var changed = await WriteAsync<RedirectRule>(site, users.Admin, "PUT", $"/rules/{initial.Id}", initial);
        Assert.Equal(staleRule.Version + 1, changed.Version);
        Assert.Equal(1, changed.Hits);
        Assert.Equal(factory.Fixture.Clock.GetUtcNow().UtcDateTime, changed.LastAccess);
        AssertProblem(await ApiClient.SendAsync(site, "PUT", RedirectionIds.Api + $"/rules/{initial.Id}", staleRule, users.Admin, cancellationToken: Ct), 409);
        await AssertRedirectAsync(site, "/versioned-rule", "/after-edit");
        var staleGroup = Copy(group);
        group.Name = "更新后的组";
        group = await WriteAsync<RedirectGroup>(site, users.Admin, "PUT", $"/groups/{group.Id}", group);
        Assert.Equal(staleGroup.Version + 1, group.Version);
        AssertProblem(await ApiClient.SendAsync(site, "PUT", RedirectionIds.Api + $"/groups/{group.Id}", staleGroup, users.Admin, cancellationToken: Ct), 409);
        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        var staleSettings = Copy(settings);
        settings.SetupComplete = true;
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        AssertProblem(await ApiClient.SendAsync(site, "PUT", RedirectionIds.Api + "/settings", staleSettings, users.Admin, cancellationToken: Ct), 409);
        var invalid = AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/rules", new RedirectRule { Url = "relative-source", Target = "/target", GroupId = group.Id }, users.Admin, cancellationToken: Ct), 400);
        Assert.StartsWith("redirection.", invalid.GetProperty("code").GetString()!, StringComparison.Ordinal);
        Assert.True(invalid.GetProperty("fieldErrors").TryGetProperty("url", out var fields));
        Assert.NotEmpty(fields.EnumerateArray());

        var request = new ImportRequest
        {
            Format = "json",
            GroupId = group.Id,
            Sections = ["redirects"],
            Content = JsonSerializer.Serialize(new TransferBundle { Redirects = [new RedirectRule { Url = "/imported-scene", Target = "/imported-target", GroupId = group.Id }] }, JsonSerializerOptions.Web),
        };
        var before = (await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules")).Total;
        var preview = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import/preview", request);
        Assert.Equal(1, preview.Created);
        Assert.Equal(before, (await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules")).Total);
        var created = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", request);
        Assert.Equal(1, created.Created);
        await AssertRedirectAsync(site, "/imported-scene", "/imported-target");
        var imported = Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=imported-scene")).Items);
        request.Duplicates = "ignore";
        var ignored = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", request);
        Assert.Equal(1, ignored.Skipped);
        Assert.Equal(0, ignored.Created);
        Assert.Equal(before + 1, (await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules")).Total);
        request.Duplicates = "update";
        request.Content = JsonSerializer.Serialize(new TransferBundle { Redirects = [new RedirectRule { Url = "/imported-scene", Target = "/updated-import", GroupId = group.Id }] }, JsonSerializerOptions.Web);
        var updated = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", request);
        Assert.Equal(1, updated.Updated);
        Assert.Equal(imported.Id, Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=imported-scene")).Items).Id);
        await AssertRedirectAsync(site, "/imported-scene", "/updated-import");
        request.Duplicates = "new";
        Assert.Equal(1, (await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", request)).Created);
        Assert.Equal(2, (await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=imported-scene")).Total);

        // 一批里有效行排在前面也不能先提交；不允许静默丢掉坏行而留下半份迁移。
        request.Content = JsonSerializer.Serialize(new TransferBundle
        {
            Redirects =
            [
                new RedirectRule { Url = "/must-rollback", Target = "/valid-target", GroupId = group.Id },
                new RedirectRule { Url = "/invalid-import", Target = "javascript:alert(1)", GroupId = group.Id },
            ],
        }, JsonSerializerOptions.Web);
        var beforeFailure = (await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules")).Total;
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/import", request, users.Admin, cancellationToken: Ct), 400);
        Assert.Equal(beforeFailure, (await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules")).Total);
        Assert.Empty((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?search=must-rollback")).Items);

        // 转义后非法正则与命名/编号混用分组在导入预览阶段即按 .NET 规则拦截。
        foreach (var badPattern in new[] { "/item/%28unclosed", "/item/(?<slug>[a-z]+)/([0-9]+)" })
        {
            request.Content = JsonSerializer.Serialize(new TransferBundle
            {
                Redirects = [new RedirectRule { Url = badPattern, Regex = true, Target = "/fallback", GroupId = group.Id }],
            }, JsonSerializerOptions.Web);
            AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/import/preview", request, users.Admin, cancellationToken: Ct), 400);
        }

        AssertProblem(await ApiClient.GetAsync(site, RedirectionIds.Api + "/rules", cancellationToken: Ct), 401);
        foreach (var path in new[] { "/rules", "/settings", "/logs/redirect", "/diagnostics" })
            AssertProblem(await ApiClient.GetAsync(site, RedirectionIds.Api + path, users.Author, cancellationToken: Ct), 403);
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/rules", new RedirectRule { Url = "/forbidden", Target = "/target", GroupId = group.Id }, users.Author, cancellationToken: Ct), 403);

        // 真实 Cookie 登录走宿主 CSRF；直接测试身份不会替代这条安全路径。
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(200, login.StatusCode);
        var authCookie = ApiClient.Cookie(login, "np_auth");
        var cookieHeaders = ApiClient.Headers(("Cookie", authCookie));
        var cookieRule = new RedirectRule { Url = "/cookie-created", Target = "/target", GroupId = group.Id };
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/rules", cookieRule, headers: cookieHeaders, cancellationToken: Ct), 403);
        var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: cookieHeaders, cancellationToken: Ct);
        var authenticated = ApiClient.Headers(("Cookie", authCookie + "; " + ApiClient.Cookie(csrf, "np_csrf")), ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!));
        _ = Read<RedirectRule>(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/rules", cookieRule, headers: authenticated, cancellationToken: Ct));
        await AssertRedirectAsync(site, "/cookie-created", "/target");
    }

    [Fact]
    public async Task 站点规范化响应头检查诊断与RSS均沿用公开边界()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var bootstrap = await GetAsync<JsonElement>(site, users.Admin, "/bootstrap");
        Assert.True(bootstrap.GetProperty("schemaVersion").GetInt32() > 0);
        Assert.Contains(bootstrap.GetProperty("contentTypes").EnumerateArray(), static type => type.GetProperty("name").GetString() == "post");
        var group = await GroupAsync(site, users.Admin, "站点迁移");
        var first = await RuleAsync(site, users.Admin, group.Id, "/chain-first", "/chain-second");
        var second = await RuleAsync(site, users.Admin, group.Id, "/chain-second", "/chain-last");
        var check = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/check", new CheckRequest { Url = "/chain-first" });
        Assert.True(check.GetProperty("matched").GetBoolean());
        Assert.False(check.GetProperty("loop").GetBoolean());
        var chain = check.GetProperty("chain").EnumerateArray().ToArray();
        Assert.Contains(chain, item => item.GetProperty("ruleId").GetInt64() == first.Id);
        Assert.Contains(chain, item => item.GetProperty("ruleId").GetInt64() == second.Id);
        Assert.Equal(0, (await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{first.Id}")).Hits);
        await RuleAsync(site, users.Admin, group.Id, "/check-loop-a", "/check-loop-b");
        await RuleAsync(site, users.Admin, group.Id, "/check-loop-b", "/check-loop-a");
        Assert.True((await WriteAsync<JsonElement>(site, users.Admin, "POST", "/check", new CheckRequest { Url = "/check-loop-a" })).GetProperty("loop").GetBoolean());
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var probeResult = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/check", new CheckRequest { Mode = "http", Url = "/chain-first" });
            Assert.Equal("http", probeResult.GetProperty("mode").GetString());
        }

        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.AutoTarget = "/generated-$hex$";
        settings.HttpCacheSeconds = -1;
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var generated = await RuleAsync(site, users.Admin, group.Id, "", "/中文目标?参数=值");
        Assert.StartsWith("/generated-", generated.Url, StringComparison.Ordinal);
        var unicode = await AssertRedirectAsync(site, generated.Url, "/%E4%B8%AD%E6%96%87%E7%9B%AE%E6%A0%87?%E5%8F%82%E6%95%B0=%E5%80%BC");
        Assert.Contains("no-store", unicode.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        settings.Site.Headers =
        [
            new SiteHeader { Name = "X-Site-Scene", Value = "page", Location = "site" },
            new SiteHeader { Name = "X-Redirect-Scene", Value = "redirect", Location = "redirect" },
            new SiteHeader { Name = "X-All-Scene", Value = "all", Location = "all" },
        ];
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var page = await site.SendAsync("/", Ct);
        Assert.Equal(200, page.StatusCode);
        Assert.Equal("page", page.Headers["X-Site-Scene"].ToString());
        Assert.Equal("all", page.Headers["X-All-Scene"].ToString());
        Assert.Empty(page.Headers["X-Redirect-Scene"].ToString());
        var redirect = await AssertRedirectAsync(site, "/chain-first", "/chain-second");
        Assert.Equal("redirect", redirect.Headers["X-Redirect-Scene"].ToString());
        Assert.Equal("all", redirect.Headers["X-All-Scene"].ToString());
        Assert.Empty(redirect.Headers["X-Site-Scene"].ToString());

        var rssUrl = (await GetAsync<JsonElement>(site, users.Admin, "/rss-link")).GetProperty("url").GetString()!;
        var rssPath = Uri.TryCreate(rssUrl, UriKind.Absolute, out var absolute) ? absolute.PathAndQuery : rssUrl;
        await using (var rssScope = site.CreateScope())
        {
            var rssDb = rssScope.ServiceProvider.GetRequiredService<RedirectionDbContext>();
            rssDb.Logs.Add(new LogRow
            {
                Kind = "redirect",
                Url = "/ctrl\u0001path",
                Target = "/safe",
                Code = 301,
                Method = "GET",
                Agent = "",
                Referrer = "",
                Ip = "",
                Domain = "",
                RedirectBy = "redirection",
                Headers = "{}",
                CreatedAt = factory.Fixture.Clock.GetUtcNow().UtcDateTime,
            });
            await rssDb.SaveChangesAsync(Ct);
        }
        var rss = await site.SendAsync(rssPath, Ct);
        Assert.Equal(200, rss.StatusCode);
        Assert.Contains("<rss", rss.Body, StringComparison.Ordinal);
        Assert.Contains("/chain-first", rss.Body, StringComparison.Ordinal);
        var logRss = await site.SendAsync(rssPath + "&kind=redirect", Ct);
        Assert.Equal(200, logRss.StatusCode);
        Assert.Contains("/ctrlpath", logRss.Body, StringComparison.Ordinal);
        var oldToken = QueryHelpers.ParseQuery(new Uri("http://localhost" + rssPath).Query)["token"].ToString();
        Assert.NotEmpty(oldToken);
        var exported = await WriteAsync<ExportFile>(site, users.Admin, "POST", "/export/preview", new ExportRequest { Sections = ["settings"] });
        Assert.DoesNotContain(oldToken, exported.Content, StringComparison.Ordinal);
        var rotated = (await WriteAsync<JsonElement>(site, users.Admin, "POST", "/rss-link", new { })).GetProperty("url").GetString()!;
        Assert.NotEqual(rssUrl, rotated);
        Assert.InRange((await site.SendAsync(rssPath, Ct)).StatusCode, 400, 499);

        // 令牌轮换也更新配置版本；后续编辑从真实读取结果取得新版本。
        settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.Site.ForceHttps = true;
        settings.Site.Aliases = ["alias.test"];
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await AssertRedirectAsync(site, "/secure-scene?x=1", "https://example.test/secure-scene?x=1", headers: ApiClient.Headers(("Host", "example.test")));
        // 别名域跳转到 HTTPS 主域名时不拼出 :80 / :443 默认端口
        var aliasRedirect = await ApiClient.GetAsync(site, "/alias-scene?k=1", headers: ApiClient.Headers(("Host", "alias.test")), cancellationToken: Ct);
        Assert.Equal(301, aliasRedirect.StatusCode);
        var aliasLocation = aliasRedirect.Headers.Location.ToString();
        Assert.StartsWith("https://", aliasLocation, StringComparison.Ordinal);
        Assert.DoesNotContain(":80/", aliasLocation, StringComparison.Ordinal);
        Assert.DoesNotContain(":443/", aliasLocation, StringComparison.Ordinal);
        Assert.EndsWith("/alias-scene?k=1", aliasLocation, StringComparison.Ordinal);
        settings.Site.Aliases = [];
        // 管理和 API 由宿主负责；站点规则不能使后台配置入口形成 HTTPS/迁站循环。
        var adminPage = await site.SendAsync("/admin/redirection", users.Admin, Ct);
        Assert.Equal(200, adminPage.StatusCode);
        Assert.Empty(adminPage.Headers["X-All-Scene"].ToString());
        var apiBootstrap = await ApiClient.GetAsync(site, RedirectionIds.Api + "/bootstrap", users.Admin, cancellationToken: Ct);
        Assert.Equal(200, apiBootstrap.StatusCode);
        Assert.Empty(apiBootstrap.Headers["X-All-Scene"].ToString());
        settings.Site.ForceHttps = false;
        settings.Site.PreferredDomain = "add";
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await AssertRedirectAsync(site, "/domain-scene?x=1", "http://www.example.test/domain-scene?x=1", headers: ApiClient.Headers(("Host", "example.test")));
        settings.Site.PreferredDomain = "remove";
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await AssertRedirectAsync(site, "/domain-scene", "http://example.test/domain-scene", headers: ApiClient.Headers(("Host", "www.example.test")));
        settings.Site.PreferredDomain = "none";
        settings.Site.Relocate = "https://new.example/base";
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await AssertRedirectAsync(site, "/move-scene?x=1", "https://new.example/base/move-scene?x=1");
        var diagnostics = await GetAsync<JsonElement>(site, users.Admin, "/diagnostics");
        Assert.True(diagnostics.GetProperty("healthy").GetBoolean());
        Assert.True(diagnostics.GetProperty("counts").GetProperty("rules").GetInt32() >= 4);
        Assert.All(diagnostics.GetProperty("checks").EnumerateArray(), static item => Assert.True(item.GetProperty("ok").GetBoolean()));
    }

    private static Task<RedirectGroup> GroupAsync(TestSite site, ClaimsPrincipal admin, string name, int position = 0, bool enabled = true, int module = 1) =>
        WriteAsync<RedirectGroup>(site, admin, "POST", "/groups", new RedirectGroup { Name = name, Position = position, Enabled = enabled, Module = module });

    private static Task<RedirectRule> RuleAsync(TestSite site, ClaimsPrincipal admin, long groupId, string url, string target, Action<RedirectRule>? configure = null)
    {
        var rule = new RedirectRule { GroupId = groupId, Url = url, Target = target };
        configure?.Invoke(rule);
        return WriteAsync<RedirectRule>(site, admin, "POST", "/rules", rule);
    }

    private static async Task<T> GetAsync<T>(TestSite site, ClaimsPrincipal user, string path) =>
        Read<T>(await ApiClient.GetAsync(site, RedirectionIds.Api + path, user, cancellationToken: Ct));

    private static async Task<T> WriteAsync<T>(TestSite site, ClaimsPrincipal user, string method, string path, object body) =>
        Read<T>(await ApiClient.SendAsync(site, method, RedirectionIds.Api + path, body, user, cancellationToken: Ct));

    private static T Read<T>(TestResponse response)
    {
        Assert.InRange(response.StatusCode, 200, 299);
        return JsonSerializer.Deserialize<T>(response.Body, JsonSerializerOptions.Web)!;
    }

    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;

    private static JsonElement AssertProblem(TestResponse response, int status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.StartsWith("application/problem+json", response.Headers.ContentType.ToString(), StringComparison.Ordinal);
        var problem = ApiClient.Json(response);
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("code").GetString()));
        var traceId = problem.GetProperty("traceId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(traceId));
        Assert.Equal(traceId, Assert.Single(response.Headers["X-Request-ID"]));
        return problem;
    }

    private static async Task<TestResponse> AssertRedirectAsync(TestSite site, string path, string target, ClaimsPrincipal? user = null, IReadOnlyDictionary<string, string>? headers = null, int code = 301)
    {
        var response = await ApiClient.GetAsync(site, path, user, headers, Ct);
        Assert.Equal(code, response.StatusCode);
        Assert.Equal(target, response.Headers.Location.ToString());
        return response;
    }

    /// <summary>外部服务器只创建本次专用库，关闭时只删除该库，不启动或删除共享容器。</summary>
    private sealed class SceneDatabase(IDatabaseProvider provider, string? connectionString, Func<ValueTask>? cleanup = null) : IAsyncDisposable
    {
        public IDatabaseProvider Provider { get; } = provider;
        public string? ConnectionString { get; } = connectionString;

        public static async Task<SceneDatabase> CreateAsync(string provider, CancellationToken cancellationToken)
        {
            var database = "np_redirection_" + Guid.NewGuid().ToString("N");
            if (provider == "mysql")
            {
                var external = Environment.GetEnvironmentVariable("NETPRESS_TEST_MYSQL");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(external), "设 NETPRESS_TEST_MYSQL 才运行 MySQL 重定向场景");
                var builder = new MySqlConnectionStringBuilder(external!) { Database = "", Pooling = false };
                var admin = builder.ConnectionString;
                await ExecuteMySqlAsync(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", cancellationToken);
                builder.Database = database;
                return new SceneDatabase(new MySqlDatabaseProvider(), builder.ConnectionString, () => ExecuteMySqlAsync(admin, $"DROP DATABASE IF EXISTS `{database}`", CancellationToken.None));
            }
            if (provider == "postgres")
            {
                var external = Environment.GetEnvironmentVariable("NETPRESS_TEST_POSTGRES");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(external), "设 NETPRESS_TEST_POSTGRES 才运行 PostgreSQL 重定向场景");
                var builder = new NpgsqlConnectionStringBuilder(external!) { Pooling = false };
                if (string.IsNullOrWhiteSpace(builder.Database))
                    builder.Database = "postgres";
                var admin = builder.ConnectionString;
                await ExecutePostgresAsync(admin, $"CREATE DATABASE \"{database}\"", cancellationToken);
                builder.Database = database;
                return new SceneDatabase(new PostgreSqlDatabaseProvider(), builder.ConnectionString, () => ExecutePostgresAsync(admin, $"DROP DATABASE IF EXISTS \"{database}\"", CancellationToken.None));
            }
            Assert.Equal("sqlite", provider);
            return new SceneDatabase(new SqliteDatabaseProvider(), null);
        }

        public ValueTask DisposeAsync() => cleanup is null ? ValueTask.CompletedTask : cleanup();

        private static async ValueTask ExecuteMySqlAsync(string connectionString, string sql, CancellationToken cancellationToken)
        {
            await using var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private static async ValueTask ExecutePostgresAsync(string connectionString, string sql, CancellationToken cancellationToken)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}

/// <summary>补齐内存请求的连接 IP，并经公开契约注册条件及仅日志角色；生产匹配与授权仍由真实服务执行。</summary>
public sealed class RedirectionScenePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Takeover(RequestHooks.Starting, static (http, _) =>
        {
            if (IPAddress.TryParse(http.Request.Headers["X-Test-Remote-IP"].ToString(), out var address))
                http.Connection.RemoteIpAddress = address;
            return ValueTask.FromResult(NetPress.Hooks.Takeover.Unhandled<IResult>());
        }, priority: -10000, id: "connection-metadata");
        shell.Hooks.FilterAsync(RedirectionHooks.Condition.For("campaign"), static (_, condition, _) =>
            ValueTask.FromResult(condition.Http.Request.Headers["X-Campaign"].ToString() == condition.Value), id: "campaign-condition");
        shell.Hooks.Filter(AuthHooks.UserCapabilities, static (capabilities, user) =>
        {
            if (user.Identity?.Name == "subscriber")
                capabilities.Add(RedirectionIds.Logs);
            return capabilities;
        }, id: "logs-only-subscriber");
    }
}
