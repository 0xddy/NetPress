using Microsoft.AspNetCore.Http;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Samples.Events;

namespace NetPress.Admin.Tests;

/// <summary>
/// 示例插件 Events 的 JS 应用页「日历」（19「JS 应用页」）：<c>shell.Admin.Pages.Module</c> 登记地址、标题、模块与样式表，
/// 后台在那个地址只出外壳与一个挂载点，模块与样式表的地址映射到 <c>/_plugins/{id}/{version}/…</c>；
/// 菜单里多出「日历」这一项；没有活动编辑能力的用户整页 403。
/// </summary>
public sealed class EventsCalendarTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Events 在当前 Shell 里的版本（合成清单给的那一个，不写死）。</summary>
    private static string EventsVersion => TypePluginSource.Describe(typeof(EventsPlugin)).Version.ToNormalizedString();

    [Fact]
    public async Task 日历页出挂载点与菜单项()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], Ct);
        var page = await site.GetAsync(EventsPlugin.CalendarUrl, site.Admin, Ct);

        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">日历</h1>", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-mount=\"module\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-module=\"/_plugins/netpress.samples.events/{EventsVersion}/admin/calendar.js\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-style=\"/_plugins/netpress.samples.events/{EventsVersion}/admin/calendar.css\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-enhance-nav=\"false\"", page.Body, StringComparison.Ordinal);

        // ctx 里带着登记它的插件：模块按它拼出自己的端点地址
        Assert.Contains("\"pluginId\":\"netpress.samples.events\"", page.Body, StringComparison.Ordinal);

        // 菜单：「活动」下多出「日历」，指向这一页（原有的子项还在）
        Assert.Contains($"href=\"{EventsPlugin.CalendarUrl}\"", page.Body, StringComparison.Ordinal);
        Assert.Contains(">日历</", page.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/content/event\"", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有活动编辑能力时整页403()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], Ct);

        // 作者角色默认拿到自定义类型的编辑能力，所以这里用订阅者（只能看自己的账户）
        var page = await site.GetAsync(EventsPlugin.CalendarUrl, site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.DoesNotContain("data-np-mount=\"module\"", page.Body, StringComparison.Ordinal);

        // 作者有 content:event:edit，照旧能打开
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync(EventsPlugin.CalendarUrl, site.Author, Ct)).StatusCode);
    }
}
