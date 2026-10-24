using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>诊断页（35 P25）：运行时（版本 / 步骤 / 插件顺序）、钩子表（登记的处理器与筛选）、注册表、加载器、
/// 插件健康（被熔断暂停的插件与「恢复」）、运行选项；没有 <c>site:diagnostics</c> 的人打不开。</summary>
public sealed partial class DiagnosticsTests
{
    private const string Path = "/admin/diagnostics";
    private const string AcmeId = "netpress.tests.acme-plugin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 运行时分组看到版本步骤与插件顺序()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;

        // 左栏六个分组都在，运行时是当前项
        foreach (var label in new[] { "运行时", "钩子", "注册表", "加载器", "插件", "选项" })
        {
            Assert.Contains(label, html, StringComparison.Ordinal);
        }

        Assert.Contains("当前运行时", html, StringComparison.Ordinal);
        Assert.Contains("描述版本", html, StringComparison.Ordinal);
        Assert.Contains("各步耗时", html, StringComparison.Ordinal);
        foreach (var step in new[] { "Resolve", "Load", "ConfigureServices", "Configure", "Theme", "Freeze", "Migrate", "Ready" })
        {
            Assert.Contains($"<span class=\"np-meter__label\">{step}</span>", html, StringComparison.Ordinal);
        }

        Assert.Contains("插件加载顺序", html, StringComparison.Ordinal);
        Assert.Contains("netpress.posts@", html, StringComparison.Ordinal);
        Assert.Contains("netpress.audit@", html, StringComparison.Ordinal);
        // 正常构建：没有安全模式横幅，没有告警卡
        Assert.DoesNotContain("安全模式中", html, StringComparison.Ordinal);

        // 注册表分组：按插件分组，核心注册表归 netpress
        var registries = await site.GetAsync(Path + "?tab=registries", site.Admin, Ct);
        Assert.Contains("注册表类型", registries.Body, StringComparison.Ordinal);
        Assert.Contains(">netpress<span class=\"np-count\"", registries.Body, StringComparison.Ordinal);
        Assert.Contains("NetPress.Blocks.IBlockRegistry", registries.Body, StringComparison.Ordinal);

        // 加载器分组：都是类型插件，没有动态加载也没有卸载过
        var loader = await site.GetAsync(Path + "?tab=loader", site.Admin, Ct);
        Assert.Contains("没有从开发目录动态加载的插件", loader.Body, StringComparison.Ordinal);
        Assert.Contains("还没有卸载过", loader.Body, StringComparison.Ordinal);

