using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using NetPress.Api;
using NetPress.Assets;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Plugins.WebMonitor;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>后台全局资源钩子（AdminHooks.Assets）与 Web Monitor 前端监控插件（netpress.web-monitor）综合场景测试。</summary>
public sealed partial class WebMonitorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 前端监控与后台全局资源钩子完整场景()
    {
        var dynamicRoot = Path.Combine(Path.GetTempPath(), "netpress-tests", "wm-unload-" + Guid.NewGuid().ToString("N"));
        var dynamicDevDir = Path.Combine(dynamicRoot, "dev");
        var dynamicShadowDir = Path.Combine(dynamicRoot, "shadow");
        StageCollectibleQueryMonitor(Path.Combine(dynamicDevDir, "query-monitor"));
        var platformRefs = PlatformReferences();
        StageCollectibleAlcProbe(Path.Combine(dynamicDevDir, "alc-probe"), platformRefs);
        StageCollectibleBadRateLimit(Path.Combine(dynamicDevDir, "bad-rate-limit"), platformRefs);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Themes:ContentSecurityPolicy"] = "default-src 'self'; script-src 'nonce-{nonce}'; style-src 'self' 'nonce-{nonce}'",
            ["Api:RateLimits:WindowSeconds"] = "60",
            ["Api:RateLimits:WritePermitLimit"] = "2",
        }).Build();

        try
        {
            await using var site = await AdminSite.CreateAsync(
                [typeof(PostsPlugin), typeof(WebMonitorPlugin), typeof(AssetSanitizationPlugin)],
                themesPath: AdminSite.ThemesPath,
                theme: "aurora",
                cancellationToken: Ct,
                hostServices: services =>
                {
                    services.AddSingleton<IHostEnvironment>(new HostingEnvironment
                    {
                        EnvironmentName = Environments.Production,
                        ApplicationName = "NetPress.Admin.Tests",
                        ContentRootPath = AppContext.BaseDirectory,
                        ContentRootFileProvider = new PhysicalFileProvider(AppContext.BaseDirectory),
                    });
                    services.AddSingleton(new AdminOptions
                    {
                        ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'nonce-{nonce}'",
                    });
                    services.Configure<PluginOptions>(options =>
                    {
                        options.DevPaths.Add(dynamicDevDir);
                        options.ShadowCopyDirectory = dynamicShadowDir;
                        options.WatchDevPaths = false;
                    });
                },
                configuration: configuration);

            // 1. AdminHooks.Assets 安全过滤：只放行合法同源路径与 data-* 属性，样式与脚本均携带同一请求 CSP nonce；未登录请求不注入。
            var loginHtml = await site.GetAsync("/admin/login", user: null, Ct);
            Assert.DoesNotContain("/_wm_test/safe.js", loginHtml.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("monitor.js", loginHtml.Body, StringComparison.Ordinal);

            var adminBefore = await site.GetAsync("/admin", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, adminBefore.StatusCode);
            Assert.Contains("href=\"/_wm_test/safe.css\"", adminBefore.Body, StringComparison.Ordinal);
            Assert.Contains("src=\"/_wm_test/safe.js\"", adminBefore.Body, StringComparison.Ordinal);
            Assert.Contains("data-wm-ok=\"yes\"", adminBefore.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("https://evil.example/", adminBefore.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("//evil.example/", adminBefore.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("/../escape.js", adminBefore.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("%2e%2e", adminBefore.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("missing-plugin-id.js", adminBefore.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("onload=", adminBefore.Body, StringComparison.Ordinal);
            Assert.Equal(1, SafeJsPattern().Count(adminBefore.Body));

            var cspHeader = adminBefore.Headers.ContentSecurityPolicy.ToString();
            var cspNonceMatch = CspNoncePattern().Match(cspHeader);
            Assert.True(cspNonceMatch.Success, "响应头应带 CSP nonce");
            var expectedNonce = cspNonceMatch.Groups[1].Value;

            var styleMatch = StyleNoncePattern().Match(adminBefore.Body);
            Assert.True(styleMatch.Success, "通过 AdminHooks.Assets 注入的样式表必须携带本次请求的 CSP nonce");
            Assert.Equal(expectedNonce, styleMatch.Groups[1].Value);

            var scriptMatch = ScriptNoncePattern().Match(adminBefore.Body);
            Assert.True(scriptMatch.Success, "通过 AdminHooks.Assets 注入的脚本必须携带本次请求的 CSP nonce");
            Assert.Equal(expectedNonce, scriptMatch.Groups[1].Value);

            // 2. 非 Development 环境默认暂停：不会向后台或前台注入监控脚本。
            Assert.DoesNotContain("data-np-wm=\"admin\"", adminBefore.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("/monitor.js", adminBefore.Body, StringComparison.Ordinal);
            var homeBefore = await site.GetAsync("/", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, homeBefore.StatusCode);
            Assert.DoesNotContain("data-np-wm=\"frontend\"", homeBefore.Body, StringComparison.Ordinal);

            // 3. 权限隔离：无 web-monitor:use 能力的编辑无法读取或修改配置，也无法访问设置页。
            var editorApi = await site.GetAsync("/api/netpress.web-monitor/v1/settings", site.Editor, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, editorApi.StatusCode);
            var editorPage = await site.GetAsync("/admin/web-monitor", site.Editor, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, editorPage.StatusCode);

            // 4. 管理员读取配置、保存并校验阈值收敛、非法 JSON 400 与乐观并发 409。
            var initialApi = await site.GetAsync("/api/netpress.web-monitor/v1/settings", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, initialApi.StatusCode);
            var initialState = JsonSerializer.Deserialize(initialApi.Body, WebMonitorJsonContext.Default.WebMonitorSettingsResponse);
            Assert.NotNull(initialState);
            Assert.False(initialState.IsDevelopment);
            Assert.False(initialState.EffectiveActive);
            Assert.Equal(1, initialState.Settings.Version);

            var badJsonResp = await site.Site.SendAsync(new TestRequest("/api/netpress.web-monitor/v1/settings")
            {
                Method = "PUT",
                User = site.Admin,
                Body = "{not-json",
                ContentType = "application/json",
            }, Ct);
            Assert.Equal(StatusCodes.Status400BadRequest, badJsonResp.StatusCode);

            var updatePayload = JsonSerializer.Serialize(new WebMonitorSettingsUpdateRequest
            {
                ExpectedVersion = 1,
                Enabled = true,
                AllowInProduction = true,
                EnableAdmin = true,
                EnableFrontend = true,
                MonitorInteractions = true,
                MonitorNpuiContract = true,
                MonitorLayout = true,
                MonitorRuntime = true,
                ShowFloatingBadge = true,
                InteractionWarnMs = 5,     // 低于下限，应收敛至 30
                SlowRequestMs = 99999,     // 高于上限，应收敛至 10000
            }, WebMonitorJsonContext.Default.WebMonitorSettingsUpdateRequest);

            var savedResp = await site.Site.SendAsync(new TestRequest("/api/netpress.web-monitor/v1/settings")
            {
                Method = "PUT",
                User = site.Admin,
                Body = updatePayload,
                ContentType = "application/json",
            }, Ct);
            Assert.Equal(StatusCodes.Status200OK, savedResp.StatusCode);
            var savedState = JsonSerializer.Deserialize(savedResp.Body, WebMonitorJsonContext.Default.WebMonitorSettingsResponse);
            Assert.NotNull(savedState);
            Assert.True(savedState.EffectiveActive);
            Assert.Equal(2, savedState.Settings.Version);
            Assert.Equal(30, savedState.Settings.InteractionWarnMs);
            Assert.Equal(10000, savedState.Settings.SlowRequestMs);

            // 旧版本并发提交返回 409
            var conflictResp = await site.Site.SendAsync(new TestRequest("/api/netpress.web-monitor/v1/settings")
            {
                Method = "PUT",
                User = site.Admin,
                Body = updatePayload,
                ContentType = "application/json",
            }, Ct);
            Assert.Equal(StatusCodes.Status409Conflict, conflictResp.StatusCode);

            // 5. 激活后：管理员在后台页与设置页拿到监控样式与带 nonce 的脚本，普通编辑仍不注入。
            var adminAfter = await site.GetAsync("/admin/web-monitor", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, adminAfter.StatusCode);
            Assert.Contains("/monitor.css\"", adminAfter.Body, StringComparison.Ordinal);
            Assert.Contains("/monitor.js\"", adminAfter.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-wm=\"admin\"", adminAfter.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-wm-interaction-ms=\"30\"", adminAfter.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-wm-slow-ms=\"10000\"", adminAfter.Body, StringComparison.Ordinal);

            var editorAdmin = await site.GetAsync("/admin", site.Editor, Ct);
            Assert.Equal(StatusCodes.Status200OK, editorAdmin.StatusCode);
            Assert.DoesNotContain("data-np-wm=\"admin\"", editorAdmin.Body, StringComparison.Ordinal);

            // 6. 激活后：管理员访问前台主题页拿到前台监控与 marker，输出受严格 CSP 保护的同源模块 nonce 且声明 private, no-store；匿名访客与普通编辑零注入。
            var homeAdmin = await site.GetAsync("/", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, homeAdmin.StatusCode);
            Assert.Contains("/monitor.css", homeAdmin.Body, StringComparison.Ordinal);
            Assert.Contains("/monitor.js", homeAdmin.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-wm=\"frontend\"", homeAdmin.Body, StringComparison.Ordinal);
            var homeAdminCacheControl = homeAdmin.Headers.CacheControl.ToString();
            Assert.Contains("private", homeAdminCacheControl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no-store", homeAdminCacheControl, StringComparison.OrdinalIgnoreCase);
            var frontCspMatch = CspNoncePattern().Match(homeAdmin.Headers.ContentSecurityPolicy.ToString());
            Assert.True(frontCspMatch.Success, "前台主题页应带严格 CSP nonce");
            var frontModuleMatch = FrontendMonitorScriptPattern().Match(homeAdmin.Body);
            Assert.True(frontModuleMatch.Success, "前台模块脚本应携带与 CSP 头一致的 nonce");
            Assert.Equal(frontCspMatch.Groups[1].Value, frontModuleMatch.Groups[1].Value);

            var homeAnon = await site.GetAsync("/", user: null, Ct);
            Assert.Equal(StatusCodes.Status200OK, homeAnon.StatusCode);
            Assert.DoesNotContain("/monitor.js", homeAnon.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("data-np-wm", homeAnon.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("no-store", homeAnon.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);

            var homeEditor = await site.GetAsync("/", site.Editor, Ct);
            Assert.Equal(StatusCodes.Status200OK, homeEditor.StatusCode);
            Assert.DoesNotContain("/monitor.js", homeEditor.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("data-np-wm", homeEditor.Body, StringComparison.Ordinal);

            // 7. 关闭总开关后立即停止注入；同时验证 Development 与配置放行判定逻辑。
            var disablePayload = JsonSerializer.Serialize(new WebMonitorSettingsUpdateRequest
            {
                ExpectedVersion = 2,
                Enabled = false,
                AllowInProduction = true,
                EnableAdmin = true,
                EnableFrontend = true,
            }, WebMonitorJsonContext.Default.WebMonitorSettingsUpdateRequest);
            var disabledResp = await site.Site.SendAsync(new TestRequest("/api/netpress.web-monitor/v1/settings")
            {
                Method = "PUT",
                User = site.Admin,
                Body = disablePayload,
                ContentType = "application/json",
            }, Ct);
            Assert.Equal(StatusCodes.Status200OK, disabledResp.StatusCode);

            var adminDisabled = await site.GetAsync("/admin", site.Admin, Ct);
            Assert.DoesNotContain("data-np-wm=\"admin\"", adminDisabled.Body, StringComparison.Ordinal);
            var homeDisabled = await site.GetAsync("/", site.Admin, Ct);
            Assert.DoesNotContain("data-np-wm=\"frontend\"", homeDisabled.Body, StringComparison.Ordinal);

            Assert.True(WebMonitorSettings.IsEffectiveActive(new WebMonitorSettings { Enabled = true, AllowInProduction = false }, isDevelopment: true, configAllowsProduction: false));
            Assert.True(WebMonitorSettings.IsEffectiveActive(new WebMonitorSettings { Enabled = true, AllowInProduction = false }, isDevelopment: false, configAllowsProduction: true));
            Assert.False(WebMonitorSettings.IsEffectiveActive(new WebMonitorSettings { Enabled = true, AllowInProduction = false }, isDevelopment: false, configAllowsProduction: false));

            // 8. 完整站点动态插件热重载卸载回归：同时验证真实限流定时器 + GlobalLimiter、双 ParameterBindingMethodCache（Minimal API + OpenAPI）、
            // ShellApplicationLifetime 退役通知顺序、无延时确定性回收，以及未知限流策略 fail-closed 拦截。
            var (oldShell, oldServices, oldRateLimiter, lifetimeEvents) = await ExerciseAndUnloadCollectiblePluginsAsync(site, Ct);
            await Task.Yield();

            Assert.Equal(["stopping", "stopped"], lifetimeEvents);
            if (site.Site.HostServices.GetService<IHostApplicationLifetime>() is { } hostLifetime)
            {
                Assert.False(hostLifetime.ApplicationStopping.IsCancellationRequested, "Shell 退役不应取消宿主生命周期");
            }

            var loader = site.Site.HostServices.GetRequiredService<PluginLoader>();
            for (var i = 0; i < 20 && (oldShell.IsAlive || oldServices.IsAlive || oldRateLimiter.IsAlive || loader.Diagnostics().Unloaded.Any(static u => u.IsAlive)); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                // .NET 分层编译（Tiered Compilation）后台升级计时器可能短暂持有已卸载程序集的 MethodDesc 约 30ms；仅在仍存活时做有界退避。
                if (i >= 2 && (oldShell.IsAlive || oldServices.IsAlive || oldRateLimiter.IsAlive || loader.Diagnostics().Unloaded.Any(static u => u.IsAlive)))
                {
                    await Task.Delay(25, Ct);
                }
            }

            var loaderDiag = loader.Diagnostics();
            Assert.False(oldShell.IsAlive, "停用动态插件后旧 ShellContext 仍被引用，未能回收");
            Assert.False(oldServices.IsAlive, "停用动态插件后旧 Shell ServiceProvider 仍被引用，未能回收");
            Assert.False(oldRateLimiter.IsAlive, "停用动态插件后旧 ShellRateLimiter 仍被引用，未能回收");
            Assert.Contains(loaderDiag.Unloaded, static u => u.Name.StartsWith("plugin:netpress.query-monitor@", StringComparison.Ordinal));
            Assert.Contains(loaderDiag.Unloaded, static u => u.Name.StartsWith("plugin:test.alc-probe@", StringComparison.Ordinal));
            Assert.All(loaderDiag.Unloaded, static u => Assert.False(u.IsAlive, $"已卸载插件上下文 {u.Name} 在 20 轮 GC 后仍未回收"));
            Assert.Equal(0, loaderDiag.CountLeaked(TimeProvider.System.GetUtcNow(), TimeSpan.Zero));

            // 9. Fail-closed 限流校验：插件声明未注册策略名时在 Shell 构建期直接拒绝，原服务 Shell 保持不受影响。
            var badPlugin = Assert.Single(site.Site.Catalog.Plugins, static p => p.Id == "test.bad-rate-limit");
            var currentDescriptor = site.Site.Shell.Descriptor;
            var badDescriptor = currentDescriptor with
            {
                Version = currentDescriptor.Version + 1,
                Plugins = [.. currentDescriptor.Plugins, new PluginRef(badPlugin.Id, badPlugin.Version)],
            };
            var badResult = await site.Site.ShellHost.ReloadAsync(badDescriptor, Ct);
            Assert.False(badResult.Succeeded);
            Assert.NotNull(badResult.Error);
            Assert.Equal(ShellBuildStep.Configure, badResult.Error.Step);
            Assert.Contains("unknown.policy", badResult.Error.Message, StringComparison.Ordinal);

            var stillServing = await site.GetAsync("/admin", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, stillServing.StatusCode);
        }
        finally
        {
            TryDeleteDirectory(dynamicRoot);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Shell, WeakReference Services, WeakReference RateLimiter, List<string> LifetimeEvents)> ExerciseAndUnloadCollectiblePluginsAsync(AdminSite site, CancellationToken cancellationToken)
    {
        await site.Site.Catalog.RefreshAsync(cancellationToken);
        var qm = Assert.Single(site.Site.Catalog.Plugins, static p => p.Id == "netpress.query-monitor");
        var probe = Assert.Single(site.Site.Catalog.Plugins, static p => p.Id == "test.alc-probe");

        var baseDescriptor = site.Site.Shell.Descriptor;
        var enabledDescriptor = baseDescriptor with
        {
            Version = baseDescriptor.Version + 1,
            Plugins = [.. baseDescriptor.Plugins, new PluginRef(qm.Id, qm.Version), new PluginRef(probe.Id, probe.Version)],
        };
        var enableResult = await site.Site.ShellHost.ReloadAsync(enabledDescriptor, cancellationToken);
        Assert.True(enableResult.Succeeded, enableResult.Error?.Message);
        if (enableResult.Retirement is { } firstRetire)
        {
            await firstRetire;
        }

        Assert.Contains(site.Site.Shell.Plugins, static p => p.Context.Id == "netpress.query-monitor" && p.Loaded.IsCollectible);
        Assert.Contains(site.Site.Shell.Plugins, static p => p.Context.Id == "test.alc-probe" && p.Loaded.IsCollectible);

        var rateLimiterType = typeof(ApiOptions).Assembly.GetType("NetPress.Api.ShellRateLimiter", throwOnError: true)!;
        var oldShell = new WeakReference(site.Site.Shell);
        var oldServices = new WeakReference(site.Site.Shell.Services);
        var oldRateLimiter = new WeakReference(site.Site.Shell.Services.GetRequiredService(rateLimiterType));

        var lifetimeEvents = new List<string>();
        var shellLifetime = site.Site.Shell.Services.GetRequiredService<IHostApplicationLifetime>();
        shellLifetime.ApplicationStopping.Register(() => lifetimeEvents.Add("stopping"));
        shellLifetime.ApplicationStopped.Register(() => lifetimeEvents.Add("stopped"));

        // 触发 QueryMonitor 端点与后台页、OpenAPI 文档生成（Mvc.Abstractions PBMC）与插件 DTO 写限流（Http.Extensions PBMC + 定时器）。
        var qmApi = await site.GetAsync("/api/netpress.query-monitor/v1/requests", site.Admin, cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, qmApi.StatusCode);
        var qmPage = await site.GetAsync("/admin/query-monitor", site.Admin, cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, qmPage.StatusCode);

        var openApi = await site.GetAsync("/api/openapi/v1.json", site.Admin, cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, openApi.StatusCode);
        Assert.Contains("/api/test.alc-probe/v1/echo", openApi.Body, StringComparison.Ordinal);

        for (var i = 0; i < 2; i++)
        {
            var okEcho = await site.Site.SendAsync(new TestRequest("/api/test.alc-probe/v1/echo")
            {
                Method = "POST",
                User = site.Admin,
                Body = "{\"text\":\"hello\"}",
                ContentType = "application/json",
            }, cancellationToken);
            Assert.Equal(StatusCodes.Status200OK, okEcho.StatusCode);
            Assert.Equal("hello", okEcho.Body);
        }

        var throttledEcho = await site.Site.SendAsync(new TestRequest("/api/test.alc-probe/v1/echo")
        {
            Method = "POST",
            User = site.Admin,
            Body = "{\"text\":\"hello\"}",
            ContentType = "application/json",
        }, cancellationToken);
        Assert.Equal(StatusCodes.Status429TooManyRequests, throttledEcho.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(throttledEcho.Headers.RetryAfter.ToString()));

        // 验证 RateLimiterOptions.GlobalLimiter 对无端点限流策略的前台主题路由同样生效。
        var globalHeaders = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Test-Global-Limit"] = "1" };
        var globalFirst = await site.GetAsync("/", user: null, globalHeaders, cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, globalFirst.StatusCode);
        var globalSecond = await site.GetAsync("/", user: null, globalHeaders, cancellationToken);
        Assert.Equal(StatusCodes.Status429TooManyRequests, globalSecond.StatusCode);

        var disabledDescriptor = baseDescriptor with { Version = enabledDescriptor.Version + 1 };
        var disableResult = await site.Site.ShellHost.ReloadAsync(disabledDescriptor, cancellationToken);
        Assert.True(disableResult.Succeeded, disableResult.Error?.Message);
        if (disableResult.Retirement is { } secondRetire)
        {
            await secondRetire;
        }

        return (oldShell, oldServices, oldRateLimiter, lifetimeEvents);
    }

    private static void StageCollectibleAlcProbe(string targetDirectory, IReadOnlyList<MetadataReference> references)
    {
        Directory.CreateDirectory(targetDirectory);
        const string source = """
            using System;
            using System.Threading.RateLimiting;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.RateLimiting;
            using Microsoft.Extensions.DependencyInjection;
            using NetPress;
            using NetPress.Api;

            [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Test.AlcProbe.AlcProbePlugin))]

            namespace Test.AlcProbe;

            public sealed class EchoPayload
            {
                public string Text { get; set; } = string.Empty;
            }

            public sealed class AlcProbePlugin : Plugin
            {
                public override void ConfigureServices(IServiceCollection services, PluginContext context)
                {
                    services.AddSingleton(_ => PartitionedRateLimiter.Create<HttpContext, string>(http =>
                        http.Request.Headers.ContainsKey("X-Test-Global-Limit")
                            ? RateLimitPartition.GetFixedWindowLimiter("global-test", static _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = 1,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                                AutoReplenishment = true,
                            })
                            : RateLimitPartition.GetNoLimiter("allow")));
                    services.AddOptions<RateLimiterOptions>().Configure<PartitionedRateLimiter<HttpContext>>(static (options, limiter) =>
                        options.GlobalLimiter = limiter);
                }

                public override void Configure(IShellBuilder shell)
                {
                    shell.Api.Map("v1", static endpoints =>
                    {
                        endpoints.MapPost("/echo", static (EchoPayload body) => Results.Text(body.Text))
                            .RequireRateLimit(ApiRateLimitPolicies.Write);
                    });
                }
            }
            """;

        File.WriteAllBytes(Path.Combine(targetDirectory, "Test.AlcProbe.dll"), EmitAssembly("Test.AlcProbe", source, references));
        File.WriteAllText(Path.Combine(targetDirectory, "plugin.json"), """
            {
              "$schema": "https://netpress.dev/schemas/plugin.v1.json",
              "id": "test.alc-probe",
              "name": "ALC Probe",
              "version": "1.0.0",
              "description": "动态插件回收与限流探测",
              "authors": ["NetPress"],
              "license": "Apache-2.0",
              "requires": { "netpress": ">=0.1.0" },
              "assembly": "Test.AlcProbe.dll",
              "category": "tools"
            }
            """);
    }

    private static void StageCollectibleBadRateLimit(string targetDirectory, IReadOnlyList<MetadataReference> references)
    {
        Directory.CreateDirectory(targetDirectory);
        const string source = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using NetPress;
            using NetPress.Api;

            [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Test.BadRateLimit.BadRateLimitPlugin))]

            namespace Test.BadRateLimit;

            public sealed class BadRateLimitPlugin : Plugin
            {
                public override void Configure(IShellBuilder shell)
                {
                    shell.Api.Map("v1", static endpoints =>
                    {
                        endpoints.MapGet("/oops", static () => Results.Ok())
                            .RequireRateLimit("unknown.policy");
                    });
                }
            }
            """;

        File.WriteAllBytes(Path.Combine(targetDirectory, "Test.BadRateLimit.dll"), EmitAssembly("Test.BadRateLimit", source, references));
        File.WriteAllText(Path.Combine(targetDirectory, "plugin.json"), """
            {
              "$schema": "https://netpress.dev/schemas/plugin.v1.json",
              "id": "test.bad-rate-limit",
              "name": "Bad Rate Limit",
              "version": "1.0.0",
              "description": "未知限流策略 fail-closed 验证",
              "authors": ["NetPress"],
              "license": "Apache-2.0",
              "requires": { "netpress": ">=0.1.0" },
              "assembly": "Test.BadRateLimit.dll",
              "category": "tools"
            }
            """);
    }

    private static byte[] EmitAssembly(string assemblyName, string source, IReadOnlyList<MetadataReference> references)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var buffer = new MemoryStream();
        var result = compilation.Emit(buffer);
        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Select(static d => d.ToString());
            Assert.Fail($"编译 {assemblyName} 失败：{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }

        return buffer.ToArray();
    }

    private static IReadOnlyList<MetadataReference> PlatformReferences()
    {
        var trusted = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        Assert.False(string.IsNullOrEmpty(trusted), "测试宿主没有 TRUSTED_PLATFORM_ASSEMBLIES");

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in trusted!.Split(Path.PathSeparator))
        {
            if (path.Length > 0)
            {
                paths[Path.GetFileName(path)] = path;
            }
        }

        var sdk = typeof(Plugin).Assembly.Location;
        paths.TryAdd(Path.GetFileName(sdk), sdk);
        return [.. paths.Values.Select(static p => MetadataReference.CreateFromFile(p))];
    }

    private static void StageCollectibleQueryMonitor(string targetDirectory)
    {
        var testDirectory = Path.GetDirectoryName(typeof(WebMonitorTests).Assembly.Location)!;
        var configuration = Path.GetFileName(testDirectory);
        var sourceDirectory = Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "NetPress.Plugins.QueryMonitor", configuration));
        Assert.True(Directory.Exists(sourceDirectory), $"缺少 QueryMonitor 编译产物目录：{sourceDirectory}");

        CopyDirectory(sourceDirectory, targetDirectory);
        // 放宽版本下限以便不带 MinVerVersionOverride 的本地开发构建同样可稳定加载。
        File.WriteAllText(Path.Combine(targetDirectory, "plugin.json"), """
            {
              "$schema": "https://netpress.dev/schemas/plugin.v1.json",
              "id": "netpress.query-monitor",
              "name": "Query Monitor",
              "version": "1.0.0",
              "description": "开发者请求面板",
              "authors": ["NetPress"],
              "license": "Apache-2.0",
              "requires": { "netpress": ">=0.1.0" },
              "assembly": "NetPress.Plugins.QueryMonitor.dll",
              "category": "tools"
            }
            """);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时影子目录若仍被映射则交由系统临时目录后续清理。
        }
    }

    [GeneratedRegex("/_wm_test/safe\\.js", RegexOptions.CultureInvariant)]
    private static partial Regex SafeJsPattern();

    [GeneratedRegex("'nonce-([^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex CspNoncePattern();

    [GeneratedRegex("<link\\s+rel=\"stylesheet\"\\s+href=\"/_wm_test/safe\\.css\"[^>]*nonce=\"([^\"]+)\"[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex StyleNoncePattern();

    [GeneratedRegex("<script\\s+type=\"module\"\\s+src=\"/_wm_test/safe\\.js\"[^>]*nonce=\"([^\"]+)\"[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptNoncePattern();

    [GeneratedRegex("<script\\s+type=\"module\"\\s+id=\"np-web-monitor-runtime-js\"[^>]*nonce=\"([^\"]+)\"[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex FrontendMonitorScriptPattern();

    private sealed class AssetSanitizationPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Hooks.FilterAsync(AdminHooks.Assets, static (assets, _, _) =>
            {
                assets.Add(new AdminAsset { Kind = AssetKind.Style, Source = "/_wm_test/safe.css" });
                assets.Add(new AdminAsset
                {
                    Kind = AssetKind.Module,
                    Source = "/_wm_test/safe.js",
                    DataAttributes = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["data-wm-ok"] = "yes",
                        ["onload"] = "alert(1)",
                        ["data-bad_key"] = "no",
                    },
                });
                // 重复注册应自动去重
                assets.Add(new AdminAsset { Kind = AssetKind.Module, Source = "/_wm_test/safe.js" });
                // 外链、协议相对、字面/编码路径穿越与缺少插件 ID 的相对路径应全部拦截
                assets.Add(new AdminAsset { Kind = AssetKind.Module, Source = "https://evil.example/x.js" });
                assets.Add(new AdminAsset { Kind = AssetKind.Module, Source = "//evil.example/x.js" });
                assets.Add(new AdminAsset { Kind = AssetKind.Module, Source = "/admin/../escape.js" });
                assets.Add(new AdminAsset { Kind = AssetKind.Module, Source = "a/%2e%2e/escape.js", PluginId = WebMonitorIds.Plugin });
                assets.Add(new AdminAsset { Kind = AssetKind.Module, Source = "missing-plugin-id.js" });
                return ValueTask.FromResult(assets);
            }, id: "test-assets");
        }
    }
}
