using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Plugins;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Packages;

/// <summary>
/// 静态应用市场（<c>netpress-marketplace/v1</c>）端到端内核场景测试：
/// 覆盖目录浏览、中英文检索、分类筛选、ETag 304 缓存续期、源故障降级与保留上次更新、
/// 宿主版本不兼容隔离、候选绑定防漂移、镜像基址安全派生、强身份/SHA-256 不可越过拦截与 SSRF 防护。
/// </summary>
public sealed class MarketplaceFeedTests
{
    private const string FeaturedId = "acme.turbo";
    private const string OtherId = "acme.seo";
    private const string MismatchId = "acme.forged";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 静态市场源浏览检索_缓存续期与故障保留_兼容选版与安全硬门禁()
    {
        var root = TestFeed.NewRoot();
        WebApplication? marketApp = null;
        WebApplication? mirrorApp = null;
        WebApplication? privateApp = null;
        try
        {
            var pkg10 = TestFeed.Package("1.0.0", FeaturedId);
            var pkg11 = TestFeed.Package("1.1.0", FeaturedId);
            var pkg20 = TestFeed.Package("2.0.0", FeaturedId);
            var seo09 = TestFeed.Package("0.9.0", OtherId);
            var seo10 = TestFeed.Package("1.0.0", OtherId);
            // 伪造身份包：索引声称 MismatchId 1.0.0，但包内 plugin.json 与 nuspec 实际是 acme.evil 1.0.0
            var forged = TestFeed.Package("1.0.0", "acme.evil");

            var sha10 = TestPackages.Sha256(pkg10);
            var sha11 = TestPackages.Sha256(pkg11);
            var sha20 = TestPackages.Sha256(pkg20);
            var shaSeo = TestPackages.Sha256(seo10);
            var shaForged = TestPackages.Sha256(forged);

            // 一个模拟被禁内网目标（TreatAsPublic 放行 market/mirror 端口，不放行 privatePort）
            privateApp = await StartPrivateTargetAsync(pkg10);
            var privateUri = new Uri(privateApp.Urls.First());
            var privatePort = privateUri.Port;

            // 模拟受控镜像站
            var mirrorHits = 0;
            mirrorApp = await StartMirrorServerAsync(
                tag: "marketplace-2026.12.01.1",
                files: new Dictionary<string, byte[]>(StringComparer.Ordinal)
                {
                    [$"{FeaturedId}.1.1.0.nupkg"] = pkg11,
                },
                onHit: () => Interlocked.Increment(ref mirrorHits));
            var mirrorUri = new Uri(mirrorApp.Urls.First());
            var mirrorPort = mirrorUri.Port;

            // 动态可控的市场源服务
            var state = new MarketServerState
            {
                IndexETag = "\"gen-1\"",
            };

            marketApp = await StartMarketServerAsync(state, new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [$"{FeaturedId}.1.0.0.nupkg"] = pkg10,
                [$"{FeaturedId}.1.1.0.nupkg"] = pkg11,
                [$"{FeaturedId}.2.0.0.nupkg"] = pkg20,
                [$"{OtherId}.1.0.0.nupkg"] = seo10,
                [$"{MismatchId}.1.0.0.nupkg"] = forged,
            }, privateUri);
            var marketUri = new Uri(marketApp.Urls.First());
            var marketPort = marketUri.Port;
            var marketBase = marketUri.AbsoluteUri.TrimEnd('/');

            var detailJson = $$"""
                {
                  "schema": "netpress-marketplace-detail/v1",
                  "id": "{{FeaturedId}}",
                  "kind": "plugin",
                  "name": "全页缓存加速",
                  "description": "面向高并发站点的页面缓存插件",
                  "authors": ["NetPress Team"],
                  "license": "MIT",
                  "homepage": "https://example.com/turbo",
                  "repository": "https://github.com/0xddy/NetPress",
                  "category": "performance",
                  "tags": ["cache", "缓存", "performance"],
                  "iconUrl": "icons/{{FeaturedId}}.abc123.png",
                  "verified": true,
                  "featured": true,
                  "versions": [
                    {
                      "version": "2.0.0",
                      "publishedAt": "2026-12-01T00:00:00Z",
                      "requiresNetPress": ">=99.0.0",
                      "downloadUrl": "{{marketBase}}/assets/{{FeaturedId}}.2.0.0.nupkg",
                      "sha256": "{{sha20}}",
                      "size": {{pkg20.Length}},
                      "tag": "marketplace-2026.12.02.1",
                      "permissions": ["sdk:cache", "sdk:admin"],
                      "releaseNotes": "仅支持 NetPress 99"
                    },
                    {
                      "version": "1.1.0",
                      "publishedAt": "2026-11-30T00:00:00Z",
                      "requiresNetPress": ">=1.0.0-alpha.0",
                      "downloadUrl": "{{marketBase}}/assets/{{FeaturedId}}.1.1.0.nupkg",
                      "sha256": "{{sha11}}",
                      "size": {{pkg11.Length}},
                      "tag": "marketplace-2026.12.01.1",
                      "permissions": ["sdk:cache"],
                      "releaseNotes": "提升并发吞吐"
                    },
                    {
                      "version": "1.0.0",
                      "publishedAt": "2026-11-01T00:00:00Z",
                      "requiresNetPress": ">=1.0.0-alpha.0",
                      "downloadUrl": "{{marketBase}}/assets/{{FeaturedId}}.1.0.0.nupkg",
                      "sha256": "{{sha10}}",
                      "size": {{pkg10.Length}},
                      "tag": "marketplace-2026.11.01.1",
                      "permissions": ["sdk:cache"],
                      "releaseNotes": "初始版本"
                    }
                  ]
                }
                """;
            var detailBytes = Encoding.UTF8.GetBytes(detailJson);
            var detailSha = TestPackages.Sha256(detailBytes);
            state.DetailPayloads[$"{FeaturedId}.{detailSha[..8]}.json"] = detailBytes;

            string BuildIndexJson(string? overrideSha11 = null, bool redirectToPrivate = false, bool tamperBytes = false)
            {
                var dl11 = redirectToPrivate
                    ? $"{marketBase}/assets/hop-private.nupkg"
                    : tamperBytes
                        ? $"{marketBase}/assets/tampered.nupkg"
                        : $"{marketBase}/assets/{FeaturedId}.1.1.0.nupkg";
                return $$"""
                    {
                      "schema": "netpress-marketplace/v1",
                      "name": "测试应用市场",
                      "repository": "0xddy/NetPress",
                      "generation": "20261201000001",
                      "generatedAt": "2026-12-01T00:00:00Z",
                      "categories": [
                        { "id": "performance", "name": "性能与缓存", "nameEn": "Performance" },
                        { "id": "seo", "name": "SEO 优化", "nameEn": "SEO" }
                      ],
                      "packages": [
                        {
                          "id": "{{FeaturedId}}",
                          "kind": "plugin",
                          "name": "全页缓存加速",
                          "description": "面向高并发站点的页面缓存插件",
                          "authors": ["NetPress Team"],
                          "license": "MIT",
                          "homepage": "https://example.com/turbo",
                          "category": "performance",
                          "tags": ["cache", "缓存", "performance"],
                          "iconUrl": "icons/{{FeaturedId}}.abc123.png",
                          "verified": true,
                          "featured": true,
                          "detailUrl": "plugins/{{FeaturedId}}.{{detailSha[..8]}}.json",
                          "detailSha256": "{{detailSha}}",
                          "updatedAt": "2026-12-01T00:00:00Z",
                          "versions": [
                            {
                              "version": "2.0.0",
                              "publishedAt": "2026-12-01T00:00:00Z",
                              "requiresNetPress": ">=99.0.0",
                              "downloadUrl": "{{marketBase}}/assets/{{FeaturedId}}.2.0.0.nupkg",
                              "sha256": "{{sha20}}",
                              "size": {{pkg20.Length}},
                              "tag": "marketplace-2026.12.02.1"
                            },
                            {
                              "version": "1.1.0",
                              "publishedAt": "2026-11-30T00:00:00Z",
                              "requiresNetPress": ">=1.0.0-alpha.0",
                              "downloadUrl": "{{dl11}}",
                              "sha256": "{{overrideSha11 ?? sha11}}",
                              "size": {{pkg11.Length}},
                              "tag": "marketplace-2026.12.01.1"
                            },
                            {
                              "version": "1.0.0",
                              "publishedAt": "2026-11-01T00:00:00Z",
                              "requiresNetPress": ">=1.0.0-alpha.0",
                              "downloadUrl": "{{marketBase}}/assets/{{FeaturedId}}.1.0.0.nupkg",
                              "sha256": "{{sha10}}",
                              "size": {{pkg10.Length}},
                              "tag": "marketplace-2026.11.01.1"
                            }
                          ]
                        },
                        {
                          "id": "{{OtherId}}",
                          "kind": "plugin",
                          "name": "SEO 工具箱",
                          "description": "站点地图与结构化数据",
                          "authors": ["NetPress Team"],
                          "license": "MIT",
                          "homepage": "javascript:alert(1)",
                          "category": "seo",
                          "tags": ["seo", "sitemap"],
                          "iconUrl": "https://evil.example/logo.svg",
                          "verified": true,
                          "featured": false,
                          "updatedAt": "2026-11-20T00:00:00Z",
                          "versions": [
                            {
                              "version": "1.0.0",
                              "publishedAt": "2026-11-20T00:00:00Z",
                              "requiresNetPress": ">=1.0.0-alpha.0",
                              "downloadUrl": "{{marketBase}}/assets/{{OtherId}}.1.0.0.nupkg",
                              "sha256": "{{shaSeo}}",
                              "size": {{seo10.Length}},
                              "tag": "marketplace-2026.11.20.1"
                            }
                          ]
                        },
                        {
                          "id": "{{MismatchId}}",
                          "kind": "plugin",
                          "name": "伪造身份测试包",
                          "description": "用于验证市场身份强核验",
                          "authors": ["Test"],
                          "category": "performance",
                          "tags": ["security"],
                          "verified": false,
                          "featured": false,
                          "updatedAt": "2026-11-10T00:00:00Z",
                          "versions": [
                            {
                              "version": "1.0.0",
                              "publishedAt": "2026-11-10T00:00:00Z",
                              "requiresNetPress": ">=1.0.0-alpha.0",
                              "downloadUrl": "{{marketBase}}/assets/{{MismatchId}}.1.0.0.nupkg",
                              "sha256": "{{shaForged}}",
                              "size": {{forged.Length}},
                              "tag": "marketplace-2026.11.10.1"
                            }
                          ]
                        }
                      ]
                    }
                    """;
            }

            state.IndexJson = BuildIndexJson();

            await using var fixture = new ShellFixture();
            await using var site = await TestFeed.CreateSiteAsync(fixture, root, options =>
            {
                options.EnableOfficialMarketplace = true;
                options.OfficialMarketplaceUrl = $"{marketBase}/marketplace/v1/index.json";
                options.SourceIndexCacheDuration = TimeSpan.FromMinutes(10);
                options.SourceIndexStaleGracePeriod = TimeSpan.FromHours(1);
                // 即使全局打开内网地址开关，市场源依然必须严格拒绝非允许端点
                options.AllowPrivatePackageUrls = true;
                options.AuditVulnerabilities = true;
            });

            var pipeline = site.HostServices.GetRequiredService<PackagePipeline>();
            // 仅放行 marketPort 与 mirrorPort；privatePort 仍被视为不可连内网
            pipeline.TreatAsPublic = ep => ep.Port == marketPort || ep.Port == mirrorPort;

            var installer = site.HostServices.GetRequiredService<IPluginInstaller>();
            var updater = site.HostServices.GetRequiredService<IPluginUpdater>();

            // —— 步骤 1：生效源、默认浏览、中英文搜索、分类与安全元数据过滤 ——
            Assert.True(installer.HasBrowseableSources());
            Assert.True(installer.HasBrowseableSources(PluginOptions.OfficialMarketplaceSourceName));
            Assert.False(installer.HasBrowseableSources("nonexistent"));

            var categories = await installer.GetCategoriesAsync(cancellationToken: Ct);
            Assert.Equal(["performance", "seo"], categories.Select(static c => c.Id));

            var browsed = await installer.SearchAsync("", 20, PluginOptions.OfficialMarketplaceSourceName, category: null, Ct);
            Assert.Equal(3, browsed.Count);
            Assert.Equal(FeaturedId, browsed[0].Id); // featured 置顶
            Assert.Equal("1.1.0", browsed[0].Version); // 跳过不兼容的 2.0.0，选兼容最高版 1.1.0
            Assert.True(browsed[0].HostCompatible);
            Assert.Equal($"{marketBase}/marketplace/v1/icons/{FeaturedId}.abc123.png", browsed[0].IconUrl);
            Assert.Equal("https://example.com/turbo", browsed[0].Homepage);

            var seoItem = Assert.Single(browsed, static p => p.Id == OtherId);
            Assert.Null(seoItem.Homepage); // javascript: 被剥除
            Assert.Null(seoItem.IconUrl);  // 跨源/非 PNG 图标被剥除

            var zhSearch = await installer.SearchAsync("缓存 加速", 10, null, null, Ct);
            Assert.Equal([FeaturedId], zhSearch.Select(static p => p.Id));

            var catFiltered = await installer.SearchAsync("", 10, null, "seo", Ct);
            Assert.Equal([OtherId], catFiltered.Select(static p => p.Id));

            // 单包详情按需加载与每版本隔离元数据
            var detail = await installer.GetMarketplaceDetailAsync(PluginOptions.OfficialMarketplaceSourceName, FeaturedId, Ct);
            Assert.NotNull(detail);
            Assert.Equal(3, detail.Versions.Count);
            Assert.Equal("2.0.0", detail.Versions[0].Version);
            Assert.False(detail.Versions[0].HostCompatible);
            Assert.Equal(["sdk:cache", "sdk:admin"], detail.Versions[0].Permissions);
            Assert.Equal("1.1.0", detail.Versions[1].Version);
            Assert.True(detail.Versions[1].HostCompatible);
            Assert.Equal(["sdk:cache"], detail.Versions[1].Permissions);

            // —— 步骤 2：ETag 304 续期与源故障宽限期降级 ——
            Assert.Equal(1, state.IndexHits);
            // TTL 内命中内存缓存，不发 HTTP
            _ = await installer.SearchAsync("seo", 10, null, null, Ct);
            Assert.Equal(1, state.IndexHits);

            // 推进时钟超出 TTL：发 If-None-Match 收到 304 续期，不重传正文
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            _ = await installer.SearchAsync("seo", 10, null, null, Ct);
            Assert.Equal(2, state.IndexHits);
            Assert.Equal(1, state.NotModifiedHits);

            // 推进时钟超出 TTL 且服务端返回 500：仍在宽限期内，降级复用缓存不失败
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            state.ReturnServerError = true;
            var degraded = await installer.SearchAsync("seo", 10, null, null, Ct);
            Assert.Single(degraded);
            state.ReturnServerError = false;

            // —— 步骤 2b：默认零 TTL 时每次直接按 ETag 条件刷新（304 复用，变更立即可见） ——
            Assert.Equal(TimeSpan.Zero, new PluginOptions().SourceIndexCacheDuration);
            var pluginOptions = site.HostServices.GetRequiredService<IOptions<PluginOptions>>().Value;
            pluginOptions.SourceIndexCacheDuration = TimeSpan.Zero;

            Assert.Equal(3, state.IndexHits);
            Assert.Equal(1, state.NotModifiedHits);
            _ = await installer.SearchAsync("seo", 10, null, null, Ct);
            Assert.Equal(4, state.IndexHits);
            Assert.Equal(2, state.NotModifiedHits);

            const string updatedSeoDescription = "站点地图与结构化数据（已更新）";
            state.IndexETag = "\"gen-1b\"";
            state.IndexJson = BuildIndexJson().Replace("站点地图与结构化数据", updatedSeoDescription, StringComparison.Ordinal);
            var refreshed = await installer.SearchAsync("seo", 10, null, null, Ct);
            Assert.Equal(5, state.IndexHits);
            Assert.Equal(2, state.NotModifiedHits);
            Assert.Equal(updatedSeoDescription, Assert.Single(refreshed).Description);

            state.IndexETag = "\"gen-1\"";
            state.IndexJson = BuildIndexJson();
            _ = await installer.SearchAsync("seo", 10, null, null, Ct);
            pluginOptions.SourceIndexCacheDuration = TimeSpan.FromMinutes(10);

            // —— 步骤 3：安装 1.0.0（且漏洞审计跳过市场源不误报 NuGet 协议错误）、启用并检查更新 ——
            var install10 = await installer.InstallAsync(FeaturedId, "1.0.0", new PluginInstallOptions { Source = PluginOptions.OfficialMarketplaceSourceName }, Ct);
            Assert.True(install10.Succeeded, string.Join("；", install10.Findings.Select(static f => $"{f.Code}:{f.Message}")));
            Assert.DoesNotContain(install10.Findings, static f => f.Severity == PluginAuditSeverity.Warning && f.Code == "audit-unavailable");
            await TestFeed.EnableAsync(site, FeaturedId, "1.0.0");

            Assert.Null(updater.LastCheckedAt);
            var available = await updater.CheckAsync(Ct);
            Assert.NotNull(updater.LastCheckedAt);
            var update = Assert.Single(available);
            Assert.Equal(FeaturedId, update.Id);
            Assert.Equal("1.1.0", update.Latest.ToNormalizedString());
            Assert.Equal(sha11, update.Sha256);

            // 不兼容的 2.0.0 单独进入 Incompatible，不污染 Available
            var incompat = Assert.Single(updater.Incompatible);
            Assert.Equal(FeaturedId, incompat.Id);
            Assert.Equal("2.0.0", incompat.Latest.ToNormalizedString());
            Assert.Equal(">=99.0.0", incompat.RequiredNetPress);

            // 更新到不兼容 2.0.0 或降级 0.9.0 均被明确拒绝
            var rejectIncompat = await updater.UpdateAsync(FeaturedId, "2.0.0", Ct);
            Assert.False(rejectIncompat.Succeeded);
            Assert.Equal("host-version", rejectIncompat.Code);

            var rejectDowngrade = await updater.UpdateAsync(FeaturedId, "0.9.0", Ct);
            Assert.False(rejectDowngrade.Succeeded);
            Assert.Equal("not-newer", rejectDowngrade.Code);

            // —— 步骤 4：源彻底不可用且无宽限缓存时，CheckAsync 保留先前的 Available 而不是清空 ——
            pluginOptions.SourceIndexStaleGracePeriod = TimeSpan.Zero;
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            state.ReturnServerError = true;
            var preserved = await updater.CheckAsync(Ct);
            Assert.Single(preserved);
            Assert.Equal("1.1.0", preserved[0].Latest.ToNormalizedString());
            Assert.Single(updater.Incompatible);
            state.ReturnServerError = false;

            // —— 步骤 5：候选摘要在检查后发生变动，UpdateAsync 必须拒绝（candidate-changed） ——
            state.IndexETag = "\"gen-2\"";
            state.IndexJson = BuildIndexJson(overrideSha11: new string('a', 64));
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            var drifted = await updater.UpdateAsync(FeaturedId, "1.1.0", Ct);
            Assert.False(drifted.Succeeded);
            Assert.Equal("candidate-changed", drifted.Code);

            // 恢复索引并启用受控镜像基址，验证包体从镜像站下载且仍强校验官方 SHA-256
            state.IndexETag = "\"gen-3\"";
            state.IndexJson = BuildIndexJson();
            pluginOptions.OfficialMarketplaceDownloadMirrorBaseUrl = $"{mirrorUri.AbsoluteUri.TrimEnd('/')}/releases";
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));

            var updated = await updater.UpdateAsync(FeaturedId, "1.1.0", Ct);
            Assert.True(updated.Succeeded, updated.Message);
            Assert.Equal("updated", updated.Code);
            Assert.Equal("1.1.0", TestFeed.EnabledVersion(site, FeaturedId));
            Assert.Equal(1, Volatile.Read(ref mirrorHits));
            Assert.Empty(updater.Available);
            Assert.Single(updater.Incompatible); // 2.0.0 依然高于 1.1.0 且不兼容
            pluginOptions.OfficialMarketplaceDownloadMirrorBaseUrl = null;

            // —— 步骤 5b：本地上传安装的插件无需手工绑定源，CheckAsync 按插件 ID 自动匹配生效源并可一键更新 ——
            var withoutFeatured = site.Shell.Descriptor with
            {
                Version = site.Shell.Descriptor.Version + 1,
                Plugins = [.. site.Shell.Descriptor.Plugins.Where(static p => p.Id != FeaturedId)],
            };
            Assert.True((await site.ShellHost.ReloadAsync(withoutFeatured, Ct)).Succeeded);
            await site.Store.SaveAsync(withoutFeatured, Ct);

            using (var uploadStream = new MemoryStream(seo09))
            {
                var uploaded = await installer.InstallAsync(uploadStream, new PluginInstallOptions(), Ct);
                Assert.True(uploaded.Succeeded, string.Join("；", uploaded.Findings.Select(static f => $"{f.Code}:{f.Message}")));
            }

            await TestFeed.EnableAsync(site, OtherId, "0.9.0");
            var uploadAvailable = await updater.CheckAsync(Ct);
            var uploadUpdate = Assert.Single(uploadAvailable);
            Assert.Equal(OtherId, uploadUpdate.Id);
            Assert.Equal("1.0.0", uploadUpdate.Latest.ToNormalizedString());
            Assert.Equal(PluginOptions.OfficialMarketplaceSourceName, uploadUpdate.Source);
            var uploadUpdated = await updater.UpdateAsync(OtherId, "1.0.0", Ct);
            Assert.True(uploadUpdated.Succeeded, uploadUpdated.Message);
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, OtherId));

            // —— 步骤 6：安全硬门禁（即使 Force=true 也绝不可越过） ——
            // 6a. 伪造包内 plugin.json / nuspec 身份 -> package-mismatch
            var forgedInstall = await installer.InstallAsync(
                MismatchId,
                "1.0.0",
                new PluginInstallOptions { Source = PluginOptions.OfficialMarketplaceSourceName, Force = true },
                Ct);
            Assert.False(forgedInstall.Succeeded);
            Assert.Contains(forgedInstall.Errors, static e => e.Code == "package-mismatch");

            // 6b. 资产字节被篡改导致 SHA-256 不匹配 -> hash（Force=true 亦不可越过）
            state.IndexETag = "\"gen-4\"";
            state.IndexJson = BuildIndexJson(tamperBytes: true);
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            var tamperedInstall = await installer.InstallAsync(
                FeaturedId,
                "1.1.0",
                new PluginInstallOptions { Source = PluginOptions.OfficialMarketplaceSourceName, Force = true },
                Ct);
            Assert.False(tamperedInstall.Succeeded);
            Assert.Contains(tamperedInstall.Errors, static e => e.Code == "hash");

            // 6c. 市场包下载跳转到未放行内网端口（即使全局 AllowPrivatePackageUrls=true）-> private-address
            state.IndexETag = "\"gen-5\"";
            state.IndexJson = BuildIndexJson(redirectToPrivate: true);
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            var ssrfInstall = await installer.InstallAsync(
                FeaturedId,
                "1.1.0",
                new PluginInstallOptions { Source = PluginOptions.OfficialMarketplaceSourceName, Force = true },
                Ct);
            Assert.False(ssrfInstall.Succeeded);
            Assert.Contains(ssrfInstall.Errors, static e => e.Code == "private-address");

            // 6d. 关闭测试放行钩子后，即使 AllowPrivatePackageUrls=true，市场源连接本地地址也直接拒绝（不降级不绕过）
            pipeline.TreatAsPublic = null;
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            var noPublicInstall = await installer.InstallAsync(
                OtherId,
                "1.0.0",
                new PluginInstallOptions { Source = PluginOptions.OfficialMarketplaceSourceName },
                Ct);
            Assert.False(noPublicInstall.Succeeded);
            Assert.Contains(noPublicInstall.Errors, static e => e.Code is "url" or "private-address");

            // 6e. 显式 Type=marketplace 但服务端返回非市场协议（如 NuGet v3 index）时不静默回落，报错跳过
            pipeline.TreatAsPublic = ep => ep.Port == marketPort;
            state.IndexETag = "\"gen-6\"";
            state.IndexJson = """{ "version": "3.0.0", "resources": [] }""";
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            var wrongSchema = await installer.InstallAsync(
                OtherId,
                "1.0.0",
                new PluginInstallOptions { Source = PluginOptions.OfficialMarketplaceSourceName },
                Ct);
            Assert.False(wrongSchema.Succeeded);
            Assert.Contains(wrongSchema.Errors, static e => e.Code == "source");
        }
        finally
        {
            if (marketApp is not null)
            {
                await marketApp.DisposeAsync();
            }

            if (mirrorApp is not null)
            {
                await mirrorApp.DisposeAsync();
            }

            if (privateApp is not null)
            {
                await privateApp.DisposeAsync();
            }

            TestFeed.Cleanup(root);
        }
    }

    private sealed class MarketServerState
    {
        public string IndexJson { get; set; } = "{}";
        public string IndexETag { get; set; } = "\"v1\"";
        public bool ReturnServerError { get; set; }
        public int IndexHits;
        public int NotModifiedHits;
        public Dictionary<string, byte[]> DetailPayloads { get; } = new(StringComparer.Ordinal);
    }

    private static async Task<WebApplication> StartMarketServerAsync(
        MarketServerState state,
        Dictionary<string, byte[]> assets,
        Uri privateTarget)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();

        app.MapGet("/marketplace/v1/index.json", (HttpContext http) =>
        {
            Interlocked.Increment(ref state.IndexHits);
            if (state.ReturnServerError)
            {
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }

            if (http.Request.Headers.IfNoneMatch.Any(v => string.Equals(v, state.IndexETag, StringComparison.Ordinal)))
            {
                Interlocked.Increment(ref state.NotModifiedHits);
                http.Response.Headers.ETag = state.IndexETag;
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            http.Response.Headers.ETag = state.IndexETag;
            return Results.Text(state.IndexJson, "application/json", Encoding.UTF8);
        });

        app.MapGet("/marketplace/v1/plugins/{file}", (string file) =>
            state.DetailPayloads.TryGetValue(file, out var bytes)
                ? Results.Bytes(bytes, "application/json")
                : Results.NotFound());

        app.MapGet("/assets/hop-private.nupkg", () =>
            Results.Redirect($"{privateTarget.AbsoluteUri.TrimEnd('/')}/secret.nupkg"));

        app.MapGet("/assets/tampered.nupkg", () =>
            Results.Bytes(Encoding.UTF8.GetBytes("tampered-bytes"), "application/octet-stream"));

        app.MapGet("/assets/{file}", (string file) =>
            assets.TryGetValue(file, out var bytes)
                ? Results.Bytes(bytes, "application/octet-stream")
                : Results.NotFound());

        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<WebApplication> StartMirrorServerAsync(string tag, Dictionary<string, byte[]> files, Action onHit)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapGet($"/releases/{tag}/{{file}}", (string file) =>
        {
            onHit();
            return files.TryGetValue(file, out var bytes)
                ? Results.Bytes(bytes, "application/octet-stream")
                : Results.NotFound();
        });
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<WebApplication> StartPrivateTargetAsync(byte[] payload)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapGet("/secret.nupkg", () => Results.Bytes(payload, "application/octet-stream"));
        await app.StartAsync(Ct);
        return app;
    }
}
