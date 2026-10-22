using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>后台诊断端点 <c>/api/v1/admin/diagnostics</c>：Shell 构建、钩子表、注册表、加载器、插件健康、运行选项。</summary>
public sealed class DiagnosticsApiTests
{
    private const string Route = "/api/v1/admin/diagnostics";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 诊断端点给出构建钩子注册表与加载器()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 要 site:diagnostics：匿名 401，编辑 403
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Route, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Route, users.Editor, cancellationToken: Ct)).StatusCode);

        var response = await ApiClient.GetAsync(site, Route, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var body = ApiClient.Json(response);

        // shell：描述版本、构建时间、各步耗时（毫秒 double）、插件顺序、未回收的旧 Shell 数
        var shell = body.GetProperty("shell");
        Assert.Equal(site.Shell.Descriptor.Version, shell.GetProperty("version").GetInt64());
        Assert.False(shell.GetProperty("safeMode").GetBoolean());
        Assert.False(shell.TryGetProperty("safeModeError", out _), "没进安全模式就不该带原因");
        Assert.NotEmpty(shell.GetProperty("steps").EnumerateArray());
        Assert.All(shell.GetProperty("steps").EnumerateArray(), static s => Assert.True(s.GetProperty("elapsedMs").GetDouble() >= 0));
        Assert.True(shell.GetProperty("totalMs").GetDouble() > 0, "构建总耗时应为正");
        Assert.Contains(shell.GetProperty("pluginOrder").EnumerateArray(), static p => p.GetString()!.StartsWith("netpress.posts@", StringComparison.Ordinal));
        Assert.Equal(0, shell.GetProperty("retiredAlive").GetInt32());
        _ = shell.GetProperty("builtAt").GetDateTimeOffset();
        Assert.Empty(shell.GetProperty("warnings").EnumerateArray());

        // hooks：ApiPlugin 注册的 word-count 在里面，统计默认开
        var hooks = body.GetProperty("hooks");
        Assert.True(hooks.GetProperty("collectsStatistics").GetBoolean(), "统计现在默认开");
        var handlers = hooks.GetProperty("handlers").EnumerateArray().ToList();
        Assert.NotEmpty(handlers);
        var wordCount = Assert.Single(handlers, static h => h.GetProperty("id").GetString()!.EndsWith(".word-count", StringComparison.Ordinal));
        Assert.Equal("AsyncFilter", wordCount.GetProperty("kind").GetString());
        Assert.Equal("api.content-response[post]", wordCount.GetProperty("hook").GetString());
        Assert.Equal(0, wordCount.GetProperty("errors").GetInt64());
        Assert.False(wordCount.TryGetProperty("removedBy", out _), "没被移除就不该带 removedBy");
        Assert.All(handlers, static h => Assert.True(h.GetProperty("averageMs").GetDouble() >= 0));

        // registries：核心注册表归 netpress
        var registries = body.GetProperty("registries").EnumerateArray().ToList();
        Assert.NotEmpty(registries);
        Assert.Contains(registries, static r => r.GetProperty("pluginId").GetString() == "netpress");
        Assert.All(registries, static r => Assert.False(string.IsNullOrEmpty(r.GetProperty("implementation").GetString())));

        // loader：这个站点的插件都从默认上下文加载，没有可卸载的上下文
        var loader = body.GetProperty("loader");
        Assert.Empty(loader.GetProperty("unloaded").EnumerateArray());
        Assert.Equal(0, loader.GetProperty("leaked").GetInt32());
        _ = loader.GetProperty("loaded").EnumerateArray();

        // plugins + options
        var plugins = body.GetProperty("plugins");
        Assert.Empty(plugins.GetProperty("faulted").EnumerateArray());
        Assert.Empty(plugins.GetProperty("suspended").EnumerateArray());
        Assert.Equal(0, plugins.GetProperty("trips").GetInt32());
        Assert.Empty(plugins.GetProperty("updates").EnumerateArray());
        var options = body.GetProperty("options");
        Assert.True(options.GetProperty("allowRuntimeInstall").GetBoolean());
        Assert.True(options.GetProperty("autoSuspend").GetBoolean());
        Assert.True(options.GetProperty("updateCheckIntervalSeconds").GetDouble() > 0);
        Assert.True(options.GetProperty("syncPackages").GetBoolean());

        // 子路径返回的是同一块数据
        Assert.Equal(
            shell.GetProperty("version").GetInt64(),
            ApiClient.Json(await ApiClient.GetAsync(site, Route + "/shell", users.Admin, cancellationToken: Ct)).GetProperty("version").GetInt64());
        Assert.Equal(handlers.Count, ApiClient.Json(await ApiClient.GetAsync(site, Route + "/hooks", users.Admin, cancellationToken: Ct)).GetProperty("handlers").GetArrayLength());
        Assert.Equal(registries.Count, ApiClient.Json(await ApiClient.GetAsync(site, Route + "/registries", users.Admin, cancellationToken: Ct)).GetArrayLength());
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, Route + "/loader", users.Admin, cancellationToken: Ct)).GetProperty("leaked").GetInt32());
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, Route + "/plugins", users.Admin, cancellationToken: Ct)).GetProperty("trips").GetInt32());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Route + "/hooks", users.Editor, cancellationToken: Ct)).StatusCode);
    }
}

