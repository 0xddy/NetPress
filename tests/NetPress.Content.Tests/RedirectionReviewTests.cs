using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Plugins.Redirection;
using NetPress.Plugins.Redirection.Data;

namespace NetPress.Contents.Tests;

public sealed partial class RedirectionScenariosTests
{
    [Theory]
    [InlineData("sqlite")]
    [InlineData("mysql")]
    [InlineData("postgres")]
    public async Task 旧数据升级后筛选下钻导出与条件建规则保持相同范围(string database)
    {
        await using var databaseScope = await SceneDatabase.CreateAsync(database, Ct);
        await using var factory = new SiteFactory(databaseScope.Provider, databaseScope.ConnectionString);
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), Redirection, typeof(RedirectionScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var group = await GroupAsync(site, users.Admin, "复核规则");
        var apache = await GroupAsync(site, users.Admin, "服务器导出", module: 2);
        var ordinary = await RuleAsync(site, users.Admin, group.Id, "/review-rule", "/destination");
        var conditional = await RuleAsync(site, users.Admin, group.Id, "^/review-regex/[0-9]+$", "", rule =>
        {
            rule.Regex = true;
            rule.Match = "agent";
            rule.Condition.Value = "Condition browser";
            rule.Action = "error";
            rule.Code = 403;
        });

        // 回到旧表结构再迁移，验证既有 JSON 规则被回填为可筛选字段，内容与版本不变。
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RedirectionDbContext>();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261118000000_Initial", Ct);
            await migrator.MigrateAsync(cancellationToken: Ct);
            Assert.Contains("20261118050000_QueryDetails", await db.Database.GetAppliedMigrationsAsync(Ct));
        }
        const string filters = "regex=true&match=agent&action=error&code=403&lastAccess=never";
        Assert.Equal(conditional.Id, Assert.Single((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?" + filters)).Items).Id);
        Assert.Equal(apache.Id, Assert.Single((await GetAsync<TablePage<RedirectGroup>>(site, users.Admin, "/groups?module=2")).Items).Id);
        var filterQuery = new TableQuery { Regex = true, Match = "agent", Action = "error", Code = 403, LastAccess = "never" };
        var exported = await WriteAsync<ExportFile>(site, users.Admin, "POST", "/export/preview", new ExportRequest { Query = filterQuery });
        using (var document = JsonDocument.Parse(exported.Content))
            Assert.Single(document.RootElement.GetProperty("redirects").EnumerateArray());
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/rules/bulk", new BulkRequest { Action = "disable", AllMatching = true, Query = filterQuery });
        Assert.False((await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{conditional.Id}")).Enabled);
        Assert.True((await GetAsync<RedirectRule>(site, users.Admin, $"/rules/{ordinary.Id}")).Enabled);

        await AssertRedirectAsync(site, ordinary.Url, ordinary.Target);
        Assert.DoesNotContain((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?lastAccess=month")).Items, item => item.Id == ordinary.Id);
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(40));
        Assert.Contains((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?lastAccess=month")).Items, item => item.Id == ordinary.Id);
        Assert.DoesNotContain((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?lastAccess=year")).Items, item => item.Id == ordinary.Id);

        var settings = await GetAsync<RedirectionSettings>(site, users.Admin, "/settings");
        settings.IpLogging = "full";
        settings.LogHeaders = false;
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        static IReadOnlyDictionary<string, string> Headers(string agent, string ip) => ApiClient.Headers(("User-Agent", agent), ("X-Test-Remote-IP", ip), ("Host", "review.example"));
        foreach (var suffix in new[] { "", "", "-child" })
            Assert.Equal(404, (await ApiClient.GetAsync(site, "/review-missing" + suffix, headers: Headers(suffix.Length == 0 ? "Review browser" : "Review browser extra", suffix.Length == 0 ? "203.0.113.5" : "203.0.113.50"), cancellationToken: Ct)).StatusCode);
        var exact = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?searchBy=url&search=%2Freview-missing&searchExact=true");
        Assert.Equal(2, exact.Total);
        Assert.All(exact.Items, static log => { Assert.Equal("http://review.example", log.Domain); Assert.False(log.IpAnonymized); });
        Assert.Equal(2, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?searchBy=agent&search=Review%20browser&searchExact=true&method=GET")).Total);
        Assert.Empty((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?searchBy=url&search=%2Freview-missing&searchExact=true&method=POST")).Items);
        Assert.Equal(3, (await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?searchBy=domain&search=review.example")).Total);
        await ApiClient.GetAsync(site, "/review-empty-agent", headers: Headers("", "203.0.113.55"), cancellationToken: Ct);
        Assert.Equal("/review-empty-agent", Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?searchBy=agent&searchExact=true")).Items).Url);

        var grouped = await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=review-missing&groupBy=url");
        var selected = Assert.Single(grouped.Items, static log => log.Url == "/review-missing");
        var summary = await WriteAsync<ExportFile>(site, users.Admin, "POST", "/export/preview", new ExportRequest
        {
            Sections = ["errors_404"],
            Ids = [selected.Id],
            Query = new TableQuery { GroupBy = "url", Search = "review-missing" },
        });
        using (var document = JsonDocument.Parse(summary.Content))
        {
            var item = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("/review-missing", item.GetProperty("url").GetString());
            Assert.Equal(2, item.GetProperty("count").GetInt32());
        }
        var exportedLogs = await WriteAsync<ExportFile>(site, users.Admin, "POST", "/export/preview", new ExportRequest { Sections = ["errors_404"], Query = new TableQuery { Search = "review-missing" } });
        var transfer = new NetPress.Plugins.Redirection.Transfer.RedirectionTransfer();
        var parsed = transfer.Parse(new ImportRequest { Content = exportedLogs.Content });
        Assert.Equal(3, parsed.Errors404.Count);
        Assert.All(parsed.Errors404, static log => Assert.Equal("http://review.example", log.Domain));
        Assert.All(parsed.Errors404, static log => Assert.False(log.IpAnonymized));

        var ipGroup = Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?groupBy=ip&searchBy=ip&search=203.0.113.5&searchExact=true")).Items);
        var block = new BulkRequest { Action = "block", Ids = [ipGroup.Id], GroupId = group.Id, Query = new TableQuery { GroupBy = "ip" } };
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/logs/404/bulk", block, users.Subscriber, cancellationToken: Ct), 403);
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/404/bulk", block);
        Assert.Equal(403, (await ApiClient.GetAsync(site, "/review-blocked", headers: Headers("Other browser", "203.0.113.5"), cancellationToken: Ct)).StatusCode);
        Assert.Equal(404, (await ApiClient.GetAsync(site, "/review-not-blocked", headers: Headers("Other browser", "203.0.113.50"), cancellationToken: Ct)).StatusCode);
        var agentGroup = Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?groupBy=agent&searchBy=agent&search=Review%20browser&searchExact=true")).Items);
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/404/bulk", new BulkRequest { Action = "redirect", Ids = [agentGroup.Id], GroupId = group.Id, Target = "/agent-target", Query = new TableQuery { GroupBy = "agent" } });
        await AssertRedirectAsync(site, "/review-agent", "/agent-target", headers: Headers("Review browser", "203.0.113.50"));
        Assert.Equal(404, (await ApiClient.GetAsync(site, "/review-agent-other", headers: Headers("Review browser extra", "203.0.113.50"), cancellationToken: Ct)).StatusCode);

        settings.IpLogging = "anonymize";
        settings = await WriteAsync<RedirectionSettings>(site, users.Admin, "PUT", "/settings", settings);
        await ApiClient.GetAsync(site, "/review-anonymized", headers: Headers("Other browser", "203.0.114.25"), cancellationToken: Ct);
        var masked = Assert.Single((await GetAsync<TablePage<RedirectLog>>(site, users.Admin, "/logs/404?search=%2Freview-anonymized&searchExact=true")).Items);
        Assert.True(masked.IpAnonymized);
        _ = await WriteAsync<JsonElement>(site, users.Admin, "POST", "/logs/404/bulk", new BulkRequest { Action = "block", Ids = [masked.Id], GroupId = group.Id, Query = new TableQuery { GroupBy = "ip" } });
        Assert.Equal(403, (await ApiClient.GetAsync(site, "/review-network", headers: Headers("Other browser", "203.0.114.99"), cancellationToken: Ct)).StatusCode);
        Assert.Equal(404, (await ApiClient.GetAsync(site, "/review-other-network", headers: Headers("Other browser", "203.0.115.99"), cancellationToken: Ct)).StatusCode);
        Assert.Contains((await GetAsync<TablePage<RedirectRule>>(site, users.Admin, "/rules?match=ip&action=error")).Items, static rule => rule.Condition.Value == "203.0.114.0/24");
        AssertProblem(await ApiClient.SendAsync(site, "POST", RedirectionIds.Api + "/import/preview", new ImportRequest { Content = "{\"unrelated\":true}" }, users.Admin, cancellationToken: Ct), 400);
        Assert.Equal(0, (await WriteAsync<ImportReport>(site, users.Admin, "POST", "/import/preview", new ImportRequest { Content = "{\"redirects\":[]}" })).Created);
    }
}
