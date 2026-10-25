using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Samples.Events;

namespace NetPress.Admin.Tests;

/// <summary>示例插件只在 <c>Configure</c> 里登记列表声明（不写 Razor），内容列表页就多出字段列、「更多筛选」里的开关与按字段排序。</summary>
public sealed class EventsListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件登记的列与筛选出现在内容列表页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], Ct);
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var (title, startsAt) in new[] { ("将来的活动", "2027-01-01T08:00:00+08:00"), ("过去的活动", "2020-01-01T08:00:00+08:00") })
            {
                var result = await contents.SaveAsync(
                    new ContentDraft(EventsPlugin.EventType)
                    {
                        Title = title,
                        Status = ContentStatus.Published,
                        Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                        {
                            [EventsPlugin.StartsAtField] = JsonSerializer.SerializeToElement(startsAt),
                            ["capacity"] = JsonSerializer.SerializeToElement(30),
                        },
                    },
                    Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
            }
        }

        // 表头有登记的两列；名额列的值进了单元格；「更多筛选」里有登记的开关
        var page = await site.GetAsync("/admin/content/event", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Matches(@"<th[^>]*>\s*(<a[^>]*>)?\s*(<span>)?开始时间", html);
        Assert.Matches(@"<th[^>]*np-col-num[^>]*>\s*名额", html);
        Assert.Matches(@"<td[^>]*np-col-num[^>]*>\s*30\s*</td>", html);
        Assert.Contains("<option value=\"upcoming\"", html, StringComparison.Ordinal);
        Assert.Contains("更多筛选", html, StringComparison.Ordinal);

        // 开始时间列可排序：表头是链接，指向 order=field:starts_at
        Assert.Contains("order=field%3Astarts_at", html, StringComparison.Ordinal);

        // 筛选生效：只剩将来那条，筛选芯片写出「筛选：未开始」
        var filtered = await site.GetAsync("/admin/content/event?filter=upcoming", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, filtered.StatusCode);
        Assert.Contains("将来的活动", filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("过去的活动", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("np-chip__key\">筛选</span>未开始", filtered.Body, StringComparison.Ordinal);

        // 按字段排序不报错
        var sorted = await site.GetAsync("/admin/content/event?order=field:starts_at", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, sorted.StatusCode);
        Assert.Contains("将来的活动", sorted.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 插件声明的设置页出现在菜单里并能保存()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], Ct);
        var page = await site.GetAsync("/admin/settings/" + EventsPlugin.SettingsKey, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("新建活动时的默认值。", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.defaultCapacity\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.organizer\"", page.Body, StringComparison.Ordinal);

        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);
        Assert.Contains("href=\"/admin/settings/" + EventsPlugin.SettingsKey + "\"", dashboard.Body, StringComparison.Ordinal);

        // REST 同样认得它
        Assert.Contains("\"defaultCapacity\"", (await site.GetAsync("/api/v1/settings/" + EventsPlugin.SettingsKey, site.Admin, Ct)).Body, StringComparison.Ordinal);
    }
}