        // 选项分组：只读，默认可运行期装卸、自动暂停开启
        var options = await site.GetAsync(Path + "?tab=options", site.Admin, Ct);
        Assert.Contains("运行选项", options.Body, StringComparison.Ordinal);
        Assert.Contains("部署模式", options.Body, StringComparison.Ordinal);
        Assert.Contains("可运行期装卸", options.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 注册表分组列出区块注册表里的区块()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var page = await site.GetAsync(Path + "?tab=registries", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;

        // 区块注册表本身在按插件分组的列表里（核心开放的）
        Assert.Contains("NetPress.Blocks.IBlockRegistry", html, StringComparison.Ordinal);
        // 区块卡：插件登记的那一个，显示名 + 区块名 + 登记它的插件
        Assert.Contains("活动卡片", html, StringComparison.Ordinal);
        Assert.Contains("acme/event-card", html, StringComparison.Ordinal);
        Assert.Contains($"<td class=\"np-mono np-soft\">{AcmeId}</td>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 钩子分组列出登记的处理器并支持筛选()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        var page = await site.GetAsync(Path + "?tab=hooks", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;

        // 统计默认开启（35 D·P25）
        Assert.Contains("统计从运行时重建那一刻起累计", html, StringComparison.Ordinal);
        // 审计模块订阅的处理器都在：完整 ID、钩子名、种类
        Assert.Contains("netpress.audit.content-saved", html, StringComparison.Ordinal);
        Assert.Contains(">content.saved<", html, StringComparison.Ordinal);
        Assert.Contains("共 ", html, StringComparison.Ordinal);

        // 按钩子筛选：只剩 content.saved 那一行，别的钩子名的表格行不出现（下拉选项里两个钩子名都还在，不受影响）
        var byHook = await site.GetAsync(Path + "?tab=hooks&hook=content.saved", site.Admin, Ct);
        Assert.Contains("<td class=\"np-mono\">content.saved</td>", byHook.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<td class=\"np-mono\">user.saved</td>", byHook.Body, StringComparison.Ordinal);

        // 按插件筛选
        var byPlugin = await site.GetAsync(Path + "?tab=hooks&plugin=netpress.audit", site.Admin, Ct);
        Assert.Contains("netpress.audit.content-saved", byPlugin.Body, StringComparison.Ordinal);

        // 只看出错：新站点没有调用过，没有出错的处理器，筛完是空的
        var onlyErrors = await site.GetAsync(Path + "?tab=hooks&onlyErrors=1", site.Admin, Ct);
        Assert.Contains("没有匹配的处理器", onlyErrors.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 被熔断暂停的插件能在插件分组恢复()
    {
        // 熔断对内置模块是免疫的（35 D·P19），所以这里把 Acme 标成「已安装」来源，好让 Suspend 真正生效。
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), new TypePluginSource.Entry(typeof(AcmePlugin), Origin: PluginOrigin.Installed)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        // 还没被熔断：插件分组是「没有被暂停的插件」
        var before = await site.GetAsync(Path + "?tab=plugins", site.Admin, Ct);
        Assert.Contains("没有被暂停的插件", before.Body, StringComparison.Ordinal);

        var suspended = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"suspend:{AcmeId}"), ("reason", "诊断页测试熔断"), ("returnUrl", Path + "?tab=plugins"), ("__RequestVerificationToken", token)),
            site.Admin,
            headers,
            Ct);
        Assert.Equal(StatusCodes.Status302Found, suspended.StatusCode);

        var after = await site.GetAsync(Path + "?tab=plugins", site.Admin, Ct);
        var html = after.Body;
        Assert.Contains(AcmeId, html, StringComparison.Ordinal);
        Assert.Contains("诊断页测试熔断", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"resume:{AcmeId}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-long=", html, StringComparison.Ordinal);
        // 熔断后不在插件加载顺序里；左栏插件分组的计数徽标亮起
        Assert.DoesNotContain($"{AcmeId}@", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"np-count np-count--soft-alert\">1</span>", html, StringComparison.Ordinal);

        // 恢复：提交到插件动作端点的 resume
        var (token2, cookie2) = await CsrfAsync(site, site.Admin);
        var resumed = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"resume:{AcmeId}"), ("returnUrl", Path + "?tab=plugins"), ("__RequestVerificationToken", token2)),
            site.Admin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie2 },
            Ct);
        Assert.Equal(StatusCodes.Status302Found, resumed.StatusCode);

        var restored = await site.GetAsync(Path + "?tab=plugins", site.Admin, Ct);
        Assert.Contains("没有被暂停的插件", restored.Body, StringComparison.Ordinal);
        // 插件加载顺序链在「运行时」分组，恢复后应该又出现在里面
        var shellTab = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains($"{AcmeId}@", shellTab.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有诊断能力的人打不开诊断页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = await site.GetAsync(Path, site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, author.StatusCode);
        Assert.Contains("没有权限打开这一页", author.Body, StringComparison.Ordinal);

        var anonymous = await site.GetAsync(Path, null, Ct);
        Assert.Equal(StatusCodes.Status302Found, anonymous.StatusCode);
    }

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user)
    {
        var page = await site.GetAsync(Path + "?tab=plugins", user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
