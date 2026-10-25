using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>诊断页（照 WordPress site-health.php）：白色页头的总评与「状态 / 信息」标签；「状态」是按关键 / 推荐分组的检查项折叠列表
/// （被熔断暂停的插件在那里「恢复」）；「信息」是运行时、钩子（带筛选）、注册表、区块、加载器、插件、运行选项的分节表格；
/// 没有 <c>site:diagnostics</c> 的人打不开。</summary>
public sealed partial class DiagnosticsTests
{
    private const string Path = "/admin/diagnostics";
    private const string Debug = Path + "?tab=debug";
    private const string AcmeId = "netpress.tests.acme-plugin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 状态标签列出检查项与总评()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;

        // 页头：标题、圆环与总评、两个标签（状态是当前）
        Assert.Contains("<h1 class=\"np-h1\">站点健康</h1>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-health-ring\"", html, StringComparison.Ordinal);
        Assert.Matches("<a class=\"pg-health-tab is-active\" href=\"/admin/diagnostics\" aria-current=\"page\">状态</a>", html);
        Assert.Contains("href=\"/admin/diagnostics?tab=debug\">信息</a>", html, StringComparison.Ordinal);

        // 正常构建：运行时一项通过（在「通过测试」里），没有安全模式的关键问题
        Assert.Contains("<h2>站点健康状态</h2>", html, StringComparison.Ordinal);
        Assert.Contains("站点运行时构建正常", html, StringComparison.Ordinal);
        Assert.Contains("没有被自动暂停的插件", html, StringComparison.Ordinal);
        Assert.Contains("计划任务运行正常", html, StringComparison.Ordinal);
        // 邮件：测试站点配了投递目录，所以是通过项
        Assert.Contains("邮件通过 pickup 发送", html, StringComparison.Ordinal);
        Assert.DoesNotContain("没有配置邮件发送", html, StringComparison.Ordinal);
        Assert.Contains("通过测试", html, StringComparison.Ordinal);
        Assert.Contains("个没有问题的项目", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-health-badge\">性能</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-health-badge\">安全</span>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("站点运行在安全模式中", html, StringComparison.Ordinal);
        Assert.DoesNotContain("个关键问题", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 信息标签分节列出运行时注册表加载器与选项()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        var page = await site.GetAsync(Debug, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;

        Assert.Contains("<h2>站点健康信息</h2>", html, StringComparison.Ordinal);
        Assert.Matches("<a class=\"pg-health-tab is-active\" href=\"/admin/diagnostics\\?tab=debug\" aria-current=\"page\">信息</a>", html);
        Assert.Contains("复制站点信息到剪贴板", html, StringComparison.Ordinal);
        Assert.Contains("data-np-copy-success=\"np-health-copied\"", html, StringComparison.Ordinal);
        Assert.Contains(">已复制！</span>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-copy=\"`", html, StringComparison.Ordinal);
        Assert.Contains("### 运行时 ###", html, StringComparison.Ordinal);

        foreach (var section in new[] { "runtime", "steps", "plugins", "hooks", "registries", "blocks", "loader", "suspended", "updates", "packages", "options" })
        {
            Assert.Contains($"id=\"np-info-{section}\"", html, StringComparison.Ordinal);
        }

        Assert.Contains("<td>描述版本</td>", html, StringComparison.Ordinal);
        foreach (var step in new[] { "Resolve", "Load", "ConfigureServices", "Configure", "Theme", "Freeze", "Migrate", "Ready" })
        {
            Assert.Contains($"<td>{step}</td>", html, StringComparison.Ordinal);
        }

        Assert.Contains("netpress.posts@", html, StringComparison.Ordinal);
        Assert.Contains("netpress.audit@", html, StringComparison.Ordinal);
        Assert.Contains("<td>NetPress.Blocks.IBlockRegistry</td>", html, StringComparison.Ordinal);
        Assert.Contains("没有从开发目录动态加载的插件", html, StringComparison.Ordinal);
        Assert.Contains("还没有卸载过", html, StringComparison.Ordinal);
        Assert.Contains("<td>部署模式</td><td>可运行期装卸</td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("安全模式中", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 信息标签列出区块注册表里的区块()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var page = await site.GetAsync(Debug, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains($"<td>活动卡片</td><td>acme/event-card（{AcmeId}）</td>", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 钩子一节列出登记的处理器并支持筛选()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], Ct);
        var page = await site.GetAsync(Debug, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;

        // 统计默认开启；审计模块订阅的处理器都在；没带筛选时这一节收着
        Assert.Contains("统计从运行时重建那一刻起累计", html, StringComparison.Ordinal);
        Assert.Contains("netpress.audit.content-saved", html, StringComparison.Ordinal);
        Assert.Contains(">content.saved<", html, StringComparison.Ordinal);
        Assert.Matches("<details class=\"pg-health-acc__item\" id=\"np-info-hooks\" data-np-hash", html);

        // 按钩子筛选：只剩 content.saved 那一行，这一节默认展开
        var byHook = await site.GetAsync(Debug + "&hook=content.saved", site.Admin, Ct);
        Assert.Contains("<td class=\"np-mono\">content.saved</td>", byHook.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<td class=\"np-mono\">user.saved</td>", byHook.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-info-hooks\" open", byHook.Body, StringComparison.Ordinal);

        // 按插件筛选
        var byPlugin = await site.GetAsync(Debug + "&plugin=netpress.audit", site.Admin, Ct);
        Assert.Contains("netpress.audit.content-saved", byPlugin.Body, StringComparison.Ordinal);

        // 只看出错：新站点没有调用过，没有出错的处理器，筛完是空的
        var onlyErrors = await site.GetAsync(Debug + "&onlyErrors=1", site.Admin, Ct);
        Assert.Contains("没有匹配的处理器", onlyErrors.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 被熔断暂停的插件是关键问题并能在状态标签恢复()
    {
        // 熔断对内置模块是免疫的（35 D·P19），所以这里把 Acme 标成「已安装」来源，好让 Suspend 真正生效。
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), new TypePluginSource.Entry(typeof(AcmePlugin), Origin: PluginOrigin.Installed)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        var before = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains("没有被自动暂停的插件", before.Body, StringComparison.Ordinal);

        var suspended = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"suspend:{AcmeId}"), ("reason", "诊断页测试熔断"), ("returnUrl", Path), ("__RequestVerificationToken", token)),
            site.Admin,
            headers,
            Ct);
        Assert.Equal(StatusCodes.Status302Found, suspended.StatusCode);

        // 状态标签：一个关键问题，总评「有关键问题」，展开后是被暂停插件的表格与「恢复」按钮（长操作）
        var after = await site.GetAsync(Path, site.Admin, Ct);
        var html = after.Body;
        Assert.Contains("<span>1</span> 个关键问题", html, StringComparison.Ordinal);
        Assert.Contains("有 1 个插件被自动暂停", html, StringComparison.Ordinal);
        // 圆环照 site-health.js：有关键问题时是橙色「有待改进」，先输出「结果载入中…」，脚本算完再换
        Assert.Contains("data-np-health=\"is-orange\" data-np-health-label=\"有待改进\"", html, StringComparison.Ordinal);
        Assert.Contains("诊断页测试熔断", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"resume:{AcmeId}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-long=", html, StringComparison.Ordinal);

        // 信息标签：熔断后不在插件加载顺序里
        var debug = await site.GetAsync(Debug, site.Admin, Ct);
        Assert.DoesNotContain($"<td>{AcmeId}@", debug.Body, StringComparison.Ordinal);

        // 恢复：提交到插件动作端点的 resume
        var (token2, cookie2) = await CsrfAsync(site, site.Admin);
        var resumed = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"resume:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", token2)),
            site.Admin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie2 },
            Ct);
        Assert.Equal(StatusCodes.Status302Found, resumed.StatusCode);

        var restored = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains("没有被自动暂停的插件", restored.Body, StringComparison.Ordinal);
        var restoredDebug = await site.GetAsync(Debug, site.Admin, Ct);
        Assert.Contains($"<td>{AcmeId}@", restoredDebug.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有诊断能力的人打不开诊断页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = await site.GetAsync(Path, site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, author.StatusCode);
        Assert.Contains("没有权限打开这一页", author.Body, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-die\"", author.Body, StringComparison.Ordinal);

        var anonymous = await site.GetAsync(Path, null, Ct);
        Assert.Equal(StatusCodes.Status302Found, anonymous.StatusCode);
    }

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user)
    {
        var page = await site.GetAsync(Path, user, Ct);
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
