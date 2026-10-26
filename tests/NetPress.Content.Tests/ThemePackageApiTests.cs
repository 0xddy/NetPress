using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Audit;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Testing;
using NetPress.Users;
using static NetPress.Contents.Tests.ThemeInstallTestPackages;

namespace NetPress.Contents.Tests;

/// <summary>
/// 主题包的管理 API（<c>/api/v1/admin/themes</c>）：上传安装、同 ID 已装时 409 → 替换或丢弃暂存、降级、列表的来源 / 作者 / 能删、删除的各种拒绝码、
/// 带程序集要 <c>site:plugins</c>、启用主题时要求没满足 409 与一并启用要的插件、上传端点放开 Kestrel 的请求体上限、装包与卸包写审计日志。
/// 包在内存里现拼（<see cref="ThemeInstallTestPackages"/>），安装根是每个站点的临时目录。
/// </summary>
public sealed class ThemePackageApiTests
{
    private const string Themes = "/api/v1/admin/themes";

    /// <summary>Kestrel 缺省的请求体上限。</summary>
    private const long KestrelDefaultLimit = 30_000_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 上传安装已存在时替换或丢弃且降级()
    {
        await using var factory = new SiteFactory();
        await using var site = await CreateSiteAsync(factory);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 装包要 site:themes：编辑 403
        Assert.Equal(StatusCodes.Status403Forbidden, (await UploadAsync(site, Theme("acme"), users.Editor)).StatusCode);

        // 新装 201：「主题安装成功。」，装了不等于启用
        var installed = await UploadAsync(site, Theme("acme"), users.Admin);
        Assert.Equal(StatusCodes.Status201Created, installed.StatusCode);
        var body = ApiClient.Json(installed);
        Assert.True(body.GetProperty("succeeded").GetBoolean());
        Assert.Equal("installed", body.GetProperty("outcome").GetString());
        Assert.Equal("主题安装成功。", body.GetProperty("message").GetString());
        Assert.Equal("acme", body.GetProperty("id").GetString());
        Assert.Equal("1.0.0", body.GetProperty("version").GetString());
        Assert.Equal(Sha256(Theme("acme")), body.GetProperty("sha256").GetString());
        Assert.False(body.TryGetProperty("pendingId", out _));
        Assert.False(body.TryGetProperty("shell", out _), "没启用的主题装上不该动 Shell");

        // 列表：来源、作者、能不能删；随部署的 aurora 是当前主题、不能删
        var themes = ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct));
        var acme = Item(themes, "acme");
        Assert.Equal("installed", acme.GetProperty("origin").GetString());
        Assert.Equal("测试", acme.GetProperty("author").GetString());
        Assert.True(acme.GetProperty("deletable").GetBoolean());
        Assert.False(acme.GetProperty("active").GetBoolean());
        var aurora = Item(themes, "aurora");
        Assert.Equal("bundled", aurora.GetProperty("origin").GetString());
        Assert.Equal("NetPress", aurora.GetProperty("author").GetString());
        Assert.False(aurora.GetProperty("deletable").GetBoolean());
        Assert.False(aurora.TryGetProperty("update", out _));
        var entry = Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, $"{Themes}/installed", users.Admin, cancellationToken: Ct)).EnumerateArray());
        Assert.Equal(("acme", "1.0.0", "upload"), (entry.GetProperty("id").GetString(), entry.GetProperty("version").GetString(), entry.GetProperty("source").GetString()));

        // 同 ID 再传：409「该主题已安装。」，比较表两列 + pendingId；替换 200「主题升级成功。」，同一个 pendingId 不能再用
        var exists = await UploadAsync(site, Theme("acme", "1.1.0"), users.Admin);
        Assert.Equal(StatusCodes.Status409Conflict, exists.StatusCode);
        var existing = ApiClient.Json(exists);
        Assert.Equal("exists", existing.GetProperty("outcome").GetString());
        Assert.Equal("该主题已安装。", existing.GetProperty("message").GetString());
        Assert.True(existing.GetProperty("canReplace").GetBoolean());
        Assert.Equal("1.0.0", existing.GetProperty("current").GetProperty("version").GetString());
        Assert.Equal("1.1.0", existing.GetProperty("uploaded").GetProperty("version").GetString());
        Assert.Equal("测试", existing.GetProperty("uploaded").GetProperty("author").GetString());
        Assert.Contains("exists", Codes(existing));
        var pending = existing.GetProperty("pendingId").GetString()!;
        var replaced = await ApiClient.SendAsync(site, "POST", $"{Themes}/install/{pending}/replace", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, replaced.StatusCode);
        Assert.Equal("updated", ApiClient.Json(replaced).GetProperty("outcome").GetString());
        Assert.Equal("主题升级成功。", ApiClient.Json(replaced).GetProperty("message").GetString());
        Assert.Equal("1.1.0", Item(ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct)), "acme").GetProperty("version").GetString());
        var expired = await ApiClient.SendAsync(site, "POST", $"{Themes}/install/{pending}/replace", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status404NotFound, expired.StatusCode);
        Assert.Contains("原上传文件已过期", ApiClient.Json(expired).GetProperty("detail").GetString(), StringComparison.Ordinal);

        // 取消并返回：丢掉暂存，再丢 404；版本没变
        var older = ApiClient.Json(await UploadAsync(site, Theme("acme", "0.9.0"), users.Admin));
        var discard = older.GetProperty("pendingId").GetString()!;
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"{Themes}/install/{discard}", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "DELETE", $"{Themes}/install/{discard}", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal("1.1.0", Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, $"{Themes}/installed", users.Admin, cancellationToken: Ct)).EnumerateArray()).GetProperty("version").GetString());

        // 直接带 replace：降级 200「主题降级成功。」，带降级警告
        var downgraded = await UploadAsync(site, Theme("acme", "0.9.0"), users.Admin, ("replace", "true"));
        Assert.Equal(StatusCodes.Status200OK, downgraded.StatusCode);
        var down = ApiClient.Json(downgraded);
        Assert.Equal("downgraded", down.GetProperty("outcome").GetString());
        Assert.Equal("主题降级成功。", down.GetProperty("message").GetString());
        Assert.Contains("downgrade", Codes(down));

        // 布局不对：422，体里是发现
        var layout = await UploadAsync(site, Zip([("readme.txt", "x"u8.ToArray())]), users.Admin);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, layout.StatusCode);
        Assert.Equal("主题安装失败。", ApiClient.Json(layout).GetProperty("message").GetString());
        Assert.Equal(["layout"], Codes(ApiClient.Json(layout)));

        // 上传装的没有来源：更新 409；随部署的与没装的 404
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "POST", $"{Themes}/acme/update", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", $"{Themes}/aurora/update", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", $"{Themes}/acme/update?version=x.y", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Empty(ApiClient.Json(await ApiClient.SendAsync(site, "POST", $"{Themes}/updates/check", null, users.Admin, cancellationToken: Ct)).GetProperty("available").EnumerateArray());

        // 审计：新装一行 install，替换与降级各一行 update，动作人是管理员
        var adminId = users.Admin.GetUserId();
        var audit = await AuditAsync(site, AuditObjectTypes.Theme);
        Assert.Equal([AuditActions.Install, AuditActions.Update, AuditActions.Update], audit.OrderBy(static e => e.Id).Select(static e => e.Action));
        Assert.All(audit, e => Assert.Equal(adminId, e.UserId));
        Assert.Contains(audit, static e => e.Summary.StartsWith("升级主题 Theme acme：1.0.0 → 1.1.0", StringComparison.Ordinal));
        Assert.Contains(audit, static e => e.Summary.StartsWith("降级主题 Theme acme：1.1.0 → 0.9.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 删除的拒绝码与删除后随部署的回来()
    {
        await using var factory = new SiteFactory();
        await using var site = await CreateSiteAsync(factory);
        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("acme"), users.Admin)).StatusCode);
        Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("kid", manifestExtra: """, "parent": "acme" """), users.Admin)).StatusCode);

        // 随部署的 409，没装的 404「请求的主题不存在。」
        Assert.Equal(StatusCodes.Status409Conflict, (await DeleteAsync(site, "aurora", users.Admin)).StatusCode);
        var missing = await DeleteAsync(site, "nope", users.Admin);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        Assert.Equal("请求的主题不存在。", ApiClient.Json(missing).GetProperty("detail").GetString());

        // 启用子主题：它与它的父主题都不能删（列表里 deletable 为假），父主题 409「您不能删除有已启用子主题的主题。」
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"{Themes}/kid/activate", null, users.Admin, cancellationToken: Ct)).StatusCode);
        var themes = ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct));
        Assert.False(Item(themes, "kid").GetProperty("deletable").GetBoolean());
        Assert.False(Item(themes, "acme").GetProperty("deletable").GetBoolean());
        Assert.Equal(StatusCodes.Status409Conflict, (await DeleteAsync(site, "kid", users.Admin)).StatusCode);
        var parent = await DeleteAsync(site, "acme", users.Admin);
        Assert.Equal(StatusCodes.Status409Conflict, parent.StatusCode);
        Assert.Equal("您不能删除有已启用子主题的主题。", ApiClient.Json(parent).GetProperty("detail").GetString());

        // 换回 aurora：都能删；删父主题连数据一起删
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"{Themes}/aurora/activate", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.True(Item(ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct)), "acme").GetProperty("deletable").GetBoolean());
        Assert.Equal(StatusCodes.Status204NoContent, (await DeleteAsync(site, "kid", users.Admin)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"{Themes}/acme/package?deleteData=true", null, users.Admin, cancellationToken: Ct)).StatusCode);
        var ids = ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct)).EnumerateArray().Select(static t => t.GetProperty("id").GetString()).ToList();
        Assert.DoesNotContain("acme", ids);
        Assert.DoesNotContain("kid", ids);
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, $"{Themes}/installed", users.Admin, cancellationToken: Ct)).EnumerateArray());

        // 装一份遮住随部署的 starter（同 ID 随部署的也算已装：不带 replace 409，带了算升级），删掉后随部署的那份回来
        Assert.Equal(StatusCodes.Status409Conflict, (await UploadAsync(site, Theme("starter", "9.0.0"), users.Admin)).StatusCode);
        var shadowing = await UploadAsync(site, Theme("starter", "9.0.0"), users.Admin, ("replace", "true"));
        Assert.Equal(StatusCodes.Status200OK, shadowing.StatusCode);
        Assert.Contains("shadows-bundled", Codes(ApiClient.Json(shadowing)));
        var shadow = Item(ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct)), "starter");
        Assert.Equal(("installed", "9.0.0"), (shadow.GetProperty("origin").GetString(), shadow.GetProperty("version").GetString()));
        Assert.Equal(StatusCodes.Status204NoContent, (await DeleteAsync(site, "starter", users.Admin)).StatusCode);
        var bundled = Item(ApiClient.Json(await ApiClient.GetAsync(site, Themes, users.Admin, cancellationToken: Ct)), "starter");
        Assert.Equal("bundled", bundled.GetProperty("origin").GetString());
        Assert.NotEqual("9.0.0", bundled.GetProperty("version").GetString());

        // 审计：三次删除各一行 delete；删数据的那条在摘要里说明
        var deletes = (await AuditAsync(site, AuditObjectTypes.Theme)).Where(static e => e.Action == AuditActions.Delete).ToList();
        Assert.Equal(3, deletes.Count);
        Assert.Contains(deletes, static e => e.ObjectId == "acme" && e.Summary.Contains("连同它的设置", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 带程序集的主题包要管理插件的权限()
    {
        await using var factory = new SiteFactory();
        await using var site = await CreateSiteAsync(factory);
        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "designer", label = "设计", capabilities = new[] { Capabilities.SiteThemes } }, users.Admin, cancellationToken: Ct)).StatusCode);
        var designer = await CreateUserAsync(site, "designer1", "designer");
        var coded = Theme("coded", manifestExtra: """, "assembly": "Coded.dll" """, extra: [("Coded.dll", [0x4d, 0x5a])]);

        // 只有 site:themes：纯文件主题能装，带程序集的 422（强制也不行）
        Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("plain"), designer)).StatusCode);
        var refused = await UploadAsync(site, coded, designer, ("force", "true"), ("audit", "false"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, refused.StatusCode);
        var refusal = ApiClient.Json(refused);
        Assert.Contains("assembly-not-allowed", Codes(refusal));
        Assert.True(refusal.GetProperty("uploaded").GetProperty("hasAssembly").GetBoolean());

        // 管理员（有 site:plugins）：过了这一关
        var admin = await UploadAsync(site, coded, users.Admin, ("audit", "false"));
        Assert.DoesNotContain("assembly-not-allowed", Codes(ApiClient.Json(admin)));
        Assert.Equal(StatusCodes.Status201Created, admin.StatusCode);
    }

    [Fact]
    public async Task 只有管理主题权限时不能借主题启用插件也不能更新到带程序集的版本()
    {
        var feed = Path.Combine(Path.GetTempPath(), "netpress-tests", $"theme-api-feed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(feed);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(feed, "srcthm.1.0.0.nupkg"), Theme("srcthm", nuspecId: "srcthm"), Ct);
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, typeof(SeoPlugin), o => o.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));
            var users = await TestUsers.CreateAsync(site, Ct);
            var seo = TypePluginSource.Describe(typeof(SeoPlugin)).Id;
            Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "designer", label = "设计", capabilities = new[] { Capabilities.SiteThemes } }, users.Admin, cancellationToken: Ct)).StatusCode);
            var designer = await CreateUserAsync(site, "designer1", "designer");
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{seo}/disable", null, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("needy", manifestExtra: $$""", "requires": { "plugins": { "{{seo}}": "*" } } """), designer)).StatusCode);

            // 启用：要的插件装着而没启用，没有 site:plugins 不替他启用（409，码 plugin-inactive），站点不动
            var version = site.Shell.Descriptor.Version;
            var refused = await ApiClient.SendAsync(site, "POST", $"{Themes}/needy/activate", null, designer, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status409Conflict, refused.StatusCode);
            var missing = Assert.Single(ApiClient.Json(refused).GetProperty("missing").EnumerateArray());
            Assert.Equal(("plugin-inactive", seo), (missing.GetProperty("code").GetString(), missing.GetProperty("subject").GetString()));
            Assert.Equal(version, site.Shell.Descriptor.Version);
            Assert.DoesNotContain(site.Shell.Descriptor.Plugins, p => p.Id == seo);

            // 预览也不行：预览 Shell 里一并启用的插件同样执行代码
            var preview = await ApiClient.SendAsync(site, "POST", $"{Themes}/needy/preview", null, designer, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, preview.StatusCode);
            Assert.Contains("site:plugins", preview.Body, StringComparison.Ordinal);
            Assert.Equal(0, site.ShellHost.PreviewCount);

            // 从源装纯文件的版本可以；源上的新版本带程序集：更新同安装，要 site:plugins（422 assembly-not-allowed），已装的版本不动
            Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", $"{Themes}/install-from-source", new { id = "srcthm" }, designer, cancellationToken: Ct)).StatusCode);
            await File.WriteAllBytesAsync(Path.Combine(feed, "srcthm.1.1.0.nupkg"), Theme("srcthm", "1.1.0", nuspecId: "srcthm", manifestExtra: """, "assembly": "Coded.dll" """, extra: [("Coded.dll", [0x4d, 0x5a])]), Ct);
            var update = await ApiClient.SendAsync(site, "POST", $"{Themes}/srcthm/update", null, designer, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, update.StatusCode);
            Assert.Contains("assembly-not-allowed", Codes(ApiClient.Json(update)));
            Assert.Equal("1.0.0", Item(ApiClient.Json(await ApiClient.GetAsync(site, $"{Themes}/installed", users.Admin, cancellationToken: Ct)), "srcthm").GetProperty("version").GetString());

            // 管理员（有 site:plugins）：更新过了这一关，启用时一并启用要的插件
            Assert.DoesNotContain("assembly-not-allowed", Codes(ApiClient.Json(await ApiClient.SendAsync(site, "POST", $"{Themes}/srcthm/update", null, users.Admin, cancellationToken: Ct))));
            var activated = await ApiClient.SendAsync(site, "POST", $"{Themes}/needy/activate", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, activated.StatusCode);
            Assert.Equal([seo], ApiClient.Json(activated).GetProperty("autoEnabled").EnumerateArray().Select(static p => p.GetString()));
        }
        finally
        {
            try
            {
                Directory.Delete(feed, recursive: true);
            }
            catch (IOException)
            {
                // 留给系统临时目录清理
            }
        }
    }

    [Fact]
    public async Task 启用主题时要求没满足409且一并启用要的插件()
    {
        await using var factory = new SiteFactory();
        await using var site = await CreateSiteAsync(factory, typeof(SeoPlugin));
        var users = await TestUsers.CreateAsync(site, Ct);
        var seo = TypePluginSource.Describe(typeof(SeoPlugin)).Id;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{seo}/disable", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("lonely", manifestExtra: """, "requires": { "plugins": { "acme.missing": ">=1.0.0" } } """), users.Admin)).StatusCode);
        Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("needy", manifestExtra: $$""", "requires": { "plugins": { "{{seo}}": "*" } } """), users.Admin)).StatusCode);

        // 缺插件：409，extensions.missing 列出缺的；站点描述不动
        var version = site.Shell.Descriptor.Version;
        var unmet = await ApiClient.SendAsync(site, "POST", $"{Themes}/lonely/activate", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, unmet.StatusCode);
        var problem = ApiClient.Json(unmet);
        var missing = Assert.Single(problem.GetProperty("missing").EnumerateArray());
        Assert.Equal(("plugin-missing", "acme.missing", "lonely", ">=1.0.0"), (missing.GetProperty("code").GetString(), missing.GetProperty("subject").GetString(), missing.GetProperty("themeId").GetString(), missing.GetProperty("constraint").GetString()));
        Assert.Contains("acme.missing", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(version, site.Shell.Descriptor.Version);
        Assert.Equal("aurora", site.Shell.Descriptor.Theme);

        // 要的插件装着而没启用：一并启用，响应里 autoEnabled 与说明
        var activated = await ApiClient.SendAsync(site, "POST", $"{Themes}/needy/activate", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, activated.StatusCode);
        var descriptor = ApiClient.Json(activated);
        Assert.Equal("needy", descriptor.GetProperty("theme").GetString());
        Assert.Equal([seo], descriptor.GetProperty("autoEnabled").EnumerateArray().Select(static p => p.GetString()));
        Assert.Contains(seo, descriptor.GetProperty("plugins").EnumerateArray().Select(static p => p.GetString()));
        Assert.Contains("所需的插件", descriptor.GetProperty("message").GetString(), StringComparison.Ordinal);

        // 当前主题要的插件不能停用：409 带 requiredByTheme，不再提示 withDependents
        var blocked = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{seo}/disable?withDependents=true", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, blocked.StatusCode);
        var block = ApiClient.Json(blocked);
        Assert.Equal("needy", block.GetProperty("requiredByTheme").GetString());
        Assert.DoesNotContain("withDependents", block.GetProperty("detail").GetString(), StringComparison.Ordinal);

        // 普通的启用没有 autoEnabled
        var plain = ApiClient.Json(await ApiClient.SendAsync(site, "POST", $"{Themes}/aurora/activate", null, users.Admin, cancellationToken: Ct));
        Assert.False(plain.TryGetProperty("autoEnabled", out _));
    }

    [Fact]
    public async Task 上传端点放开Kestrel的请求体上限()
    {
        await using var factory = new SiteFactory();
        await using var site = await CreateSiteAsync(factory);
        var users = await TestUsers.CreateAsync(site, Ct);
        var maxPackage = site.HostServices.GetRequiredService<IOptions<PluginOptions>>().Value.MaxPackageSize;
        Assert.True(maxPackage > KestrelDefaultLimit, "包上限缺省就比 Kestrel 的请求体上限大，这个用例才有意义");

        // 超过 30 MB 的主题包（不压缩的随机内容）：两个上传端点把这次请求的上限放到包上限 + 余量，装得上
        var big = new byte[31 * 1024 * 1024];
        Random.Shared.NextBytes(big);
        var (body, contentType) = ApiClient.Multipart("file", "big.zip", Theme("big", extra: [("assets/big.bin", big)]), "application/zip");
        Assert.True(body.Length > KestrelDefaultLimit);
        var (status, limit) = await SendWithKestrelLimitAsync(site, "POST", $"{Themes}/install", body, contentType, users.Admin);
        Assert.Equal(StatusCodes.Status201Created, status);
        Assert.Equal(maxPackage + 1024 * 1024, limit);
        Assert.Contains(ApiClient.Json(await ApiClient.GetAsync(site, $"{Themes}/installed", users.Admin, cancellationToken: Ct)).EnumerateArray(), static t => t.GetProperty("id").GetString() == "big");

        var (_, pluginLimit) = await SendWithKestrelLimitAsync(site, "POST", "/api/v1/admin/plugins/install", body, contentType, users.Admin);
        Assert.Equal(maxPackage + 1024 * 1024, pluginLimit);

        // 别的端点不动 Kestrel 的上限：同样大的请求体 413
        var (rejected, unchanged) = await SendWithKestrelLimitAsync(site, "POST", $"{Themes}/install-from-source", body, "application/json", users.Admin);
        Assert.Equal(KestrelDefaultLimit, unchanged);
        Assert.NotEqual(StatusCodes.Status200OK, rejected);
        Assert.NotEqual(StatusCodes.Status201Created, rejected);
    }

    [Fact]
    public async Task 装包与卸包写审计日志()
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"theme-api-{Guid.NewGuid():N}");
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, configure: o =>
            {
                o.InstallDirectory = Path.Combine(root, "plugins");
                o.ShadowCopyDirectory = Path.Combine(root, "shadow");
            });
            var users = await TestUsers.CreateAsync(site, Ct);
            var (body, contentType) = ApiClient.Multipart("file", "hello-hooks.nupkg", PluginPackage(), "application/octet-stream");
            var installed = await site.SendAsync(new TestRequest("/api/v1/admin/plugins/install") { Method = "POST", RawBody = body, ContentType = contentType, User = users.Admin }, Ct);
            Assert.Equal(StatusCodes.Status200OK, installed.StatusCode);
            var pluginId = ApiClient.Json(installed).GetProperty("id").GetString()!;
            Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/admin/plugins/{pluginId}/package", null, users.Admin, cancellationToken: Ct)).StatusCode);

            var entries = (await AuditAsync(site, AuditObjectTypes.Plugin)).OrderBy(static e => e.Id).ToList();
            Assert.Equal([AuditActions.Install, AuditActions.Uninstall], entries.Select(static e => e.Action));
            Assert.All(entries, e => Assert.Equal((pluginId, users.Admin.GetUserId()), (e.ObjectId, e.UserId)));
            Assert.StartsWith($"安装插件包 {pluginId} ", entries[0].Summary, StringComparison.Ordinal);
            Assert.Equal($"删除插件包 {pluginId} 的全部版本", entries[1].Summary);
            Assert.Equal(64, entries[0].Details!.Value.GetProperty("sha256").GetString()!.Length);

            // 审计模块停用：不再记
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{TypePluginSource.Describe(typeof(AuditPlugin)).Id}/disable", null, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status201Created, (await UploadAsync(site, Theme("quiet"), users.Admin)).StatusCode);
            Assert.DoesNotContain(await AuditAsync(site, AuditObjectTypes.Theme), static e => e.ObjectId == "quiet" && e.Action == AuditActions.Install);
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 影子副本里的程序集还映射着：留给系统临时目录清理
            }
        }
    }

    private static async Task<TestSite> CreateSiteAsync(SiteFactory factory, Type? extra = null, Action<PluginOptions>? configure = null)
    {
        IReadOnlyList<TypePluginSource.Entry> plugins = extra is null ? [typeof(PostsPlugin), typeof(AuditPlugin)] : [typeof(PostsPlugin), typeof(AuditPlugin), extra];
        var site = await factory.CreateAsync(plugins, configure: configure is null ? null : kernel => kernel.ConfigurePlugins(configure), cancellationToken: Ct);

        // 夹具只构建不落盘：启动描述先存一次，启用主题时的乐观并发才对得上
        await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
        return site;
    }

    private static Task<TestResponse> UploadAsync(TestSite site, byte[] package, ClaimsPrincipal user, params (string Name, string Value)[] fields)
    {
        var (body, contentType) = ApiClient.Multipart("file", "theme.zip", package, "application/zip", fields);
        return site.SendAsync(new TestRequest($"{Themes}/install") { Method = "POST", RawBody = body, ContentType = contentType, User = user }, Ct);
    }

    private static Task<TestResponse> DeleteAsync(TestSite site, string id, ClaimsPrincipal user) =>
        ApiClient.SendAsync(site, "DELETE", $"{Themes}/{id}/package", null, user, cancellationToken: Ct);

    private static JsonElement Item(JsonElement list, string id) => Assert.Single(list.EnumerateArray(), t => t.GetProperty("id").GetString() == id);

    private static List<string> Codes(JsonElement result) => [.. result.GetProperty("findings").EnumerateArray().Select(static f => f.GetProperty("code").GetString()!)];

    private static async Task<IReadOnlyList<AuditEntry>> AuditAsync(TestSite site, string objectType)
    {
        await using var scope = site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IAuditLog>().QueryAsync(new AuditQuery { ObjectType = objectType, PageSize = AuditQuery.MaxPageSize }, Ct)).Items;
    }

    private static async Task<ClaimsPrincipal> CreateUserAsync(TestSite site, string name, string role)
    {
        await using var scope = site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.com", Roles = [role] }, TestUsers.Password, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return NetPressClaims.ForUser(result.User!.Id, name);
    }

    /// <summary>编译好的示例插件 HelloHooks 打成的 nupkg（根上 plugin.json，程序集在 <c>lib/net10.0/</c>）。</summary>
    private static byte[] PluginPackage()
    {
        var testDirectory = Path.GetDirectoryName(typeof(ThemePackageApiTests).Assembly.Location)!;
        var sample = Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "NetPress.Samples.HelloHooks", Path.GetFileName(testDirectory)));
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntryFromFile(Path.Combine(sample, "plugin.json"), "plugin.json");
            zip.CreateEntryFromFile(Path.Combine(sample, "NetPress.Samples.HelloHooks.dll"), "lib/net10.0/NetPress.Samples.HelloHooks.dll");
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// 像 Kestrel 那样带着 30,000,000 字节的请求体上限把请求送进 Shell 中间件：读正文时超过上限就抛 413（Kestrel 的做法），
    /// 端点路由中间件按端点元数据改上限。返回状态码与请求结束时的上限。
    /// </summary>
    private static async Task<(int Status, long? Limit)> SendWithKestrelLimitAsync(TestSite site, string method, string path, byte[] body, string contentType, ClaimsPrincipal user)
    {
        var limit = new BodySizeLimit();
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct, User = user };
        context.Features.Set<IHttpMaxRequestBodySizeFeature>(limit);
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection());
        context.Request.Method = method;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;
        context.Request.ContentType = contentType;
        context.Request.ContentLength = body.Length;
        context.Request.Body = new LimitedBody(body, limit);
        context.Response.Body = new MemoryStream();
        var accessor = site.HostServices.GetService<IHttpContextAccessor>();
        accessor?.HttpContext = context;
        try
        {
            await new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost).InvokeAsync(context);
        }
        catch (BadHttpRequestException ex)
        {
            // Kestrel 在这里回 413
            return (ex.StatusCode, limit.MaxRequestBodySize);
        }
        finally
        {
            accessor?.HttpContext = null;
        }

        return (context.Response.StatusCode, limit.MaxRequestBodySize);
    }

    private sealed class BodySizeLimit : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly { get; set; }

        public long? MaxRequestBodySize { get; set; } = KestrelDefaultLimit;
    }

    private sealed class BodyDetection : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    /// <summary>请求体：第一次读的时候按当时的上限查长度（之后上限就不能改了，同 Kestrel）。</summary>
    private sealed class LimitedBody(byte[] content, BodySizeLimit limit) : MemoryStream(content, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            Check();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Check();
            return base.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Check();
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check();
            return base.ReadAsync(buffer, cancellationToken);
        }

        private void Check()
        {
            limit.IsReadOnly = true;
            if (limit.MaxRequestBodySize is { } max && Length > max)
            {
                throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
            }
        }
    }
}
