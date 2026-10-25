using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Jobs;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>登记一个带负载的任务，什么也不做（成功）；用来测「入队」与「手动跑一轮」。</summary>
public sealed class JobsTestPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => shell.Jobs.Add<PingHandler, Ping>("acme.ping", maxAttempts: 3);
}

public sealed record Ping(string Message);

public sealed class PingHandler : IJobHandler<Ping>
{
    public Task HandleAsync(Ping payload, JobContext context) => Task.CompletedTask;
}

/// <summary>任务队列页（edit.php 的列表范式）：状态标签页（「失败」并计死信）、类型筛选、详情抽屉、入队（含 JSON 不合法）、手动跑一轮、重试、删除、按能力的 401 / 403 与防伪。</summary>
public sealed partial class JobQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 列表按状态标签页计数失败并计死信按类型筛选()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        var pluginId = PingPluginId(site);
        long pendingId;
        await using (var scope = site.Site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            pendingId = (await queue.EnqueueAsync("acme.ping", new Ping("你好"), cancellationToken: Ct)).Id;
        }

        var runningId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Running, leaseUntil: DateTime.UtcNow.AddMinutes(5));
        var succeededId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Succeeded, completedAt: DateTime.UtcNow);
        var failedId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Failed, lastError: "故意失败", completedAt: null);
        var deadId = await SeedRowAsync(site, "netpress", "content.publish-scheduled", JobStatus.Dead, lastError: "彻底失败", completedAt: DateTime.UtcNow);

        var all = await site.GetAsync("/admin/jobs", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, all.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">任务队列</h1>", all.Body, StringComparison.Ordinal);
        // 视图链接（同 edit.php 的 .subsubsub）：全部（5）| 待执行（1）| …，「失败」并计死信
        Assert.Contains("全部<span class=\"np-views__count\">（5）</span>", all.Body, StringComparison.Ordinal);
        Assert.Contains("待执行<span class=\"np-views__count\">（1）</span>", all.Body, StringComparison.Ordinal);
        Assert.Contains("运行中<span class=\"np-views__count\">（1）</span>", all.Body, StringComparison.Ordinal);
        Assert.Contains("成功<span class=\"np-views__count\">（1）</span>", all.Body, StringComparison.Ordinal);
        Assert.Contains("失败<span class=\"np-views__count\">（2）</span>", all.Body, StringComparison.Ordinal);
        // 列表范式：上下两条分页、表头在 tfoot 重复、「显示选项」
        Assert.Contains("id=\"np-pager-top-current\"", all.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-pager-bottom-current\"", all.Body, StringComparison.Ordinal);
        Assert.Contains("<tfoot>", all.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"list\" value=\"jobs\"", all.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"acme.ping\">acme.ping</option>", all.Body, StringComparison.Ordinal);
        Assert.Contains("核心", all.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(pendingId), all.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(runningId), all.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(succeededId), all.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(failedId), all.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(deadId), all.Body, StringComparison.Ordinal);

        var succeededOnly = await site.GetAsync("/admin/jobs?status=succeeded", site.Admin, Ct);
        Assert.Contains("成功<span class=\"np-views__count\">（1）</span>", succeededOnly.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(succeededId), succeededOnly.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(RowMarker(failedId), succeededOnly.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("故意失败", succeededOnly.Body, StringComparison.Ordinal);

        var failedTab = await site.GetAsync("/admin/jobs?status=failed", site.Admin, Ct);
        Assert.Contains(RowMarker(failedId), failedTab.Body, StringComparison.Ordinal);
        Assert.Contains(RowMarker(deadId), failedTab.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(RowMarker(succeededId), failedTab.Body, StringComparison.Ordinal);
        Assert.Contains("故意失败", failedTab.Body, StringComparison.Ordinal);
        Assert.Contains("彻底失败", failedTab.Body, StringComparison.Ordinal);
        Assert.Contains("死信", failedTab.Body, StringComparison.Ordinal);

        var byPingType = await site.GetAsync("/admin/jobs?type=acme.ping", site.Admin, Ct);
        Assert.Contains(RowMarker(pendingId), byPingType.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(RowMarker(deadId), byPingType.Body, StringComparison.Ordinal);

        var byPublishType = await site.GetAsync("/admin/jobs?type=content.publish-scheduled", site.Admin, Ct);
        Assert.Contains(RowMarker(deadId), byPublishType.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(RowMarker(pendingId), byPublishType.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"content.publish-scheduled\" selected", byPublishType.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 详情抽屉展示负载与完整错误行内按钮按状态给出()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        var pluginId = PingPluginId(site);
        var failedId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Failed, payload: """{"message":"坏"}""", lastError: "System.InvalidOperationException: 故意失败\n   at Foo.Bar()");
        var runningId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Running, leaseUntil: DateTime.UtcNow.AddMinutes(5));

        var failedDetail = await site.GetAsync($"/admin/jobs?job={failedId}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, failedDetail.StatusCode);
        Assert.Contains($"任务 {failedId}", failedDetail.Body, StringComparison.Ordinal);
        Assert.Contains("message", failedDetail.Body, StringComparison.Ordinal);
        Assert.Contains("坏", failedDetail.Body, StringComparison.Ordinal);
        Assert.Contains("故意失败", failedDetail.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"retry:{failedId}\"", failedDetail.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{failedId}\"", failedDetail.Body, StringComparison.Ordinal);

        var runningDetail = await site.GetAsync($"/admin/jobs?job={runningId}", site.Admin, Ct);
        Assert.Contains($"任务 {runningId}", runningDetail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"value=\"retry:{runningId}\"", runningDetail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"value=\"delete:{runningId}\"", runningDetail.Body, StringComparison.Ordinal);

        // 不存在的任务：抽屉不出现（role="dialog" 还会出现在页面自带的通知弹层上，查更精确的标记）
        var missing = await site.GetAsync("/admin/jobs?job=999999", site.Admin, Ct);
        Assert.DoesNotContain("np-job-detail-title", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 入队成功合法JSON不合法与类型没登记都原样回填()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        var ok = await Post(site, headers, token, ("action", "enqueue"), ("type", "acme.ping"), ("payload", """{"message":"你好"}"""), ("returnUrl", "/admin/jobs"));
        Assert.Equal(StatusCodes.Status302Found, ok.StatusCode);
        Assert.Equal("/admin/jobs", ok.Headers.Location.ToString());
        Assert.Equal("success", Flash(ok).Tone);
        Assert.Contains("已入队：acme.ping", Flash(ok).Text, StringComparison.Ordinal);
        await using (var scope = site.Site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var page = await queue.QueryAsync(new JobQuery { Type = "acme.ping" }, Ct);
            Assert.Equal(1, page.Total);
            Assert.Equal("你好", page.Items[0].Payload.GetProperty("message").GetString());
        }

        var badJson = await Post(site, headers, token, ("action", "enqueue"), ("type", "acme.ping"), ("payload", "不是 JSON"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(StatusCodes.Status302Found, badJson.StatusCode);
        var badJsonLocation = badJson.Headers.Location!.ToString();
        Assert.Contains("enqueue=1", badJsonLocation, StringComparison.Ordinal);
        var reopened = await site.GetAsync(badJsonLocation, site.Admin, Ct);
        Assert.Contains("id=\"np-jobs-enqueue\"", reopened.Body, StringComparison.Ordinal);
        Assert.Contains("负载不是合法的 JSON", reopened.Body, StringComparison.Ordinal);
        Assert.Contains("不是 JSON", reopened.Body, StringComparison.Ordinal);

        var notRegistered = await Post(site, headers, token, ("action", "enqueue"), ("type", ""), ("customType", "acme.nope"), ("payload", "{}"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(StatusCodes.Status302Found, notRegistered.StatusCode);
        var notRegisteredLocation = notRegistered.Headers.Location!.ToString();
        var notRegisteredPage = await site.GetAsync(notRegisteredLocation, site.Admin, Ct);
        Assert.Contains("没有登记", notRegisteredPage.Body, StringComparison.Ordinal);
        Assert.Contains("acme.nope", notRegisteredPage.Body, StringComparison.Ordinal);

        var noType = await Post(site, headers, token, ("action", "enqueue"), ("type", ""), ("customType", ""), ("payload", "{}"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(StatusCodes.Status302Found, noType.StatusCode);
        var noTypePage = await site.GetAsync(noType.Headers.Location!.ToString(), site.Admin, Ct);
        Assert.Contains("请选择或填写任务类型。", noTypePage.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 手动跑一轮报告入队与执行的数量和各状态计数()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        await using (var scope = site.Site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            await queue.EnqueueAsync("acme.ping", new Ping("你好"), cancellationToken: Ct);
        }

        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        var run = await Post(site, headers, token, ("action", "run"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(StatusCodes.Status302Found, run.StatusCode);
        var (tone, text) = Flash(run);
        Assert.Equal("success", tone);
        // 固定时钟刚好在整分：核心的「定时发布」周期任务这时也到点，手动跑一轮会把它一起入队执行
        Assert.Contains("已入队 1 个、执行 2 个", text, StringComparison.Ordinal);
        Assert.Contains("待执行 0", text, StringComparison.Ordinal);
        Assert.Contains("成功 2", text, StringComparison.Ordinal);
        Assert.Contains("失败 0", text, StringComparison.Ordinal);

        await using var check = site.Site.CreateScope();
        var counts = await check.ServiceProvider.GetRequiredService<IJobQueue>().CountsAsync(Ct);
        Assert.Equal(2, counts.GetValueOrDefault(JobStatus.Succeeded));
        Assert.Equal(0, counts.GetValueOrDefault(JobStatus.Pending));
    }

    [Fact]
    public async Task 失败任务能重试重试后变回待执行不存在的任务报错()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        var pluginId = PingPluginId(site);
        var failedId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Failed, lastError: "坏了");

        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        var retry = await Post(site, headers, token, ("action", $"retry:{failedId}"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(StatusCodes.Status302Found, retry.StatusCode);
        Assert.Equal(("success", $"已重新排队：#{failedId}。"), Flash(retry));

        await using (var scope = site.Site.CreateScope())
        {
            var job = await scope.ServiceProvider.GetRequiredService<IJobQueue>().GetAsync(failedId, Ct);
            Assert.NotNull(job);
            Assert.Equal(JobStatus.Pending, job.Status);
            Assert.Equal(0, job.Attempts);
        }

        var missing = await Post(site, headers, token, ("action", "retry:999999"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(("error", "这个任务已不存在。"), Flash(missing));
    }

    [Fact]
    public async Task 删除成功的任务执行中的任务删不掉()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        var pluginId = PingPluginId(site);
        var succeededId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Succeeded, completedAt: DateTime.UtcNow);
        var runningId = await SeedRowAsync(site, pluginId, "acme.ping", JobStatus.Running, leaseUntil: DateTime.UtcNow.AddMinutes(5));

        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        var deleted = await Post(site, headers, token, ("action", $"delete:{succeededId}"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(("success", $"已删除：#{succeededId}。"), Flash(deleted));
        await using (var scope = site.Site.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IJobQueue>().GetAsync(succeededId, Ct));
        }

        var cannotDelete = await Post(site, headers, token, ("action", $"delete:{runningId}"), ("returnUrl", "/admin/jobs"));
        Assert.Equal(("error", "这个任务不存在，或正在执行不能删。"), Flash(cannotDelete));
        await using (var scope = site.Site.CreateScope())
        {
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IJobQueue>().GetAsync(runningId, Ct));
        }
    }

    [Fact]
    public async Task 没有诊断能力的人打不开也操作不了匿名401防伪过期()
    {
        await using var site = await AdminSite.CreateAsync([typeof(JobsTestPlugin)], Ct);
        var page = await site.GetAsync("/admin/jobs", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.Contains("没有权限打开这一页", page.Body, StringComparison.Ordinal);

        // 编辑打不开 /admin/jobs（403），令牌要从他能打开的仪表盘取，身份才对得上
        var editorPage = await site.GetAsync("/admin", site.Editor, Ct);
        var editorToken = TokenPattern().Match(editorPage.Body).Groups[1].Value;
        Assert.NotEmpty(editorToken);
        var editorCookie = editorPage.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var forbidden = await site.FormAsync(
            Endpoints.JobActionEndpoints.JobsPath,
            Fields(("action", "run"), ("returnUrl", "/admin/jobs"), ("__RequestVerificationToken", editorToken)),
            site.Editor,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = editorCookie },
            Ct);
        Assert.Equal(StatusCodes.Status302Found, forbidden.StatusCode);
        Assert.Equal("error", Flash(forbidden).Tone);

        var anonymous = await site.FormAsync(Endpoints.JobActionEndpoints.JobsPath, Fields(("action", "run")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);

        var expired = await site.FormAsync(Endpoints.JobActionEndpoints.JobsPath, Fields(("action", "run"), ("returnUrl", "/admin/jobs")), site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, expired.StatusCode);
        Assert.Equal(("error", "表单已过期，请重试。"), Flash(expired));
    }

    /// <summary>登记 <c>acme.ping</c> 的插件 ID（测试用的 <see cref="JobsTestPlugin"/>）。</summary>
    private static string PingPluginId(AdminSite site) => site.Site.Shell.Registries.Get<IJobRegistry>().Find("acme.ping")!.PluginId;

    /// <summary>某一行 ID 列的精确标记（避免跟类型下拉里恰好同名的选项、其它行的时间列混淆）。</summary>
    private static string RowMarker(long id) => $"<td class=\"np-num np-soft\">{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}</td>";

    /// <summary>直接插入一条任务行（绕开队列的入队规则，摆出任意状态）。</summary>
    private static async Task<long> SeedRowAsync(
        AdminSite site,
        string pluginId,
        string type,
        string status,
        string payload = "{}",
        string? lastError = null,
        DateTime? leaseUntil = null,
        DateTime? completedAt = null)
    {
        await using var scope = site.Site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var now = DateTime.UtcNow;
        var row = new JobRecord
        {
            PluginId = pluginId,
            Type = type,
            Payload = payload,
            RunAt = now,
            Attempts = status is JobStatus.Failed or JobStatus.Dead ? 3 : status == JobStatus.Succeeded ? 1 : 0,
            MaxAttempts = 3,
            Status = status,
            LeaseUntil = leaseUntil,
            LastError = lastError,
            CreatedAt = now,
            CompletedAt = completedAt,
        };
        db.Jobs.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    /// <summary>读闪存 cookie（URL 编码的 JSON，中文是 \uXXXX 转义）：色调与文字。</summary>
    private static (string Tone, string Text) Flash(TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    /// <summary>带防伪令牌提交任务动作：先以同一身份 GET 一个后台页取令牌与 cookie（令牌绑身份）。</summary>
    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user)
    {
        var page = await site.GetAsync("/admin/jobs", user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    private static Task<TestResponse> Post(AdminSite site, Dictionary<string, string> headers, string token, params (string Name, string Value)[] fields)
    {
        var list = Fields(fields);
        list.Add(new KeyValuePair<string, string>("__RequestVerificationToken", token));
        return site.FormAsync(Endpoints.JobActionEndpoints.JobsPath, list, site.Admin, headers, Ct);
    }

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
