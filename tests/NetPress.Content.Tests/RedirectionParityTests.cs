using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Plugins.Redirection;
using NetPress.Plugins.Redirection.Data;

namespace NetPress.Contents.Tests;

public sealed partial class RedirectionScenariosTests
{
    [Fact]
    public async Task 原版规则输入不会扩大域名范围且替换和缺失条件保持方向()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "兼容规则");
        var external = await RuleAsync(site, users.Admin, group.Id, "https://legacy.example/specific?x=1", "/destination");
        var local = await RuleAsync(site, users.Admin, group.Id, "http://localhost/local-absolute", "/local-destination");
        Assert.Equal("url", local.Match);
        await AssertRedirectAsync(site, "/local-absolute", "/local-destination");
        Assert.Equal("server", external.Match);
        Assert.Equal("legacy.example", external.Condition.Value);
        Assert.Equal(404, (await site.SendAsync("/specific?x=1", Ct)).StatusCode);
        await AssertRedirectAsync(site, "/specific?x=1", "/destination", headers: ApiClient.Headers(("Host", "legacy.example")));
        await RuleAsync(site, users.Admin, group.Id, "/order?a=1&b=2", "/ordered", rule => rule.Query = "exactorder");
        await AssertRedirectAsync(site, "/order?a=1&b=2", "/ordered");
        Assert.Equal(404, (await site.SendAsync("/order?b=2&a=1", Ct)).StatusCode);
        await RuleAsync(site, users.Admin, group.Id, "/old", "/new", rule => rule.Regex = true);
        await AssertRedirectAsync(site, "/old/tail/old", "/new/tail/new");
        await RuleAsync(site, users.Admin, group.Id, "^/capture/(.*)$", "/${1}/${123}/${999999999999999999999}/$123", rule => rule.Regex = true);
        await AssertRedirectAsync(site, "/capture/hello", "/hello/$%7B123%7D/$%7B999999999999999999999%7D/3");
        await RuleAsync(site, users.Admin, group.Id, "^/%61\\?q=a b$", "/decoded", rule => rule.Regex = true);
        await AssertRedirectAsync(site, "/a?q=a%20b", "/decoded");
        var incompatible = await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/rules", new RedirectRule
        {
            GroupId = group.Id,
            Url = "^/(?<slug>[a-z]+)/(\\d+)$",
            Target = "/$1/$2",
            Regex = true,
        }, users.Admin, cancellationToken: Ct);
        AssertProblem(incompatible, 400);
        foreach (var match in new[] { "cookie", "header" })
        {
            await RuleAsync(site, users.Admin, group.Id, "/missing-" + match, "/present", rule =>
            {
                rule.Match = match;
                rule.Condition.Name = "Probe-Empty";
                rule.Condition.Regex = true;
                rule.Condition.Value = "^$";
                rule.UnmatchedTarget = "/absent";
            });
            await AssertRedirectAsync(site, "/missing-" + match, "/absent");
        }
        await AssertRedirectAsync(site, "/missing-cookie", "/present", headers: ApiClient.Headers(("Cookie", "Probe-Empty=")));
        await AssertRedirectAsync(site, "/missing-header", "/present", headers: ApiClient.Headers(("Probe-Empty", "")));
        await RuleAsync(site, users.Admin, group.Id, "/phase-order", "/404-first", rule => { rule.Match = "page"; rule.Position = 0; });
        var regular = await RuleAsync(site, users.Admin, group.Id, "/phase-order", "/ordinary", rule => { rule.Position = 10; rule.Code = 307; });
        var temporary = await AssertRedirectAsync(site, "/phase-order", "/ordinary", code: 307);
        Assert.Contains("no-store", temporary.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        var check = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/check", new CheckRequest { Url = regular.Url, ExpectedCode = 307, ExpectedTarget = "/ordinary", ExpectedRuleId = regular.Id });
        Assert.True(check.GetProperty("expectedMatch").GetBoolean());
        var mismatch = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/check", new CheckRequest { Url = regular.Url, ExpectedCode = 301 });
        Assert.False(mismatch.GetProperty("expectedMatch").GetBoolean());
        for (var index = 0; index < 8; index++)
            await RuleAsync(site, users.Admin, group.Id, $"/eight-loop-{index}", $"/eight-loop-{(index + 1) % 8}");
        var loop = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/check", new CheckRequest { Url = "/eight-loop-0" });
        Assert.True(loop.GetProperty("loop").GetBoolean());
        Assert.False(loop.GetProperty("truncated").GetBoolean());
        await RuleAsync(site, users.Admin, group.Id, "/visible-error", "", rule => { rule.Action = "error"; rule.Code = 410; });
        var error = await site.SendAsync("/visible-error", Ct);
        Assert.Equal(410, error.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(error.Body));
    }

    [Fact]
    public async Task 迁移只接管有效旧链接且删除监测等待管理员编辑()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "迁移监测");
        Content article;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            article = (await contents.SaveAsync(new ContentDraft("post") { Slug = "parity-article", Title = "迁移文章", Status = ContentStatus.Published, PublishedAt = new DateTimeOffset(2001, 2, 3, 12, 0, 0, TimeSpan.Zero) }, Ct)).Content!;
            _ = await contents.SaveAsync(new ContentDraft("page") { Slug = article.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Title = "保留现有页面", Status = ContentStatus.Published }, Ct);
        }
        var numeric = await RuleAsync(site, users.Admin, group.Id, "/numeric-target", article.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await AssertRedirectAsync(site, numeric.Url, "/parity-article");
        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.MonitorTypes = ["post"];
        settings.MonitorGroupId = group.Id;
        settings.MonitorTrash = true;
        settings.Site.OldPermalinks = ["/%post_id%/", "/%year%/%monthnum%/%day%/%postname%/"];
        settings.Site.Headers = [new SiteHeader { Name = "X-Parity", Value = "redirect", Location = "redirect" }, new SiteHeader { Name = "X-Parity", Value = "all", Location = "all" }];
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var currentPage = await site.SendAsync("/" + article.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Ct);
        Assert.Equal(200, currentPage.StatusCode);
        Assert.Contains("保留现有页面", currentPage.Body, StringComparison.Ordinal);
        var old = await AssertRedirectAsync(site, "/2001/02/03/parity-article/", "/parity-article");
        Assert.Equal("redirect", old.Headers["X-Parity"].ToString());
        Assert.Equal("NetPress Redirection", old.Headers["X-Redirect-By"].ToString());
        // 宿主仍可猜测末段slug；错误日期不能被本插件冒认为匹配旧结构。
        var wrongDate = await site.SendAsync("/1900/01/01/parity-article/", Ct);
        Assert.Empty(wrongDate.Headers["X-Redirect-By"].ToString());
        await using (var scope = site.CreateScope())
            _ = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(article.ToDraft() with { Status = ContentStatus.Trashed }, Ct);
        var draft = Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?searchBy=url&search=%2Fparity-article&searchExact=true")).Items);
        Assert.False(draft.Enabled);
        Assert.Equal("url", draft.Action);
        Assert.Equal(301, draft.Code);
        Assert.Equal("/", draft.Target);
        Assert.Equal(404, (await site.SendAsync("/parity-article", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mysql")]
    [InlineData("postgres")]
    public async Task 部分迁移和完整404表单在多库保留配置且清理权限独立(string database)
    {
        await using var databaseScope = await SceneDatabase.CreateAsync(database, Ct);
        await using var factory = new SiteFactory(databaseScope.Provider, databaseScope.ConnectionString);
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection, typeof(RedirectionScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "配置保留");
        var other = await GroupAsync(site, users.Admin, "第二分组");
        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.Site.Aliases = ["retained.example"];
        settings.AssociatedPath = "feed";
        settings.AssociatedRedirects = true;
        settings.IpSources = ["CF-Connecting-IP", "X-Forwarded-For", "REMOTE_ADDR"];
        settings.TrustedProxies = ["203.0.113.0/24"];
        settings.IpLogging = "full";
        _ = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        var partial = new ImportRequest { Sections = ["settings"], Content = "{\"settings\":{\"expire_redirect\":30,\"flag_regex\":true}}" };
        _ = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", partial);
        settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        Assert.Equal(30, settings.RedirectLogDays);
        Assert.True(settings.DefaultRegex);
        Assert.Equal(["retained.example"], settings.Site.Aliases);
        Assert.Equal("feed", settings.AssociatedPath);
        Assert.Equal(["CF-Connecting-IP", "X-Forwarded-For", "REMOTE_ADDR"], settings.IpSources);
        foreach (var module in new[] { 1, 2 })
        {
            var collision = new ImportRequest
            {
                Sections = ["groups", "settings"],
                Content = $$$"""{"groups":[{"id":{{{settings.MonitorGroupId}}},"name":"Imported {{{module}}}","module_id":{{{module}}}}],"settings":{"expire_redirect":30}}""",
            };
            Assert.Equal(1, (await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import/preview", collision)).GroupsCreated);
            _ = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", collision);
            Assert.Equal(settings.MonitorGroupId, (await GetAsync<RedirectionSettings>(site, users.Admin, "/settings")).MonitorGroupId);
        }
        var original = await RuleAsync(site, users.Admin, group.Id, "/duplicate-parity", "/before");
        var request = new ImportRequest { Format = "csv", Sections = ["redirects"], GroupId = other.Id, Content = "source,target\n/duplicate-parity,/after", Duplicates = "update" };
        var preview = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import/preview", request);
        Assert.Equal(1, preview.Updated);
        Assert.Equal(original.Id, Assert.Single(preview.Items).Id);
        request.DuplicateMatch = "definition";
        Assert.Equal(1, (await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import/preview", request)).Created);
        request.DuplicateMatch = "source";
        _ = await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import", request);
        Assert.Equal(other.Id, (await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{original.Id}")).GroupId);
        await AssertRedirectAsync(site, original.Url, "/after", headers: ApiClient.Headers(("X-Test-Remote-IP", "203.0.113.5"), ("X-Forwarded-For", "198.51.100.4")));
        Assert.Equal("198.51.100.4", Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, $"/logs/redirect?ruleId={original.Id}")).Items).Ip);
        Assert.Equal(404, (await site.SendAsync("/parity-404", Ct)).StatusCode);
        var missing = Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=parity-404")).Items);
        var denied = await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/logs/404/bulk", new BulkRequest { Action = "delete", Ids = [missing.Id] }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(403, denied.StatusCode);
        var create = new BulkRequest { Action = "redirect", Ids = [missing.Id], DeleteLogs = true, Rule = new RedirectRule { Url = "/parity-edited-source", Target = "", GroupId = group.Id, Code = 308, Title = "完整404编辑" } };
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/logs/404/bulk", create, users.Admin, cancellationToken: Ct), 400);
        Assert.Equal(1, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=parity-404")).Total);
        create.Rule.Target = "/after";
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/404/bulk", create);
        Assert.Equal(0, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=parity-404")).Total);
        await AssertRedirectAsync(site, "/parity-edited-source", "/after", code: 308);
        var token = "manual-private-rss-token";
        _ = await WriteAsync<JsonElement>(site, users.Admin, "PUT", "/rss-link", new RssTokenRequest { Token = token });
        var feed = await site.SendAsync(RedirectionIds.Api + "/rss?token=" + token, Ct);
        Assert.Equal(200, feed.StatusCode);
        Assert.Contains("redirection:rule:", feed.Body, StringComparison.Ordinal);
        var eventFeed = await site.SendAsync(RedirectionIds.Api + "/rss?token=" + token + "&kind=redirect", Ct);
        Assert.Contains("redirection:log:", eventFeed.Body, StringComparison.Ordinal);
        var backup = await WriteAsync<ExportFile>(site, users.Admin, "POST", "/export/preview", new ExportRequest { Sections = ["settings"] });
        Assert.DoesNotContain(token, backup.Content, StringComparison.Ordinal);
        // 配置 JSON 损坏和配置行丢失都必须报告故障，不自动修复数据。
        await using (var scope = site.CreateScope())
            await scope.ServiceProvider.GetRequiredService<RedirectionDbContext>().Configuration.ExecuteUpdateAsync(update => update.SetProperty(row => row.Value, "[]"), Ct);
        var malformed = await GetAsync<JsonElement>(site, users.Admin, "/diagnostics");
        Assert.False(malformed.GetProperty("healthy").GetBoolean());
        Assert.True(malformed.GetProperty("database").GetProperty("unavailable").GetBoolean());
        await using (var scope = site.CreateScope())
            await scope.ServiceProvider.GetRequiredService<RedirectionDbContext>().Configuration.ExecuteDeleteAsync(Ct);
        var broken = await GetAsync<JsonElement>(site, users.Admin, "/diagnostics");
        Assert.False(broken.GetProperty("healthy").GetBoolean());
        Assert.True(broken.GetProperty("database").GetProperty("unavailable").GetBoolean());
    }
}