/// <summary>插件更新、回滚、自动更新与熔断的管理 API。插件源是个本地目录，里头放同一个示例程序集打的两个版本。</summary>
public sealed class PluginUpdateApiTests
{
    /// <summary>更新用例里的插件 ID（也是包 ID：内核按插件 ID 去插件源上找新版本）。</summary>
    private const string PluginId = "netpress.tests.updatable";

    private const string AssemblyFile = "NetPress.Samples.HelloHooks.dll";
    private const string Older = "1.0.0";
    private const string Newer = "1.1.0";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>示例插件的输出目录：与本测试程序集同一配置。</summary>
    private static string SampleDirectory
    {
        get
        {
            var testDirectory = Path.GetDirectoryName(typeof(PluginUpdateApiTests).Assembly.Location)!;
            var configuration = Path.GetFileName(testDirectory);
            return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "NetPress.Samples.HelloHooks", configuration));
        }
    }

    [Fact]
    public async Task 检查更新后更新回滚与开关自动更新()
    {
        var root = TempRoot();
        try
        {
            var feed = Path.Combine(root, "feed");
            Pack(feed, Older);
            Pack(feed, Newer);
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, root, o => o.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));
            var users = await TestUsers.CreateAsync(site, Ct);

            // 先装并启用旧版本
            var installed = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/install-from-source", new { id = PluginId, version = Older, enable = true }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, installed.StatusCode);
            Assert.Equal(Older, ApiClient.Json(installed).GetProperty("version").GetString());
            Assert.Contains($"{PluginId}@{Older}", await PluginOrderAsync(site, users.Admin));

            // 还没查过源：updates 为空
            Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/updates", users.Admin, cancellationToken: Ct)).GetProperty("available").EnumerateArray());

            // 查一遍源：看到 1.1.0；插件列表的 updateAvailable 跟着亮
            var found = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/updates/check", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, found.StatusCode);
            var update = Assert.Single(ApiClient.Json(found).GetProperty("available").EnumerateArray());
            Assert.Equal(PluginId, update.GetProperty("id").GetString());
            Assert.Equal(Older, update.GetProperty("current").GetString());
            Assert.Equal(Newer, update.GetProperty("latest").GetString());
            Assert.Equal("local", update.GetProperty("source").GetString());
            Assert.Contains(await ListAsync(site, users.Admin), p => p.GetProperty("id").GetString() == PluginId && p.GetProperty("updateAvailable").GetString() == Newer);

            // 更新：体里给版本，200 带 from / to，站点描述切到新版本
            var updated = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{PluginId}/update", new { version = Newer }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
            Assert.Equal(Older, ApiClient.Json(updated).GetProperty("from").GetString());
            Assert.Equal(Newer, ApiClient.Json(updated).GetProperty("to").GetString());
            Assert.Contains($"{PluginId}@{Newer}", await PluginOrderAsync(site, users.Admin));

            // 更新过的插件进观察期，可用更新也不再列出
            var updates = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/updates", users.Admin, cancellationToken: Ct));
            Assert.Empty(updates.GetProperty("available").EnumerateArray());
            var observation = Assert.Single(updates.GetProperty("observations").EnumerateArray());
            Assert.Equal(Older, observation.GetProperty("from").GetString());
            Assert.Equal(Newer, observation.GetProperty("to").GetString());

            // 回滚：回到旧版本（旧包还在）
            var rolled = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{PluginId}/rollback", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, rolled.StatusCode);
            Assert.Equal(Newer, ApiClient.Json(rolled).GetProperty("from").GetString());
            Assert.Equal(Older, ApiClient.Json(rolled).GetProperty("to").GetString());
            Assert.Contains($"{PluginId}@{Older}", await PluginOrderAsync(site, users.Admin));

            // 没升级过的插件没有上一版本可回：422
            var noPrevious = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/netpress.posts/rollback", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, noPrevious.StatusCode);
            Assert.Contains("没有记录上一版本", ApiClient.Json(noPrevious).GetProperty("detail").GetString(), StringComparison.Ordinal);

            // 自动更新：开了之后插件列表里看得到
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/admin/plugins/{PluginId}/auto-update", new { enabled = true }, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Contains(await ListAsync(site, users.Admin), p => p.GetProperty("id").GetString() == PluginId && p.GetProperty("autoUpdate").GetBoolean());
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/admin/plugins/{PluginId}/auto-update", new { enabled = false }, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.DoesNotContain(await ListAsync(site, users.Admin), p => p.GetProperty("id").GetString() == PluginId && p.GetProperty("autoUpdate").GetBoolean());

            // 没有激活记录的插件 404；没启用的插件更新也是 404
            Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/plugins/netpress.tests.nope/auto-update", new { enabled = true }, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/netpress.tests.nope/update", null, users.Admin, cancellationToken: Ct)).StatusCode);

            // 要 site:plugins
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/updates/check", null, users.Editor, cancellationToken: Ct)).StatusCode);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 手动熔断与恢复插件()
    {
        var root = TempRoot();
        try
        {
            var feed = Path.Combine(root, "feed");
            Pack(feed, Older);
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, root, o => o.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));
            var users = await TestUsers.CreateAsync(site, Ct);
            Assert.Equal(
                StatusCodes.Status200OK,
                (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/install-from-source", new { id = PluginId, version = Older, enable = true }, users.Admin, cancellationToken: Ct)).StatusCode);

            // 没被熔断的插件不能恢复：404
            Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{PluginId}/resume", null, users.Admin, cancellationToken: Ct)).StatusCode);

            // 手动熔断：从站点描述里拿掉，激活状态记下原因
            var suspended = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{PluginId}/suspend", new { reason = "压测时打满了线程池" }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, suspended.StatusCode);
            var entry = Assert.Single(await ListAsync(site, users.Admin), p => p.GetProperty("id").GetString() == PluginId);
            Assert.True(entry.GetProperty("suspended").GetBoolean());
            Assert.False(entry.GetProperty("enabled").GetBoolean(), "被熔断的插件不在站点描述里");
            Assert.Equal("压测时打满了线程池", entry.GetProperty("suspendedReason").GetString());

            // 诊断页也看得到，熔断次数加一
            var plugins = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/plugins", users.Admin, cancellationToken: Ct));
            Assert.Equal(1, plugins.GetProperty("trips").GetInt32());
            var record = Assert.Single(plugins.GetProperty("suspended").EnumerateArray());
            Assert.Equal(PluginId, record.GetProperty("id").GetString());
            Assert.Equal("压测时打满了线程池", record.GetProperty("reason").GetString());
            Assert.DoesNotContain($"{PluginId}@{Older}", await PluginOrderAsync(site, users.Admin));

            // 内置模块不熔断：409
            Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/netpress.posts/suspend", new { reason = "试试" }, users.Admin, cancellationToken: Ct)).StatusCode);

            // 恢复：加回站点描述，标记清掉
            var resumed = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{PluginId}/resume", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, resumed.StatusCode);
            var back = Assert.Single(await ListAsync(site, users.Admin), p => p.GetProperty("id").GetString() == PluginId);
            Assert.False(back.GetProperty("suspended").GetBoolean());
            Assert.True(back.GetProperty("enabled").GetBoolean());
            Assert.Contains($"{PluginId}@{Older}", await PluginOrderAsync(site, users.Admin));
            Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/plugins", users.Admin, cancellationToken: Ct)).GetProperty("suspended").EnumerateArray());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 不可变部署模式不能更新也不能删包()
    {
        var root = TempRoot();
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, root, static o => o.AllowRuntimeInstall = false);
            var users = await TestUsers.CreateAsync(site, Ct);

            var denied = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{PluginId}/update", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
            Assert.Equal("不可变部署模式", ApiClient.Json(denied).GetProperty("title").GetString());

            var kept = await ApiClient.SendAsync(site, "DELETE", $"/api/v1/admin/plugins/{PluginId}/package", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, kept.StatusCode);
            Assert.Equal("不可变部署模式", ApiClient.Json(kept).GetProperty("title").GetString());

            // 诊断页照常可读，options 里能看出是不可变部署
            Assert.False(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics", users.Admin, cancellationToken: Ct)).GetProperty("options").GetProperty("allowRuntimeInstall").GetBoolean());
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static async Task<IReadOnlyList<JsonElement>> ListAsync(TestSite site, ClaimsPrincipal user) =>
        [.. ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins", user, cancellationToken: Ct)).GetProperty("plugins").EnumerateArray()];

    /// <summary>当前 Shell 的插件加载顺序（<c>id@version</c>）：启用的是哪个版本只有它说得准。</summary>
    private static async Task<IReadOnlyList<string>> PluginOrderAsync(TestSite site, ClaimsPrincipal user) =>
        [.. ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/shell", user, cancellationToken: Ct))
            .GetProperty("pluginOrder").EnumerateArray().Select(static p => p.GetString()!)];

    private static async Task<TestSite> CreateSiteAsync(SiteFactory factory, string root, Action<PluginOptions> plugins)
    {
        var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(ApiPlugin)],
            configure: kernel => kernel.ConfigurePlugins(o =>
            {
                o.InstallDirectory = Path.Combine(root, "plugins");
                o.ShadowCopyDirectory = Path.Combine(root, "shadow");
                plugins(o);
            }),
            cancellationToken: Ct);
        await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
        return site;
    }

    /// <summary>把示例插件的程序集打成「插件 ID = 包 ID」的某个版本，放进本地目录插件源。</summary>
    private static void Pack(string feed, string version)
    {
        var manifestPath = Path.Combine(SampleDirectory, "plugin.json");
        Assert.True(File.Exists(manifestPath), $"示例插件尚未编译：{SampleDirectory}");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["id"] = PluginId;
        manifest["name"] = "可更新的测试插件";
        manifest["version"] = version;

        Directory.CreateDirectory(feed);
        using var package = new FileStream(Path.Combine(feed, $"{PluginId}.{version}.nupkg"), FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(package, ZipArchiveMode.Create);
        Add(zip, "plugin.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        Add(zip, $"{PluginId}.nuspec", Encoding.UTF8.GetBytes($"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
              <metadata>
                <id>{PluginId}</id>
                <version>{version}</version>
                <description>可更新的测试插件</description>
                <authors>NetPress</authors>
              </metadata>
            </package>
            """));
        Add(zip, $"lib/net10.0/{AssemblyFile}", File.ReadAllBytes(Path.Combine(SampleDirectory, AssemblyFile)));
    }

    private static void Add(ZipArchive zip, string entryName, byte[] content)
    {
        using var target = zip.CreateEntry(entryName).Open();
        target.Write(content);
    }

    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "netpress-tests", $"update-{Guid.NewGuid():N}");

    private static void Cleanup(string root)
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
            // Windows 上被加载的程序集文件处于锁定状态，留给系统临时目录清理
        }
    }
}
