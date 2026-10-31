using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>站点语言（42 第 6 周）：一个站点先中文后英文——切换站点语言之后，后台整页与前台核心模板都换成英文，`&lt;html lang&gt;` 跟着变。</summary>
public sealed class LocalizationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 切换站点语言后后台与前台核心模板整页换语言()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 缺省中文：源语言，原文直接出 ——
        var dashboard = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, dashboard.StatusCode);
        Assert.Contains("<html lang=\"zh-CN\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("仪表盘", dashboard.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Dashboard", dashboard.Body, StringComparison.Ordinal);
        // 客户端翻译表：源语言时是空表
        Assert.Contains("<script type=\"application/json\" id=\"np-i18n\" nonce=\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("{\"locale\":\"zh-CN\",\"messages\":{}}", dashboard.Body, StringComparison.Ordinal);

        var lost = await site.GetAsync("/account/lost-password", null, Ct);
        Assert.Equal(StatusCodes.Status200OK, lost.StatusCode);
        Assert.Contains("找回密码", lost.Body, StringComparison.Ordinal);

        // —— 切换站点语言（与站点设置页保存走同一条路：存站点行、刷新快照，不重建 Shell）——
        await SetLocaleAsync(site, "en-US");

        var english = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, english.StatusCode);
        Assert.Contains("<html lang=\"en-US\"", english.Body, StringComparison.Ordinal);
        Assert.Contains("Dashboard", english.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("仪表盘", english.Body, StringComparison.Ordinal);
        Assert.Contains("{\"locale\":\"en-US\",\"messages\":{", english.Body, StringComparison.Ordinal);

        // 前台核心模板：主题翻译表里没有的词落到核心翻译表；主题自己有的（Aurora 的 en.json）仍以主题为准
        var lostEnglish = await site.GetAsync("/account/lost-password", null, Ct);
        Assert.Equal(StatusCodes.Status200OK, lostEnglish.StatusCode);
        Assert.Contains("<html lang=\"en-US\"", lostEnglish.Body, StringComparison.Ordinal);
        Assert.Contains("Lost Password", lostEnglish.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("找回密码", lostEnglish.Body, StringComparison.Ordinal);
        // 「登录」：测试站点装了 Aurora 时是主题表的 Sign in，只有核心兜底模板时是核心表的 Log In；两种都不是中文
        Assert.Matches(">(Sign in|Log In)<", lostEnglish.Body);
        Assert.DoesNotContain(">登录<", lostEnglish.Body, StringComparison.Ordinal);

        // —— 切回中文：下一请求即生效 ——
        await SetLocaleAsync(site, "zh-CN");
        var back = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Contains("仪表盘", back.Body, StringComparison.Ordinal);
    }

    private static async Task SetLocaleAsync(AdminSite site, string locale)
    {
        var store = site.Site.Services.GetRequiredService<SiteStore>();
        var current = await store.LoadAsync(Ct) ?? throw new InvalidOperationException("站点还没装好。"); // i18n: ignore
        await store.SaveAsync(current.Name, current.PrimaryUrl, locale, current.TimeZone, current.Description, Ct);
        site.Site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
    }
}
