using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Audit;
using NetPress.Contents;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>审计日志页（35 P26）：按天分组的表格、时间 / 用户 / 对象类型 / 动作筛选、详情展开、导出链接、能力。</summary>
public sealed class AuditLogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 列表按天分组_对象可点_导出带筛选()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        var postId = await SeedAsync(site);

        var response = await site.GetAsync("/admin/audit", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">审计日志</h1>", html, StringComparison.Ordinal);
        Assert.Contains("导出 CSV", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/api/v1/admin/audit.csv\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"np-table__group\"", html, StringComparison.Ordinal);
        Assert.Contains("今天 · ", html, StringComparison.Ordinal);

        // 列表范式：搜索框、上下两条分页、表头在 tfoot 重复、「显示选项」
        Assert.Contains("搜索记录", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-pager-bottom-current\"", html, StringComparison.Ordinal);
        Assert.Contains("<tfoot>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"list\" value=\"audit\"", html, StringComparison.Ordinal);

        // 工具条：时间范围 + 三个下拉
        Assert.Contains("id=\"np-audit-from\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-audit-to\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value>全部用户</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value>全部对象</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value>全部动作</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"content:post\">文章</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"create\">创建</option>", html, StringComparison.Ordinal);
        Assert.Contains(">系统</option>", html, StringComparison.Ordinal);

        // 行：动作标签、对象可点到编辑页、改动摘要
        Assert.Contains("创建", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/post/{postId.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains("审计样稿", html, StringComparison.Ordinal);
        Assert.Contains("改了：标题", html, StringComparison.Ordinal);
        // 建用户那几行是系统发起的
        Assert.Contains("<span class=\"np-who__name np-soft\">系统</span>", html, StringComparison.Ordinal);
        Assert.Contains("（admin）", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 筛选出芯片_详情可展开()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        await SeedAsync(site);

        var filtered = await site.GetAsync("/admin/audit?objectType=content:post&action=update", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, filtered.StatusCode);
        Assert.Contains("对象", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("更新", filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<option value=\"create\" selected", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"update\" selected", filtered.Body, StringComparison.Ordinal);

        // 详情：原生 details，里面是改动表（之前 / 之后）与原始 JSON
        Assert.Contains("<details class=\"pg-audit__details\">", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("<th>之前</th>", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("<del>审计样稿</del>", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("<ins>审计样稿 2</ins>", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("class=\"np-code pg-audit__json\"", filtered.Body, StringComparison.Ordinal);

        // 筛空：空态 + 清除筛选
        var empty = await site.GetAsync("/admin/audit?from=2000-01-01&to=2000-01-02", site.Admin, Ct);
        Assert.Contains("没有找到匹配的记录。", empty.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("审计样稿", empty.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有诊断能力的人打不开()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        foreach (var user in new[] { site.Author, site.Subscriber, site.Editor })
        {
            var response = await site.GetAsync("/admin/audit", user, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
            Assert.Contains("没有权限打开这一页", response.Body, StringComparison.Ordinal);
        }

        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync("/admin/audit", site.Admin, Ct)).StatusCode);
    }

    /// <summary>建一条内容再改标题：留下 create + update 两条记录（update 带前后值）。</summary>
    private static async Task<long> SeedAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var authorId = site.Admin.GetUserId();
        var created = await contents.SaveAsync(new ContentDraft("post") { Title = "审计样稿", AuthorId = authorId }, Ct);
        Assert.False(created.Vetoed, string.Join("；", created.Messages));
        var updated = await contents.SaveAsync(created.Content!.ToDraft() with { Title = "审计样稿 2" }, Ct);
        Assert.False(updated.Vetoed, string.Join("；", updated.Messages));
        Assert.True((await scope.ServiceProvider.GetRequiredService<IAuditLog>().QueryAsync(new AuditQuery(), Ct)).Total > 0);
        return created.Content!.Id;
    }
}
