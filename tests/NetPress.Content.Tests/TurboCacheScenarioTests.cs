using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Blocks;
using NetPress.Data.Sqlite;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Plugins.TurboCache;
using NetPress.Rendering;
using NetPress.Testing;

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
        Assert.True(ApiClient.Json(warmed).GetProperty("warmed").GetInt32() >= 2);
        var afterWarmRender = RenderCount(factory);
        Assert.True(afterWarmRender >= rendered + 2);
        Assert.Equal(RenderMarker(await PageAsync("/")), RenderMarker(await PageAsync("/")));
        Assert.Equal(RenderMarker(await PageAsync(Article)), RenderMarker(await PageAsync(Article)));
        Assert.Equal(afterWarmRender, RenderCount(factory));

        // 11. 停用开关与卸载插件后彻底旁路且接口 404
        var disabled = await ApiClient.SendAsync(site, "PUT", Settings, new { enabled = false }, headers: admin, cancellationToken: Ct);
        AssertSettings(disabled, enabled: false, preset: "custom", lifetimeSeconds: 3600);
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

    private static async Task<(int StatusCode, byte[] RawBytes, IHeaderDictionary Headers)> SendRawAsync(
        TestSite site, string path, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new EmptyBodyFeature());
        context.Request.Method = HttpMethods.Get;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;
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
}
