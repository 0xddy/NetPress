using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.Sqlite;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Modules.Search;
using NetPress.Plugins.TurboCache;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>覆盖 TurboCache 默认启用、入口零拷贝预压缩、304、防击穿 Single-Flight、真 SWR、CWV 优化与多节点磁盘清理。</summary>
public sealed class TurboCacheScenarioTests
{
    private const string ApiPrefix = "/api/netpress.turbo-cache/v1";
    private const string Settings = ApiPrefix + "/settings";
    private const string Overview = ApiPrefix + "/overview";
    private const string Inspect = ApiPrefix + "/inspect";
    private const string Purge = ApiPrefix + "/purge";
    private const string Warm = ApiPrefix + "/warm";
    private const string Article = "/cache-fixture";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 默认启用入口极速缓存_预压缩304_防击穿SWR_精准失效_前端优化与停用()
    {
        var cdnSender = new RecordingCdnHttpSender();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(TurboCachePlugin), typeof(PageCacheProbePlugin), typeof(ScenarioPlugin)],
            null, null, null, true, Ct,
            hostServices: services => services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(
                (shell, _) => shell.AddSingleton<ITurboCdnHttpSender>(cdnSender))));
        var control = site.Shell.Services.GetRequiredService<ScenarioControl>();
        var users = await TestUsers.CreateAsync(site, Ct);
        var post = await SeedAsync(site, "缓存原文");

        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login",
            new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var auth = ApiClient.Cookie(login, "np_auth");
        var cookie = ApiClient.Headers(("Cookie", auth));

        // 1. 启用即默认满血：Balanced 预设生效，且 6 个细分后台路由与侧栏子项已就位
        var defaults = await ApiClient.GetAsync(site, Settings, headers: cookie, cancellationToken: Ct);
        AssertSettings(defaults, enabled: true, preset: "balanced", lifetimeSeconds: 3600);
        Assert.Equal(600, ApiClient.Json(defaults).GetProperty("settings").GetProperty("swrGraceSeconds").GetInt32());

        string[] expectedAdminUrls =
        [
            "/admin/turbo-cache",
            "/admin/turbo-cache/page-cache",
            "/admin/turbo-cache/object-cache",
            "/admin/turbo-cache/frontend",
            "/admin/turbo-cache/media",
            "/admin/turbo-cache/cdn",
        ];
        var pages = site.Shell.Services.GetRequiredService<IAdminPageRegistry>();
        foreach (var url in expectedAdminUrls)
        {
            var registered = pages.Find(url);
            Assert.NotNull(registered);
            Assert.Equal("admin/turbo-cache.js", registered.Module);
            Assert.Equal("admin/turbo-cache.css", registered.Style);
            Assert.Equal(url == "/admin/turbo-cache", registered.IsPluginSettings);
        }

        var menu = site.Shell.Services.GetRequiredService<IAdminMenuRegistry>();
        var parentMenu = Assert.Single(menu.Items, static item => item.Id == "netpress.turbo-cache");
        Assert.Null(parentMenu.Url);
        Assert.True(menu.Children.TryGetValue("netpress.turbo-cache", out var subMenus));
        Assert.Equal(expectedAdminUrls, subMenus.OrderBy(static item => item.Order).Select(static item => item.Url).ToArray());

        // 2. 权限与 CSRF 防护
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "PUT", Settings, new { lifetimeSeconds = 120 }, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", Purge, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Settings, new { lifetimeSeconds = 120 }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", Purge, user: users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Settings, new { lifetimeSeconds = 120 }, headers: cookie, cancellationToken: Ct)).StatusCode);

        var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: cookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, csrf.StatusCode);
        var admin = ApiClient.Headers(
            ("Cookie", auth + "; " + ApiClient.Cookie(csrf, "np_csrf")),
            ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!));

        // 2b. 分组设置与 CDN 同组配置持久化，且跨分组增量保存不互相覆盖
        var cdnSaved = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnEnabled = true,
            cdnOrigin = "https://cdn.example.com",
            cdnIncludeThemes = true,
            cdnIncludePlugins = false,
            cdnIncludeMedia = true,
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, cdnSaved.StatusCode);

        var fineSaved = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            browserMaxAgeSeconds = 900,
            assetMaxAgeSeconds = 86400,
            objectLifetimeSeconds = 240,
            readLifetimeSeconds = 120,
            lazyEagerCount = 3,
            minifyInlineCss = true,
            minifyInlineJs = true,
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, fineSaved.StatusCode);
        var fineJson = ApiClient.Json(fineSaved).GetProperty("settings");
        Assert.True(fineJson.GetProperty("cdnEnabled").GetBoolean());
        Assert.Equal("https://cdn.example.com", fineJson.GetProperty("cdnOrigin").GetString());
        Assert.False(fineJson.GetProperty("cdnIncludePlugins").GetBoolean());
        Assert.Equal(900, fineJson.GetProperty("browserMaxAgeSeconds").GetInt32());
        Assert.Equal(86400, fineJson.GetProperty("assetMaxAgeSeconds").GetInt32());
        Assert.Equal(240, fineJson.GetProperty("objectLifetimeSeconds").GetInt32());
        Assert.Equal(120, fineJson.GetProperty("readLifetimeSeconds").GetInt32());
        Assert.Equal(3, fineJson.GetProperty("lazyEagerCount").GetInt32());
        Assert.True(fineJson.GetProperty("minifyInlineCss").GetBoolean());
        Assert.True(fineJson.GetProperty("minifyInlineJs").GetBoolean());

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnEnabled = false,
            cdnOrigin = "",
            cdnIncludePlugins = true,
        }, headers: admin, cancellationToken: Ct)).StatusCode);

        // 2c. CDN 服务商边缘清理配置、加密凭据脱敏、跨厂商切换清令牌与全站清空联动
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Settings,
            new { cdnProvider = "invalid-cdn" }, headers: admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Settings,
            new { cdnProvider = "webhook", cdnWebhookUrl = "http://insecure.example.com/purge" }, headers: admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Settings,
            new { cdnProvider = "cloudflare", cdnApiToken = "cf-secret", clearCdnApiToken = true }, headers: admin, cancellationToken: Ct)).StatusCode);

        var cfSaved = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "cloudflare",
            cdnResourceId = "zone-123",
            cdnApiToken = "cf-secret-token",
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, cfSaved.StatusCode);
        Assert.DoesNotContain("cf-secret-token", cfSaved.Body, StringComparison.Ordinal);
        var cfJson = ApiClient.Json(cfSaved);
        Assert.True(cfJson.GetProperty("cdnTokenSaved").GetBoolean());
        Assert.True(cfJson.GetProperty("cdnTokenConfigured").GetBoolean());
        Assert.False(cfJson.GetProperty("settings").TryGetProperty("protectedCdnApiToken", out _));

        var cfAllPurge = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/cdn/purge", new { }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, cfAllPurge.StatusCode);
        var cfAllReq = Assert.Single(cdnSender.Requests);
        Assert.Equal("https://api.cloudflare.com/client/v4/zones/zone-123/purge_cache", cfAllReq.Url);
        Assert.Equal("Bearer cf-secret-token", cfAllReq.Headers["Authorization"]);
        Assert.Contains("\"purge_everything\":true", cfAllReq.Body, StringComparison.Ordinal);

        var cfUrlPurge = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/cdn/purge", new { paths = new[] { Article } }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, cfUrlPurge.StatusCode);
        Assert.Equal(2, cdnSender.Requests.Count);
        Assert.Contains(Article, cdnSender.Requests[1].Body, StringComparison.Ordinal);

        var bunnySwitch = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "bunny",
            cdnResourceId = "98765",
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bunnySwitch.StatusCode);
        Assert.False(ApiClient.Json(bunnySwitch).GetProperty("cdnTokenSaved").GetBoolean());
        Assert.False(ApiClient.Json(bunnySwitch).GetProperty("cdnTokenConfigured").GetBoolean());
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", ApiPrefix + "/cdn/purge", new { }, headers: admin, cancellationToken: Ct)).StatusCode);

        var bunnyReady = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "bunny",
            cdnResourceId = "98765",
            cdnApiToken = "bunny-key-xyz",
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bunnyReady.StatusCode);
        var bunnyPurge = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/cdn/purge", new { }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bunnyPurge.StatusCode);
        var bunnyReq = cdnSender.Requests[^1];
        Assert.Equal("https://api.bunny.net/pullzone/98765/purgeCache", bunnyReq.Url);
        Assert.Equal("bunny-key-xyz", bunnyReq.Headers["AccessKey"]);

        var webhookSaved = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "webhook",
            cdnWebhookUrl = "https://hooks.example.com/purge",
            cdnApiToken = "wh-token-999",
            cdnAutoPurgeOnClear = true,
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, webhookSaved.StatusCode);
        var beforeAuto = cdnSender.Requests.Count;
        await PurgeAsync();
        Assert.Equal(beforeAuto + 1, cdnSender.Requests.Count);
        var whReq = cdnSender.Requests[^1];
        Assert.Equal("https://hooks.example.com/purge", whReq.Url);
        Assert.Equal("Bearer wh-token-999", whReq.Headers["Authorization"]);
        using (var whDoc = JsonDocument.Parse(whReq.Body))
        {
            Assert.Equal("purge", whDoc.RootElement.GetProperty("action").GetString());
            Assert.Equal("all", whDoc.RootElement.GetProperty("mode").GetString());
        }

        // 更换 Webhook 目标地址而不重传新令牌时，必须自动清除旧令牌以防凭据外泄至新目标
        var webhookRotatedUrl = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "webhook",
            cdnWebhookUrl = "https://other-hooks.example.com/purge",
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, webhookRotatedUrl.StatusCode);
        Assert.False(ApiClient.Json(webhookRotatedUrl).GetProperty("cdnTokenSaved").GetBoolean());
        var beforeRotatedPurge = cdnSender.Requests.Count;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", ApiPrefix + "/cdn/purge", new { }, headers: admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(beforeRotatedPurge + 1, cdnSender.Requests.Count);
        Assert.Equal("https://other-hooks.example.com/purge", cdnSender.Requests[^1].Url);
        Assert.False(cdnSender.Requests[^1].Headers.ContainsKey("Authorization"));

        var clearedToken = await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "webhook",
            clearCdnApiToken = true,
            cdnAutoPurgeOnClear = false,
        }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, clearedToken.StatusCode);
        Assert.False(ApiClient.Json(clearedToken).GetProperty("cdnTokenSaved").GetBoolean());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdnProvider = "none",
            cdnResourceId = "",
            cdnWebhookUrl = "",
            cloudflareZoneId = "",
        }, headers: admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", ApiPrefix + "/preset/balanced", new { }, headers: admin, cancellationToken: Ct)).StatusCode);

        // 3. 首次冷渲染触发 Auto-LCP、Early Hints、Lazy 与 Speculation Rules；二次请求从 Pre-Shell L0 直接命中且 0 重渲染
        var first = await AssertHitAsync(Article, "缓存原文");
        Assert.Contains("fetchpriority=\"high\"", first.Body, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"preload\" as=\"image\" href=\"/hero.jpg\" fetchpriority=\"high\">", first.Body, StringComparison.Ordinal);
        Assert.Contains("loading=\"lazy\"", first.Body, StringComparison.Ordinal);
        Assert.Contains("type=\"speculationrules\"", first.Body, StringComparison.Ordinal);
        Assert.Contains("</hero.jpg>", first.Headers["Link"].ToString(), StringComparison.Ordinal);

        var l0Hit = await SendRawAsync(site, Article);
        Assert.Equal(StatusCodes.Status200OK, l0Hit.StatusCode);
        Assert.Equal("NetPress; hit", l0Hit.Headers["Cache-Status"].ToString());
        Assert.Equal("HIT-L0; raw", l0Hit.Headers["X-Turbo-Cache"].ToString());
        Assert.Contains("/hero.jpg", l0Hit.Headers["Link"].ToString(), StringComparison.Ordinal);

        // 4. 预压缩 Brotli / Gzip 与 ETag 304 Not Modified
        var brResponse = await SendRawAsync(site, Article, ("Accept-Encoding", "br, gzip"));
        Assert.Equal(StatusCodes.Status200OK, brResponse.StatusCode);
        Assert.Equal("br", brResponse.Headers["Content-Encoding"].ToString());
        Assert.Equal("HIT-L0; br", brResponse.Headers["X-Turbo-Cache"].ToString());
        Assert.True(brResponse.RawBytes.Length < l0Hit.RawBytes.Length);
        using (var br = new BrotliStream(new MemoryStream(brResponse.RawBytes), CompressionMode.Decompress))
        using (var reader = new StreamReader(br, Encoding.UTF8))
        {
            Assert.Equal(Encoding.UTF8.GetString(l0Hit.RawBytes), await reader.ReadToEndAsync(Ct));
        }

        var gzResponse = await SendRawAsync(site, Article, ("Accept-Encoding", "gzip"));
        Assert.Equal(StatusCodes.Status200OK, gzResponse.StatusCode);
        Assert.Equal("gzip", gzResponse.Headers["Content-Encoding"].ToString());
        Assert.Equal("HIT-L0; gzip", gzResponse.Headers["X-Turbo-Cache"].ToString());
        Assert.True(gzResponse.RawBytes.Length < l0Hit.RawBytes.Length);
        using (var gz = new GZipStream(new MemoryStream(gzResponse.RawBytes), CompressionMode.Decompress))
        using (var reader = new StreamReader(gz, Encoding.UTF8))
        {
            Assert.Equal(Encoding.UTF8.GetString(l0Hit.RawBytes), await reader.ReadToEndAsync(Ct));
        }

        var etag = brResponse.Headers["ETag"].ToString();
        Assert.False(string.IsNullOrWhiteSpace(etag));
        var notModified = await SendRawAsync(site, Article, ("If-None-Match", etag), ("Accept-Encoding", "br"));
        Assert.Equal(StatusCodes.Status304NotModified, notModified.StatusCode);
        Assert.Empty(notModified.RawBytes);
        Assert.Equal("HIT-L0; 304", notModified.Headers["X-Turbo-Cache"].ToString());

        // 5. 登录态、未声明 Cookie 与 QueryMonitor Cookie 全部绕过 L0
        var rendered = RenderCount(factory);
        var signedIn = await PageAsync(Article, cookie);
        var unknownCookie = await PageAsync(Article, ApiClient.Headers(("Cookie", "scenario=1")));
        var qmBypass = await PageAsync(Article, ApiClient.Headers(("Cookie", "np.query-monitor=1")));
        Assert.Equal(rendered + 3, RenderCount(factory));
        Assert.NotEqual(RenderMarker(first), RenderMarker(signedIn));
        Assert.NotEqual(RenderMarker(first), RenderMarker(unknownCookie));
        Assert.NotEqual(RenderMarker(first), RenderMarker(qmBypass));

        // 6. 普通文案编辑触发真 SWR：立即 0ms 返回旧版并后台静默刷新到新版
        var editorial = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{post.Id}",
            new { title = "缓存编辑后SWR" }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, editorial.StatusCode);

        var staleSwr = await PageAsync(Article);
        Assert.Contains("缓存原文", staleSwr.Body, StringComparison.Ordinal);
        Assert.Equal("NetPress; hit; detail=turbo-swr", staleSwr.Headers["Cache-Status"].ToString());

        TestResponse? refreshed = null;
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(50, Ct);
            var candidate = await PageAsync(Article);
            if (candidate.Body.Contains("缓存编辑后SWR", StringComparison.Ordinal)
                && candidate.Headers["Cache-Status"].ToString() == "NetPress; hit")
            {
                refreshed = candidate;
                break;
            }
        }
        Assert.NotNull(refreshed);
        Assert.DoesNotContain("缓存原文", refreshed.Body, StringComparison.Ordinal);

        // 6b. 即使开启 SWR 宽限，文章新增密码保护时必须立即结构性失效，禁止匿名请求继续命中未受保护的旧 HTML
        var protectedRes = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{post.Id}",
            new { password = "secret-password-1" }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, protectedRes.StatusCode);
        var lockedView = await PageAsync(Article);
        Assert.DoesNotContain("缓存原文", lockedView.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("turbo-swr", lockedView.Headers["Cache-Status"].ToString(), StringComparison.Ordinal);
        Assert.NotEqual("NetPress; hit", lockedView.Headers["Cache-Status"].ToString());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{post.Id}",
            new { password = "" }, headers: admin, cancellationToken: Ct)).StatusCode);

        // 7. 极限预设 + 公开 Cookie 分区隔离 + 关闭 SWR 后立即失效
        var extreme = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/preset/extreme", new { }, headers: admin, cancellationToken: Ct);
        AssertSettings(extreme, enabled: true, preset: "extreme", lifetimeSeconds: 3600);
        var extremeJson = ApiClient.Json(extreme).GetProperty("settings");
        Assert.True(extremeJson.GetProperty("minifyHtml").GetBoolean());
        Assert.True(extremeJson.GetProperty("lazyBackgrounds").GetBoolean());
        Assert.Equal("prerender", extremeJson.GetProperty("speculationMode").GetString());

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            swrGraceSeconds = 0,
            requestGroups = new[] { new { name = "currency", source = "cookie", patterns = new[] { "currency=(usd|eur)" }, enabled = true, cache = true } },
        }, headers: admin, cancellationToken: Ct)).StatusCode);

        var usd = await PageAsync(Article, ApiClient.Headers(("Cookie", "currency=usd")));
        var eur = await PageAsync(Article, ApiClient.Headers(("Cookie", "currency=eur")));
        Assert.NotEqual(RenderMarker(usd), RenderMarker(eur));
        Assert.Equal(RenderMarker(usd), RenderMarker(await PageAsync(Article, ApiClient.Headers(("Cookie", "currency=usd")))));

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings,
            new { requestGroups = Array.Empty<object>(), swrGraceSeconds = 0 }, headers: admin, cancellationToken: Ct)).StatusCode);

        // 7b. 默认多域名模式下，不同请求 Host 在 L0 按域隔离且关闭开关后自动失效回退主域名（注意 extreme 预设开启了 HTML 压缩，属性引号可能被去掉）
        var domainAResponse = await PageAsync(Article, ApiClient.Headers(("Host", "domain-a.example.test")));
        var domainBResponse = await PageAsync(Article, ApiClient.Headers(("Host", "domain-b.example.test")));
        Assert.Matches("<link\\b[^>]*href=\"?http://domain-a\\.example\\.test/cache-fixture\"?", domainAResponse.Body);
        Assert.Matches("<link\\b[^>]*href=\"?http://domain-b\\.example\\.test/cache-fixture\"?", domainBResponse.Body);
        var domainAHit = await SendRawAsync(site, Article, ("Host", "domain-a.example.test"));
        Assert.Equal("HIT-L0; raw", domainAHit.Headers["X-Turbo-Cache"].ToString());
        Assert.Contains("http://domain-a.example.test/cache-fixture", Encoding.UTF8.GetString(domainAHit.RawBytes), StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general",
            new { urlFromRequest = false }, headers: admin, cancellationToken: Ct)).StatusCode);
        var fixedHostAfterToggle = await PageAsync(Article, ApiClient.Headers(("Host", "domain-a.example.test")));
        Assert.DoesNotContain("domain-a.example.test", fixedHostAfterToggle.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general",
            new { urlFromRequest = true }, headers: admin, cancellationToken: Ct)).StatusCode);

        var directEdit = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{post.Id}",
            new { title = "缓存新文" }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, directEdit.StatusCode);
        var editedHome = await AssertHitAsync("/", "缓存新文");
        var editedArticle = await AssertHitAsync(Article, "缓存新文");
        Assert.DoesNotContain("缓存编辑后SWR", editedHome.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("缓存编辑后SWR", editedArticle.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-deferred-background", editedArticle.Body, StringComparison.Ordinal);
        Assert.Contains("lazy-background.js", editedArticle.Body, StringComparison.Ordinal);
        Assert.Contains("<span>lazy</span>", editedArticle.Body, StringComparison.Ordinal);
        Assert.Contains("\"prerender\"", editedArticle.Body, StringComparison.Ordinal);

        // 8. 暂停冷渲染期间并发 Purge 不死锁且旧渲染不污染新版本
        await PurgeAsync();
        var pause = control.PauseNextRender();
        var inFlight = PageAsync(Article);
        TestResponse current;
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
            await PurgeAsync();
            current = await PageAsync(Article);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        var stale = await inFlight;
        Assert.NotEqual(RenderMarker(stale), RenderMarker(current));
        rendered = RenderCount(factory);
        Assert.Equal(RenderMarker(current), RenderMarker(await PageAsync(Article)));
        Assert.Equal(rendered, RenderCount(factory));

        // 9. Single-Flight：多并发冷请求等待领跑请求合并为 1 次渲染
        await PurgeAsync();
        var sfPause = control.PauseNextRender();
        rendered = RenderCount(factory);
        var leaderTask = PageAsync(Article);
        await sfPause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        var followerTasks = Enumerable.Range(0, 3).Select(_ => PageAsync(Article)).ToArray();
        await Task.Delay(50, Ct);
        sfPause.Resume.TrySetResult();
        var allResults = await Task.WhenAll([leaderTask, .. followerTasks]);
        Assert.Equal(rendered + 1, RenderCount(factory));
        var leaderMarker = RenderMarker(allResults[0]);
        Assert.All(allResults, response => Assert.Equal(leaderMarker, RenderMarker(response)));

        // 10. URL 透视器、遥测概览与进程内零配置预热
        var inspected = await ApiClient.GetAsync(site, Inspect + "?path=" + Uri.EscapeDataString(Article), headers: cookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, inspected.StatusCode);
        Assert.True(ApiClient.Json(inspected).GetProperty("cachedInL0").GetBoolean());
        Assert.True(ApiClient.Json(inspected).GetProperty("brotliReady").GetBoolean());

        var overview = await ApiClient.GetAsync(site, Overview, headers: cookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, overview.StatusCode);
        var ovJson = ApiClient.Json(overview);
        Assert.True(ovJson.GetProperty("l0Hits").GetInt64() >= 5);
        Assert.True(ovJson.GetProperty("notModified304").GetInt64() >= 1);
        Assert.True(ovJson.GetProperty("swrHits").GetInt64() >= 1);
        Assert.True(ovJson.GetProperty("coalescedFlights").GetInt64() >= 1);

        await PurgeAsync();
        rendered = RenderCount(factory);
        var warmed = await ApiClient.SendAsync(site, "POST", Warm, new { }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, warmed.StatusCode);
        Assert.Equal("1", warmed.Headers["X-NetPress-Long-Op"].ToString());
        Assert.True(ApiClient.Json(warmed).GetProperty("warmed").GetInt32() >= 2);
        var afterWarmRender = RenderCount(factory);
        Assert.True(afterWarmRender >= rendered + 2);
        Assert.Equal(RenderMarker(await PageAsync("/")), RenderMarker(await PageAsync("/")));
        Assert.Equal(RenderMarker(await PageAsync(Article)), RenderMarker(await PageAsync(Article)));
        Assert.Equal(afterWarmRender, RenderCount(factory));

        // 10b. 复杂 Accept-Encoding（带 q=0 拒绝权重）绕过 L0 回源，不误回客户端拒收的压缩体；
        // 定向 CDN 清理空列表与超单批上限必须显式返回 400 且不发外网请求。
        var complexEncoding = await SendRawAsync(site, Article, ("Accept-Encoding", "gzip;q=0, br;q=0.5"));
        Assert.Equal(StatusCodes.Status200OK, complexEncoding.StatusCode);
        Assert.NotEqual("HIT-L0; gzip", complexEncoding.Headers["X-Turbo-Cache"].ToString());
        Assert.NotEqual("gzip", complexEncoding.Headers.ContentEncoding.ToString());

        var cdnPurgeUrl = ApiPrefix + "/cdn/purge";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdn = new { provider = "cloudflare", zoneId = "zone-test", apiToken = "token-test" },
        }, headers: admin, cancellationToken: Ct)).StatusCode);
        var beforeCdnCalls = cdnSender.Requests.Count;
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", cdnPurgeUrl, new { paths = Array.Empty<string>() }, headers: admin, cancellationToken: Ct)).StatusCode);
        var tooManyPaths = Enumerable.Range(1, 31).Select(static i => $"/p-{i}").ToArray();
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", cdnPurgeUrl, new { paths = tooManyPaths }, headers: admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(beforeCdnCalls, cdnSender.Requests.Count);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings, new
        {
            cdn = new { provider = "none" },
        }, headers: admin, cancellationToken: Ct)).StatusCode);

        // 11. 停用开关与卸载插件后彻底旁路且接口 404
        var disabled = await ApiClient.SendAsync(site, "PUT", Settings, new { enabled = false }, headers: admin, cancellationToken: Ct);
        AssertSettings(disabled, enabled: false, preset: "custom", lifetimeSeconds: 3600);
        var disabledWarm = await ApiClient.SendAsync(site, "POST", Warm, new { }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, disabledWarm.StatusCode);
        Assert.Equal(0, ApiClient.Json(disabledWarm).GetProperty("warmed").GetInt32());
        Assert.Equal("0", disabledWarm.Headers["X-NetPress-Long-Op"].ToString());
        Assert.NotEqual(RenderMarker(await PageAsync(Article)), RenderMarker(await PageAsync(Article)));

        var reload = await site.ReloadAsync([typeof(PostsPlugin), typeof(PageCacheProbePlugin)], Ct);
        Assert.True(reload.Succeeded, reload.Error?.Message);
        await reload.Retirement!;
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, Settings, cancellationToken: Ct)).StatusCode);
        var uncached = await PageAsync(Article);
        Assert.Contains("缓存新文", uncached.Body, StringComparison.Ordinal);
        Assert.NotEqual(RenderMarker(uncached), RenderMarker(await PageAsync(Article)));

        async Task<TestResponse> PageAsync(string path, IReadOnlyDictionary<string, string>? headers = null)
        {
            var response = await ApiClient.GetAsync(site, path, headers: headers, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return response;
        }

        async Task<TestResponse> AssertHitAsync(string path, string title)
        {
            var before = RenderCount(factory);
            var miss = await PageAsync(path);
            Assert.Contains(title, miss.Body, StringComparison.Ordinal);
            Assert.Equal(before + 1, RenderCount(factory));
            var hit = await PageAsync(path);
            Assert.Equal(RenderMarker(miss), RenderMarker(hit));
            Assert.Equal(before + 1, RenderCount(factory));
            return miss;
        }

        async Task PurgeAsync() => Assert.Equal(StatusCodes.Status204NoContent,
            (await ApiClient.SendAsync(site, "POST", Purge, headers: admin, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 共享存储与磁盘缓存跨Shell命中_清理与路径排除规则即时生效()
    {
        var sharedStore = new SharedPageStore();
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(TurboCachePlugin), typeof(PageCacheProbePlugin)];
        await using var firstFactory = new SiteFactory();
        await using var first = await CreateSharedAsync(firstFactory);
        var firstUsers = await TestUsers.CreateAsync(first, Ct);
        var firstPost = await SeedAsync(first, "甲站夹具");
        await SetStorageAsync(first, firstUsers, "memory", 90);

        await using var siblingFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={first.DatabasePath}");
        await using var sibling = await CreateSharedAsync(siblingFactory);
        var firstPage = await first.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, firstPage.StatusCode);
        var siblingPage = await sibling.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, siblingPage.StatusCode);
        Assert.Equal(RenderMarker(firstPage), RenderMarker(siblingPage));
        Assert.Equal(1, RenderCount(firstFactory));
        Assert.Equal(0, RenderCount(siblingFactory));

        await using var otherFactory = new SiteFactory();
        await using var other = await CreateSharedAsync(otherFactory);
        var otherUsers = await TestUsers.CreateAsync(other, Ct);
        var otherPost = await SeedAsync(other, "乙站夹具");
        Assert.Equal(firstPost.Id, otherPost.Id);
        await SetStorageAsync(other, otherUsers, "memory", 90);
        var otherPage = await other.SendAsync(Article, Ct);
        Assert.Contains("乙站夹具", otherPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("甲站夹具", otherPage.Body, StringComparison.Ordinal);
        Assert.NotEqual(RenderMarker(firstPage), RenderMarker(otherPage));

        // 磁盘持久化与跨 Shell O(1) 标签驱逐 + 路径排除
        await using var diskFactory = new SiteFactory();
        var disk = Path.Combine(diskFactory.Uploads, "turbo-page-output");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Caching:Pages:DiskPath"] = disk,
        }).Build();
        await using var diskFirst = await diskFactory.CreateAsync(plugins, null, null, null, true, Ct, configuration: configuration);
        var diskUsers = await TestUsers.CreateAsync(diskFirst, Ct);
        _ = await SeedAsync(diskFirst, "磁盘夹具");

        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(diskFirst, "PUT", Settings,
            new { enabled = true, lifetimeSeconds = 120, storage = "redis" }, diskUsers.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(diskFirst, "PUT", Settings,
            new { enabled = true, lifetimeSeconds = 120, excludedPaths = new[] { "//invalid" } }, diskUsers.Admin, cancellationToken: Ct)).StatusCode);

        await SetDiskRulesAsync([]);
        await using var diskSiblingFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={diskFirst.DatabasePath}");
        await using var diskSecond = await diskSiblingFactory.CreateAsync(plugins, null, null, null, true, Ct, configuration: configuration);
        var miss = await diskFirst.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, miss.StatusCode);
        Assert.Single(Directory.EnumerateFiles(disk, "*.entry", SearchOption.AllDirectories));
        Assert.Equal(RenderMarker(miss), RenderMarker(await diskSecond.SendAsync(Article, Ct)));
        Assert.Equal(0, RenderCount(diskSiblingFactory));

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(diskFirst, "POST", Purge,
            user: diskUsers.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Empty(Directory.EnumerateFiles(disk, "*.entry", SearchOption.AllDirectories));

        await SetDiskRulesAsync([Article + "/*"]);
        var excluded = RenderMarker(await diskSecond.SendAsync(Article, Ct));
        Assert.NotEqual(excluded, RenderMarker(await diskSecond.SendAsync(Article, Ct)));
        await SetDiskRulesAsync([Article]);
        Assert.NotEqual(RenderMarker(await diskSecond.SendAsync(Article + "/", Ct)), RenderMarker(await diskSecond.SendAsync(Article + "/", Ct)));
        var home = RenderMarker(await diskSecond.SendAsync("/", Ct));
        Assert.Equal(home, RenderMarker(await diskFirst.SendAsync("/", Ct)));

        var largePayload = new byte[600 * 1024];
        largePayload[0] = 42;
        largePayload[^1] = 99;
        var secondDisk = diskSecond.Shell.Services.GetRequiredKeyedService<IOutputCacheStore>("disk");
        var firstDisk = diskFirst.Shell.Services.GetRequiredKeyedService<IOutputCacheStore>("disk");
        await secondDisk.SetAsync("large-asset-entry", largePayload, ["large-tag"], TimeSpan.FromMinutes(5), Ct);
        Assert.Equal(largePayload, await firstDisk.GetAsync("large-asset-entry", Ct));
        await firstDisk.EvictByTagAsync("large-tag", Ct);
        Assert.Null(await secondDisk.GetAsync("large-asset-entry", Ct));

        Task<TestSite> CreateSharedAsync(SiteFactory f) => f.CreateAsync(plugins, null, null, null, true, Ct,
            hostServices: services => services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(
                (shell, _) => shell.AddSingleton<IOutputCacheStore>(sharedStore))));

        async Task SetStorageAsync(TestSite target, TestUsers targetUsers, string storage, int lifetime)
        {
            var res = await ApiClient.SendAsync(target, "PUT", Settings,
                new { enabled = true, lifetimeSeconds = lifetime, swrGraceSeconds = 0, storage }, targetUsers.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, res.StatusCode);
        }

        async Task SetDiskRulesAsync(string[] excludedPaths)
        {
            var saved = await ApiClient.SendAsync(diskFirst, "PUT", Settings,
                new { enabled = true, lifetimeSeconds = 120, swrGraceSeconds = 0, storage = "disk", excludedPaths }, diskUsers.Admin, cancellationToken: Ct);
            AssertSettings(saved, enabled: true, preset: "custom", lifetimeSeconds: 120);
            Assert.Equal("disk", ApiClient.Json(saved).GetProperty("settings").GetProperty("storage").GetString());
        }
    }

    [Fact]
    public async Task 插件公开页直通TurboCache_纯排除库零抖动_双层驱逐在途防回填_只读库限流与可选鉴权缓存()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:AuthCacheSeconds"] = "30",
            ["Api:RateLimits:WindowSeconds"] = "60",
            ["Api:RateLimits:WritePermitLimit"] = "2",
        }).Build();

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(TurboCachePlugin), typeof(PageCacheProbePlugin), typeof(ForumEchoPlugin)],
            null, null, null, true, Ct, configuration: configuration);
        var users = await TestUsers.CreateAsync(site, Ct);
        _ = await SeedAsync(site, "社区旁路文章");

        await using (var seedScope = site.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ForumEchoDbContext>();
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(Ct);
            db.Topics.AddRange(
                new ForumTopicRecord { Id = 1, Title = "初版主题" },
                new ForumTopicRecord { Id = 2, Title = "相邻主题" });
            await db.SaveChangesAsync(Ct);
        }

        var control = site.Shell.Services.GetRequiredService<ForumEchoControl>();
        var revision = site.Shell.Services.GetRequiredService<IPublicOutputRevision>();
        var invalidator = site.Shell.Services.GetRequiredService<IPublicPageCacheInvalidator>();

        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login",
            new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var authCookie = ApiClient.Cookie(login, "np_auth");
        var authHeaders = ApiClient.Headers(("Cookie", authCookie));

        // 0. 显式开启 Identity:AuthCacheSeconds=30：首次 1 条鉴权 SQL，次请求 0 条
        using (var counter = AuthSqlCounter.Begin())
        {
            var firstAuthed = await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, firstAuthed.StatusCode);
            Assert.Equal(1, counter.Count);

            counter.Reset();
            var secondAuthed = await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, secondAuthed.StatusCode);
            Assert.Equal(0, counter.Count);
        }

        // 1. 插件声明 Cacheable=true 的公开页直通 L2 + TurboCache L0，查询串 / Cacheable=false / 登录态安全回源
        var topic1Miss = await SendRawAsync(site, "/forum/topic/1");
        Assert.Equal(StatusCodes.Status200OK, topic1Miss.StatusCode);
        Assert.Contains("data-forum-marker=\"初版主题\"", Encoding.UTF8.GetString(topic1Miss.RawBytes), StringComparison.Ordinal);
        Assert.Equal(1, control.TopicRenderCount);

        var topic1Hit = await SendRawAsync(site, "/forum/topic/1");
        Assert.Equal(StatusCodes.Status200OK, topic1Hit.StatusCode);
        Assert.StartsWith("HIT-L0;", topic1Hit.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Contains("data-forum-marker=\"初版主题\"", Encoding.UTF8.GetString(topic1Hit.RawBytes), StringComparison.Ordinal);
        Assert.Equal(1, control.TopicRenderCount);

        // 登录更新 last_login_at / last_login_ip 不得推进公开输出版本号，也不得失效已预热的 L0 页面缓存
        var revisionBeforeLogin = await revision.ReadAsync(Ct);
        var reloginDuringL0 = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login",
            new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, reloginDuringL0.StatusCode);
        Assert.Equal(revisionBeforeLogin, await revision.ReadAsync(Ct));
        var topic1AfterLogin = await SendRawAsync(site, "/forum/topic/1");
        Assert.Equal(StatusCodes.Status200OK, topic1AfterLogin.StatusCode);
        Assert.StartsWith("HIT-L0;", topic1AfterLogin.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Equal(1, control.TopicRenderCount);

        var topic2Miss = await SendRawAsync(site, "/forum/topic/2");
        Assert.Equal(StatusCodes.Status200OK, topic2Miss.StatusCode);
        var articleMiss = await SendRawAsync(site, Article);
        Assert.Equal(StatusCodes.Status200OK, articleMiss.StatusCode);

        var withQuery1 = await SendRawAsync(site, "/forum/topic/1", queryString: "?page=2");
        var withQuery2 = await SendRawAsync(site, "/forum/topic/1", queryString: "?page=2");
        Assert.Equal(StatusCodes.Status200OK, withQuery1.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, withQuery2.StatusCode);
        Assert.Equal(4, control.TopicRenderCount);

        var priv1 = await SendRawAsync(site, "/forum/private");
        var priv2 = await SendRawAsync(site, "/forum/private");
        Assert.Equal(StatusCodes.Status200OK, priv1.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, priv2.StatusCode);
        Assert.Equal(2, control.PrivateRenderCount);

        // 调用 renderer 前设置自定义响应头的页面不得被 L2/L0 静默剥离响应头
        var noIndex1 = await SendRawAsync(site, "/forum/noindex");
        var noIndex2 = await SendRawAsync(site, "/forum/noindex");
        Assert.Equal("noindex", noIndex1.Headers["X-Robots-Tag"].ToString());
        Assert.Equal("noindex", noIndex2.Headers["X-Robots-Tag"].ToString());
        Assert.DoesNotContain("HIT-L0", noIndex2.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        var authedTopic = await SendRawAsync(site, "/forum/topic/1", ("Cookie", authCookie));
        Assert.Equal(StatusCodes.Status200OK, authedTopic.StatusCode);
        Assert.DoesNotContain("HIT-L0", authedTopic.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Equal(5, control.TopicRenderCount);

        // 2. 纯排除表插件上下文写入：不推进公开输出修订，也不抖动 LocalWriteSequence
        var seqBefore = revision.LocalWriteSequence;
        var revBefore = (await revision.ReadAsync(Ct)).Revision;
        await using (var writeScope = site.CreateScope())
        {
            var db = writeScope.ServiceProvider.GetRequiredService<ForumEchoDbContext>();
            var topic = await db.Topics.SingleAsync(static item => item.Id == 1, Ct);
            topic.Title = "新回复版本";
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(seqBefore, revision.LocalWriteSequence);
        Assert.Equal(revBefore, (await revision.ReadAsync(Ct)).Revision);

        // 回滚的公开表事务不得推进 LocalWriteSequence 或数据库公开版本；已提交的公开写入才推进。
        await using (var rollbackScope = site.CreateScope())
        {
            var coreDb = rollbackScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await using var rollbackTx = await coreDb.Database.BeginTransactionAsync(Ct);
            coreDb.Settings.Add(new SettingRecord { Key = "turbo.rollback.probe", Value = "{}" });
            await coreDb.SaveChangesAsync(Ct);
            await rollbackTx.RollbackAsync(Ct);
        }
        Assert.Equal(seqBefore, revision.LocalWriteSequence);
        Assert.Equal(revBefore, (await revision.ReadAsync(Ct)).Revision);

        var topic2StillHot = await SendRawAsync(site, "/forum/topic/2");
        Assert.StartsWith("HIT-L0;", topic2StillHot.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        var articleStillHot = await SendRawAsync(site, Article);
        Assert.StartsWith("HIT-L0;", articleStillHot.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        // 3. IPublicPageCacheInvalidator 按标签双层精准驱逐 L2 + L0，不影响相邻页
        await invalidator.InvalidateByTagAsync("forum:topic:1", Ct);
        var topic2Unaffected = await SendRawAsync(site, "/forum/topic/2");
        Assert.StartsWith("HIT-L0;", topic2Unaffected.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        var topic1Refreshed = await SendRawAsync(site, "/forum/topic/1");
        Assert.Contains("data-forum-marker=\"新回复版本\"", Encoding.UTF8.GetString(topic1Refreshed.RawBytes), StringComparison.Ordinal);
        var topic1HotAgain = await SendRawAsync(site, "/forum/topic/1");
        Assert.StartsWith("HIT-L0;", topic1HotAgain.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Contains("data-forum-marker=\"新回复版本\"", Encoding.UTF8.GetString(topic1HotAgain.RawBytes), StringComparison.Ordinal);

        // 4. 在途写栅栏：旧渲染途中发生写库 + 标签失效，旧渲染落盘不得污染 L2 或 L0
        await invalidator.InvalidateByTagAsync("forum:topic:1", Ct);
        var pause = control.PauseNextTopicRender();
        var inflightTask = SendRawAsync(site, "/forum/topic/1");
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await using (var raceScope = site.CreateScope())
        {
            var db = raceScope.ServiceProvider.GetRequiredService<ForumEchoDbContext>();
            var topic = await db.Topics.SingleAsync(static item => item.Id == 1, Ct);
            topic.Title = "并发后终版";
            await db.SaveChangesAsync(Ct);
        }
        await invalidator.InvalidateByTagAsync("forum:topic:1", Ct);
        pause.Resume.TrySetResult();

        var inflightResult = await inflightTask;
        Assert.Contains("data-forum-marker=\"新回复版本\"", Encoding.UTF8.GetString(inflightResult.RawBytes), StringComparison.Ordinal);

        var afterRace = await SendRawAsync(site, "/forum/topic/1");
        Assert.Contains("data-forum-marker=\"并发后终版\"", Encoding.UTF8.GetString(afterRace.RawBytes), StringComparison.Ordinal);

        // 5. TurboCache 后台整站清空也能通过策略默认标签一并清掉插件缓存页
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", Purge, user: users.Admin, cancellationToken: Ct)).StatusCode);
        var afterPurge = await SendRawAsync(site, "/forum/topic/1");
        Assert.DoesNotContain("HIT-L0", afterPurge.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        // 6. 插件只读副本 DbContext（无追踪查询 + 强约束禁止写入）与通用 API 限流（429 + Retry-After）
        await using (var readScope = site.CreateScope())
        {
            var readDb = readScope.ServiceProvider.GetRequiredService<ForumEchoReadOnlyDbContext>();
            Assert.Equal(QueryTrackingBehavior.NoTracking, readDb.ChangeTracker.QueryTrackingBehavior);
            var latest = await readDb.Topics.SingleAsync(static item => item.Id == 1, Ct);
            Assert.Equal("并发后终版", latest.Title);
            Assert.Empty(readDb.ChangeTracker.Entries());

            readDb.Topics.Add(new ForumTopicRecord { Id = 999, Title = "非法写入" });
            await Assert.ThrowsAsync<InvalidOperationException>(() => readDb.SaveChangesAsync(Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                readDb.Topics.Where(static item => item.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(static item => item.Title, "非法批量写"), Ct));
        }

        var pingPath = $"/api/{control.PluginId}/v1/ping";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, pingPath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, pingPath, cancellationToken: Ct)).StatusCode);
        var limited = await ApiClient.GetAsync(site, pingPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status429TooManyRequests, limited.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(limited.Headers.RetryAfter.ToString()));

        // 6b. ShellAuthSnapshotCache 开启时，显式锁定与解锁必须在零窗口内生效，且事务未提交/回滚不得污染缓存
        var authClock = factory.Fixture.Clock;
        var adminIdForLock = users.Admin.GetUserId()!.Value;
        using (var lockCacheCounter = AuthSqlCounter.Begin())
        {
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(0, lockCacheCounter.Count);

            await using (var lockScope = site.CreateScope())
            {
                Assert.True(await lockScope.ServiceProvider.GetRequiredService<IUserDirectory>().LockAsync(adminIdForLock, authClock.GetUtcNow().AddSeconds(30), Ct));
            }

            lockCacheCounter.Reset();
            Assert.Equal(StatusCodes.Status401Unauthorized,
                (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(1, lockCacheCounter.Count);

            // SaveBatchAsync 内解锁随后回滚：不得向 ShellAuthSnapshotCache 泄漏“已解锁”脏快照
            await using (var rollbackUnlockScope = site.CreateScope())
            {
                var rollbackDb = rollbackUnlockScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                var rollbackUsers = rollbackUnlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                await rollbackDb.SaveBatchAsync(async ct =>
                {
                    Assert.True(await rollbackUsers.UnlockAsync(adminIdForLock, ct));
                    return (false, true);
                }, Ct);
            }

            Assert.Equal(StatusCodes.Status401Unauthorized,
                (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);

            // 显式解锁提交后无需等待 30 秒缓存 TTL，立即恢复有效身份（用未发过注销响应的重新登录凭据）
            var preLockLogin = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login",
                new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status401Unauthorized, preLockLogin.StatusCode);

            await using (var unlockScope = site.CreateScope())
            {
                Assert.True(await unlockScope.ServiceProvider.GetRequiredService<IUserDirectory>().UnlockAsync(adminIdForLock, Ct));
            }

            Assert.Equal(StatusCodes.Status200OK,
                (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);

            // 缓存命中短时锁定快照时，推进假时钟超过截止时间也无需额外写库即可自动恢复
            await using (var shortLockScope = site.CreateScope())
            {
                Assert.True(await shortLockScope.ServiceProvider.GetRequiredService<IUserDirectory>().LockAsync(adminIdForLock, authClock.GetUtcNow().AddSeconds(5), Ct));
            }
            Assert.Equal(StatusCodes.Status401Unauthorized,
                (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);
            authClock.Advance(TimeSpan.FromSeconds(6));
            lockCacheCounter.Reset();
            Assert.Equal(StatusCodes.Status200OK,
                (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(0, lockCacheCounter.Count);
            await using (var clearScope = site.CreateScope())
            {
                Assert.True(await clearScope.ServiceProvider.GetRequiredService<IUserDirectory>().UnlockAsync(adminIdForLock, Ct));
            }
        }

        // 7. 直接通过 UserManager 更换安全戳（同后台「注销其他会话」）与改密均可本节点零窗口撤权（401）
        await using (var stampScope = site.CreateScope())
        {
            var userManager = stampScope.ServiceProvider.GetRequiredService<UserManager<UserRecord>>();
            var account = await userManager.FindByNameAsync("admin");
            Assert.NotNull(account);
            var stamped = await userManager.UpdateSecurityStampAsync(account);
            Assert.True(stamped.Succeeded);
        }

        Assert.Equal(StatusCodes.Status401Unauthorized,
            (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: authHeaders, cancellationToken: Ct)).StatusCode);

        var relogin = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login",
            new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, relogin.StatusCode);
        var freshHeaders = ApiClient.Headers(("Cookie", ApiClient.Cookie(relogin, "np_auth")));
        Assert.Equal(StatusCodes.Status200OK,
            (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: freshHeaders, cancellationToken: Ct)).StatusCode);

        await using (var revokeScope = site.CreateScope())
        {
            var directory = revokeScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var adminId = users.Admin.GetUserId()!.Value;
            var changed = await directory.SetPasswordAsync(adminId, "NewPass!999", Ct);
            Assert.NotNull(changed.User);
        }

        var revoked = await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: freshHeaders, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task 评论表单懒加载解锁文章L0缓存_草稿不误驱逐且减少新建SQL()
    {
        const string cspPolicy = "default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Themes:ContentSecurityPolicy"] = cspPolicy,
        }).Build();

        // 1. 块主题（twentytwentyfive）：开启评论 + 禁用嵌套（ThreadDepth=1）+ 严格 CSP，验证匿名文章页命中 L0 且零令牌/Cookie 泄露
        await using var blockFactory = new SiteFactory();
        await using var blockSite = await blockFactory.CreateAsync(
            [typeof(PostsPlugin), typeof(CommentsPlugin), typeof(SearchPlugin), typeof(TurboCachePlugin)],
            null,
            theme: "twentytwentyfive",
            themesPath: SiteFactory.BundledThemesPath,
            install: true,
            Ct,
            configuration: configuration);
        var blockUsers = await TestUsers.CreateAsync(blockSite, Ct);
        await using (var optScope = blockSite.CreateScope())
        {
            var options = optScope.ServiceProvider.GetRequiredService<ISiteOptions>();
            var discussion = await options.DiscussionAsync(Ct);
            await options.SaveDiscussionAsync(discussion with { AllowComments = true, Threaded = false, RequireLogin = false }, Ct);
        }

        var blockPost = await SeedAsync(blockSite, "评论缓存文章正文");

        var firstGet = await SendRawAsync(blockSite, Article);
        Assert.Equal(StatusCodes.Status200OK, firstGet.StatusCode);
        var firstHtml = Encoding.UTF8.GetString(firstGet.RawBytes);
        Assert.Contains("data-np-csrf-lazy=\"/api/v1/account/csrf\"", firstHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\" value=\"\"", firstHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-csrf-lazy", firstHtml, StringComparison.Ordinal);
        Assert.Contains("netpress.comment-reply", firstHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("np_csrf=", firstGet.Headers.SetCookie.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("no-store", firstGet.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);

        var secondGet = await SendRawAsync(blockSite, Article);
        Assert.Equal(StatusCodes.Status200OK, secondGet.StatusCode);
        Assert.StartsWith("HIT-L0;", secondGet.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("np_csrf=", secondGet.Headers.SetCookie.ToString(), StringComparison.Ordinal);
        var secondCsp = secondGet.Headers["Content-Security-Policy"].ToString();
        var secondNonce = System.Text.RegularExpressions.Regex.Match(secondCsp, "'nonce-([^']+)'").Groups[1].Value;
        Assert.False(string.IsNullOrWhiteSpace(secondNonce));
        var secondHtml = Encoding.UTF8.GetString(secondGet.RawBytes);
        Assert.Contains($"nonce=\"{secondNonce}\"", secondHtml, StringComparison.Ordinal);

        // 按需取令牌后向 /api/v1/comments/form 提交评论仍严格通过防伪校验
        var lazyCsrf = await ApiClient.GetAsync(blockSite, "/api/v1/account/csrf", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, lazyCsrf.StatusCode);
        var lazyCookie = ApiClient.Cookie(lazyCsrf, "np_csrf");
        var lazyToken = ApiClient.Json(lazyCsrf).GetProperty("token").GetString()!;
        var commentFields = new Dictionary<string, string>
        {
            ["contentId"] = blockPost.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["authorName"] = "缓存访客",
            ["authorEmail"] = "cached-guest@example.com",
            ["body"] = "懒加载防伪提交成功",
            ["returnUrl"] = Article,
            ["__RequestVerificationToken"] = lazyToken,
        };
        var submitted = await ApiClient.FormAsync(blockSite, "/api/v1/comments/form", commentFields, ApiClient.Headers(("Cookie", lazyCookie)), Ct);
        Assert.Equal(StatusCodes.Status302Found, submitted.StatusCode);

        // 登录态与带查询串请求仍走 SSR token + no-store，不命中 L0
        var login = await ApiClient.SendAsync(blockSite, "POST", "/api/v1/account/login",
            new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        var authCookie = ApiClient.Cookie(login, "np_auth");
        var authedGet = await SendRawAsync(blockSite, Article, ("Cookie", authCookie));
        Assert.Equal(StatusCodes.Status200OK, authedGet.StatusCode);
        Assert.DoesNotContain("HIT-L0", authedGet.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Contains("no-store", authedGet.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data-np-csrf-lazy", Encoding.UTF8.GetString(authedGet.RawBytes), StringComparison.Ordinal);

        var queryGet = await SendRawAsync(blockSite, Article, queryString: "?replytocom=1");
        Assert.Equal(StatusCodes.Status200OK, queryGet.StatusCode);
        Assert.DoesNotContain("HIT-L0", queryGet.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Contains("no-store", queryGet.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);

        // RequireLogin=true（mustLogIn）不输出表单，不应误写 no-store，仍可命中 L0
        await using (var optScope = blockSite.CreateScope())
        {
            var options = optScope.ServiceProvider.GetRequiredService<ISiteOptions>();
            var discussion = await options.DiscussionAsync(Ct);
            await options.SaveDiscussionAsync(discussion with { RequireLogin = true }, Ct);
        }
        var mustLogin1 = await SendRawAsync(blockSite, Article);
        Assert.DoesNotContain("no-store", mustLogin1.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);
        var mustLogin2 = await SendRawAsync(blockSite, Article);
        Assert.StartsWith("HIT-L0;", mustLogin2.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        // 2. 新建草稿减少冗余 SQL 且不触碰公开输出版本表，也不触发 TurboCache 广域驱逐或导致已缓存文章失效
        var engine = blockSite.Shell.Services.GetRequiredService<TurboEdgeEngine>();
        var snapshot = blockSite.Shell.Services.GetRequiredService<TurboSettingsSnapshot>();
        var pubRevision = blockSite.Shell.Services.GetRequiredService<IPublicOutputRevision>();
        var beforeDraftEvictions = engine.GetOverview(snapshot.Current).RecentInvalidations.Length;
        var beforeDraftVersion = await pubRevision.ReadAsync(Ct);
        using (var sqlCapture = SqlCommandCapture.Begin())
        {
            await using var writeScope = blockSite.CreateScope();
            var contents = writeScope.ServiceProvider.GetRequiredService<IContentStore>();
            var draft = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "草稿零冗余SQL",
                Status = ContentStatus.Draft,
                Body = BlockTree.FromText("草稿正文"),
            }, Ct);
            Assert.False(draft.Vetoed);
            Assert.DoesNotContain(sqlCapture.Commands, static sql =>
                sql.Contains("DELETE FROM \"content_revisions\"", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("OFFSET", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("DELETE FROM \"search_documents\"", StringComparison.OrdinalIgnoreCase)
                || sql.Contains(PublicOutputRevisionTables.Name, StringComparison.OrdinalIgnoreCase));

            // 草稿改待审（仍属内置非公开状态）也不驱逐全站标签、不推进公开输出版本，已缓存文章仍直接命中 L0
            var pending = await contents.SaveAsync(draft.Content!.ToDraft() with { Status = ContentStatus.Pending }, Ct);
            Assert.False(pending.Vetoed);
            Assert.Equal(beforeDraftEvictions, engine.GetOverview(snapshot.Current).RecentInvalidations.Length);
            Assert.Equal(beforeDraftVersion, await pubRevision.ReadAsync(Ct));
            var afterDraftHit = await SendRawAsync(blockSite, Article);
            Assert.StartsWith("HIT-L0;", afterDraftHit.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

            // 从已发布撤回为草稿必须删除 search_documents、严格推进公开输出版本并触发广域驱逐
            var unpublished = await contents.SaveAsync(blockPost.ToDraft() with { Status = ContentStatus.Draft }, Ct);
            Assert.False(unpublished.Vetoed);
            Assert.True(engine.GetOverview(snapshot.Current).RecentInvalidations.Length > beforeDraftEvictions);
            Assert.True((await pubRevision.ReadAsync(Ct)).ImmediateRevision > beforeDraftVersion.ImmediateRevision);
            var db = writeScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.False(await db.SearchDocuments.AsNoTracking().AnyAsync(d => d.ContentId == blockPost.Id, Ct));
        }

        // 3. 传统主题（aurora）：{% form 'comment' %} 同样走懒加载 CSRF 并命中 L0
        await using var classicFactory = new SiteFactory();
        await using var classicSite = await classicFactory.CreateAsync(
            [typeof(PostsPlugin), typeof(CommentsPlugin), typeof(TurboCachePlugin)],
            null,
            theme: "aurora",
            themesPath: null,
            install: true,
            Ct);
        _ = await SeedAsync(classicSite, "传统主题评论缓存正文");

        var classicFirst = await SendRawAsync(classicSite, Article);
        Assert.Equal(StatusCodes.Status200OK, classicFirst.StatusCode);
        var classicHtml = Encoding.UTF8.GetString(classicFirst.RawBytes);
        Assert.Contains("data-np-csrf-lazy=\"/api/v1/account/csrf\"", classicHtml, StringComparison.Ordinal);
        Assert.Contains("netpress.comment-reply", classicHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("np_csrf=", classicFirst.Headers.SetCookie.ToString(), StringComparison.Ordinal);

        var classicSecond = await SendRawAsync(classicSite, Article);
        Assert.Equal(StatusCodes.Status200OK, classicSecond.StatusCode);
        Assert.StartsWith("HIT-L0;", classicSecond.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        _ = blockUsers;
    }

    private static async Task<Content> SeedAsync(TestSite site, string title)
    {
        await using var scope = site.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
        {
            Slug = "cache-fixture",
            Title = title,
            Body = BlockTree.FromText("缓存正文"),
            Status = ContentStatus.Published,
        }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        return Assert.IsType<Content>(saved.Content);
    }

    private static Task<(int StatusCode, byte[] RawBytes, IHeaderDictionary Headers)> SendRawAsync(
        TestSite site, string path, params (string Name, string Value)[] headers) =>
        SendRawAsync(site, path, queryString: null, headers);

    private static async Task<(int StatusCode, byte[] RawBytes, IHeaderDictionary Headers)> SendRawAsync(
        TestSite site, string path, string? queryString, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new EmptyBodyFeature());
        context.Request.Method = HttpMethods.Get;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;
        if (!string.IsNullOrEmpty(queryString))
            context.Request.QueryString = new QueryString(queryString);
        foreach (var (name, value) in headers)
            context.Request.Headers[name] = value;

        using var body = new MemoryStream();
        context.Response.Body = body;
        var accessor = site.HostServices.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        accessor?.HttpContext = context;
        try
        {
            await new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost).InvokeAsync(context);
        }
        finally
        {
            accessor?.HttpContext = previous;
        }

        return (context.Response.StatusCode, body.ToArray(), context.Response.Headers);
    }

    private static void AssertSettings(TestResponse response, bool enabled, string preset, int lifetimeSeconds)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var json = ApiClient.Json(response);
        var settings = json.GetProperty("settings");
        Assert.Equal(enabled, settings.GetProperty("enabled").GetBoolean());
        Assert.Equal(preset, settings.GetProperty("preset").GetString());
        Assert.Equal(lifetimeSeconds, settings.GetProperty("lifetimeSeconds").GetInt32());
        Assert.True(json.GetProperty("canConfigure").GetBoolean());
        Assert.True(json.GetProperty("canPurge").GetBoolean());
    }

    private static int RenderCount(SiteFactory factory) => factory.Recorder.Events.Count(static item => item == "page-render");

    private static string RenderMarker(TestResponse response)
    {
        const string prefix = "<meta name=\"cache-render\" content=\"";
        var start = response.Body.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(start >= 0, "页面必须含实际渲染标记。");
        start += prefix.Length;
        return response.Body[start..response.Body.IndexOf('"', start)];
    }

    private sealed class RecordingCdnHttpSender : ITurboCdnHttpSender
    {
        public List<RecordedRequest> Requests { get; } = [];

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
                headers[header.Key] = string.Join(", ", header.Value);
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(request.Method.Method, request.RequestUri?.AbsoluteUri ?? "", headers, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"success\":true}") };
        }

        public sealed record RecordedRequest(string Method, string Url, Dictionary<string, string> Headers, string Body);
    }

    private sealed class EmptyBodyFeature : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => false;
    }

    /// <summary>登记可暂停渲染、首屏大图与延迟背景夹具以测试 CWV 与并发行为。</summary>
    public sealed class ScenarioPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton<ScenarioControl>();

        public override void Configure(IShellBuilder shell)
        {
            shell.Hooks.FilterAsync(RenderHooks.Head, static async (html, _, context) =>
            {
                var pause = context.Services.GetRequiredService<ScenarioControl>().TakePause();
                if (pause is not null)
                {
                    pause.Entered.TrySetResult();
                    await pause.Resume.Task.WaitAsync(context.CancellationToken);
                }
                return html;
            }, id: "pause-render");

            shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, _) => ValueTask.FromResult(new Html(
                html.Value +
                "<img src=\"/hero.jpg\" alt=\"hero\"><img src=\"/second.jpg\" alt=\"second\"><img src=\"/third.jpg\" alt=\"third\">" +
                "<div style=\"background-image:url('/bg.jpg')\">   <span>  lazy  </span>   </div>")), id: "cwv-sample");
        }
    }

    public sealed class ScenarioControl
    {
        private RenderPause? _pause;

        internal RenderPause PauseNextRender()
        {
            var pause = new RenderPause();
            Interlocked.Exchange(ref _pause, pause);
            return pause;
        }

        internal RenderPause? TakePause() => Interlocked.Exchange(ref _pause, null);
    }

    internal sealed class RenderPause
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class SharedPageStore : IOutputCacheStore
    {
        private readonly ConcurrentDictionary<string, (byte[] Value, string[] Tags)> _entries = new(StringComparer.Ordinal);

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_entries.TryGetValue(key, out var entry) ? entry.Value : null);

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            _entries[key] = (value, tags ?? []);
            return ValueTask.CompletedTask;
        }

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
        {
            foreach (var entry in _entries)
            {
                if (entry.Value.Tags.Contains(tag, StringComparer.Ordinal))
                    _entries.TryRemove(entry.Key, out _);
            }
            return ValueTask.CompletedTask;
        }
    }

    public sealed class ForumTopicRecord
    {
        public long Id { get; set; }

        public string Title { get; set; } = "";
    }

    public sealed class ForumEchoDbContext(DbContextOptions<ForumEchoDbContext> options) : PluginDbContext(options)
    {
        public DbSet<ForumTopicRecord> Topics => Set<ForumTopicRecord>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<ForumTopicRecord>(entity =>
            {
                entity.ToTable("plugin_forum_topics");
                entity.HasKey(static item => item.Id);
                entity.ExcludeFromPublicOutputRevision();
            });
        }
    }

    public sealed class ForumEchoReadOnlyDbContext(DbContextOptions<ForumEchoReadOnlyDbContext> options) : PluginDbContext(options)
    {
        public DbSet<ForumTopicRecord> Topics => Set<ForumTopicRecord>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<ForumTopicRecord>(entity =>
            {
                entity.ToTable("plugin_forum_topics");
                entity.HasKey(static item => item.Id);
                entity.ExcludeFromPublicOutputRevision();
            });
        }
    }

    public sealed class ForumEchoControl
    {
        private int _topicRenderCount;
        private int _privateRenderCount;
        private RenderPause? _pause;

        public string PluginId { get; set; } = "";

        public int TopicRenderCount => Volatile.Read(ref _topicRenderCount);

        public int PrivateRenderCount => Volatile.Read(ref _privateRenderCount);

        public void IncrementTopicRender() => Interlocked.Increment(ref _topicRenderCount);

        public void IncrementPrivateRender() => Interlocked.Increment(ref _privateRenderCount);

        internal RenderPause PauseNextTopicRender()
        {
            var pause = new RenderPause();
            Interlocked.Exchange(ref _pause, pause);
            return pause;
        }

        internal RenderPause? TakePause() => Interlocked.Exchange(ref _pause, null);
    }

    /// <summary>模拟社区/论坛插件：自定义表全排除、公开页直通 TurboCache、只读副本上下文与通用限流端点。</summary>
    public sealed class ForumEchoPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddSingleton(new ForumEchoControl { PluginId = context.Id });
            services.AddPluginDbContext<ForumEchoDbContext>(context);
            services.AddPluginReadOnlyDbContext<ForumEchoReadOnlyDbContext>(context);
        }

        public override void Configure(IShellBuilder shell)
        {
            shell.Api.Map("v1", static group =>
            {
                group.MapGet("/ping", static () => Results.Ok(new { ok = true }))
                    .RequireRateLimit(ApiRateLimitPolicies.Write);
            });

            shell.Hooks.Takeover(RequestHooks.Starting, static (http, _) =>
            {
                var path = http.Request.Path.Value ?? "";
                if (path.StartsWith("/forum/topic/", StringComparison.Ordinal)
                    && long.TryParse(path["/forum/topic/".Length..], out var topicId))
                {
                    return ValueTask.FromResult(Takeover.Handled<IResult>(new ForumTopicResult(topicId)));
                }

                if (string.Equals(path, "/forum/private", StringComparison.Ordinal))
                {
                    return ValueTask.FromResult(Takeover.Handled<IResult>(new ForumPrivateResult()));
                }

                if (string.Equals(path, "/forum/noindex", StringComparison.Ordinal))
                {
                    return ValueTask.FromResult(Takeover.Handled<IResult>(new ForumNoIndexResult()));
                }

                return ValueTask.FromResult(Takeover.Unhandled<IResult>());
            }, id: "forum-pages");

            shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, context) =>
            {
                var http = context.Services.GetService<IHttpContextAccessor>()?.HttpContext;
                if (http?.Items.TryGetValue("forum.marker", out var marker) == true && marker is string text)
                {
                    return ValueTask.FromResult(new Html(html.Value + $"<div data-forum-marker=\"{text}\"></div>"));
                }

                return ValueTask.FromResult(html);
            }, id: "forum-marker");
        }

        private sealed class ForumTopicResult(long topicId) : IResult
        {
            public async Task ExecuteAsync(HttpContext httpContext)
            {
                var services = httpContext.RequestServices;
                var control = services.GetRequiredService<ForumEchoControl>();
                var renderer = services.GetRequiredService<IPageRenderer>();
                // 需回填共享公开页面缓存的渲染从主库无追踪读取，避免受只读副本复制延迟影响。
                var primaryDb = services.GetRequiredService<ForumEchoDbContext>();
                var topic = await primaryDb.Topics.AsNoTracking().SingleOrDefaultAsync(item => item.Id == topicId, httpContext.RequestAborted);
                var title = topic?.Title ?? "missing";
                if (control.TakePause() is { } pause)
                {
                    pause.Entered.TrySetResult();
                    await pause.Resume.Task.WaitAsync(httpContext.RequestAborted);
                }

                httpContext.Items["forum.marker"] = title;
                control.IncrementTopicRender();
                await renderer.RenderCustomPageAsync(
                    httpContext,
                    "index",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["topicTitle"] = title },
                    new PageRenderOptions
                    {
                        Cacheable = true,
                        CacheTags = [$"forum:topic:{topicId}", "forum:all"],
                    },
                    httpContext.RequestAborted);
            }
        }

        private sealed class ForumPrivateResult : IResult
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                var services = httpContext.RequestServices;
                var control = services.GetRequiredService<ForumEchoControl>();
                var renderer = services.GetRequiredService<IPageRenderer>();
                httpContext.Items["forum.marker"] = "private";
                control.IncrementPrivateRender();
                return renderer.RenderCustomPageAsync(
                    httpContext,
                    "index",
                    new Dictionary<string, object?>(StringComparer.Ordinal),
                    new PageRenderOptions { Cacheable = false },
                    httpContext.RequestAborted);
            }
        }

        private sealed class ForumNoIndexResult : IResult
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                var renderer = httpContext.RequestServices.GetRequiredService<IPageRenderer>();
                httpContext.Response.Headers["X-Robots-Tag"] = "noindex";
                httpContext.Items["forum.marker"] = "noindex";
                return renderer.RenderCustomPageAsync(
                    httpContext,
                    "index",
                    new Dictionary<string, object?>(StringComparer.Ordinal),
                    new PageRenderOptions { Cacheable = true, CacheTags = ["forum:noindex"] },
                    httpContext.RequestAborted);
            }
        }
    }

    private sealed class AuthSqlCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<AuthSqlCounter?> Active = new();
        private readonly AuthSqlCounter? _previous;
        private readonly List<IDisposable> _subscriptions = [];
        private int _count;

        private AuthSqlCounter()
        {
            _previous = Active.Value;
            Active.Value = this;
        }

        public int Count => Volatile.Read(ref _count);

        public static AuthSqlCounter Begin()
        {
            var counter = new AuthSqlCounter();
            counter._subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(counter));
            return counter;
        }

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public void OnNext(DiagnosticListener value)
        {
            if (string.Equals(value.Name, DbLoggerCategory.Name, StringComparison.Ordinal))
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (ReferenceEquals(Active.Value, this)
                && string.Equals(value.Key, RelationalEventId.CommandExecuting.Name, StringComparison.Ordinal)
                && value.Value is CommandEventData data
                && data.Command.CommandText.Contains("users", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void OnError(Exception error) { }

        public void OnCompleted() { }

        public void Dispose()
        {
            Active.Value = _previous;
            foreach (var sub in _subscriptions)
                sub.Dispose();
        }
    }

    private sealed class SqlCommandCapture : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<SqlCommandCapture?> Active = new();
        private readonly SqlCommandCapture? _previous;
        private readonly List<IDisposable> _subscriptions = [];
        private readonly ConcurrentQueue<string> _commands = new();

        private SqlCommandCapture()
        {
            _previous = Active.Value;
            Active.Value = this;
        }

        public IEnumerable<string> Commands => _commands;

        public static SqlCommandCapture Begin()
        {
            var capture = new SqlCommandCapture();
            capture._subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(capture));
            return capture;
        }

        public void OnNext(DiagnosticListener value)
        {
            if (string.Equals(value.Name, DbLoggerCategory.Name, StringComparison.Ordinal))
                _subscriptions.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (ReferenceEquals(Active.Value, this)
                && string.Equals(value.Key, RelationalEventId.CommandExecuting.Name, StringComparison.Ordinal)
                && value.Value is CommandEventData data)
            {
                _commands.Enqueue(data.Command.CommandText);
            }
        }

        public void OnError(Exception error) { }

        public void OnCompleted() { }

        public void Dispose()
        {
            Active.Value = _previous;
            foreach (var sub in _subscriptions)
                sub.Dispose();
        }
    }
}
