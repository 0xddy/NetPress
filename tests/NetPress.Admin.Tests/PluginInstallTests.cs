using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>添加插件页（35 P20），三条场景：搜索插件源 → 没有插件能力的用户看不到 → 哈希不对不装也不能强制 → 从地址安装时本机地址被拒 → 审计有错误时列出发现、强制后装上 → 从源安装并启用；上传安装不启用；不可变部署模式。</summary>
public sealed partial class PluginInstallTests
{
    private const string Path20 = "/admin/plugins/add";
    private const string PluginId = "acme.install";
    private const string NeedsId = "acme.needs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 搜索源能力哈希审计与安装启用()
    {
        await using var site = await InstallSite.CreateAsync(Ct);

        // —— 步骤：搜索插件源列出包 ——
        var blank = await site.GetAsync(Path20, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, blank.StatusCode);
        Assert.Contains("name=\"q\"", blank.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"_handler\" value=\"source\"", blank.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"_handler\" value=\"upload\"", blank.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"_handler\" value=\"url\"", blank.Body, StringComparison.Ordinal);   // 上传区里的「从地址安装」
        Assert.Contains("placeholder=\"https://example.com/packages/MyPlugin.1.0.0.nupkg\"", blank.Body, StringComparison.Ordinal);
        Assert.Contains("source=local\"", blank.Body, StringComparison.Ordinal);   // 插件源是筛选条左边的链接

        var found = await site.GetAsync(Path20 + "?q=acme", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, found.StatusCode);
        Assert.Contains(PluginId, found.Body, StringComparison.Ordinal);
        Assert.Contains("install=" + PluginId, found.Body, StringComparison.Ordinal);

        var dialog = await site.GetAsync(Path20 + "?q=acme&install=" + PluginId, site.Admin, Ct);
        Assert.Contains("name=\"version\"", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"enable\"", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"audit\"", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"force\"", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"sha256\"", dialog.Body, StringComparison.Ordinal);

        var empty = await site.GetAsync(Path20 + "?q=没有这个包", site.Admin, Ct);
        Assert.Contains("没有匹配的插件", empty.Body, StringComparison.Ordinal);

        // —— 步骤：没有插件能力的用户看不到这一页 ——
        var denied = await site.GetAsync(Path20, site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.Contains("没有权限", denied.Body, StringComparison.Ordinal);

        // —— 步骤：哈希不对不装也不能强制 ——
        var (badHash, badHashHeaders) = await FormAsync(site, "source", ("id", PluginId), ("sha256", new string('0', 64)));
        var mismatch = await site.FormAsync(Path20, badHash, site.Admin, badHashHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, mismatch.StatusCode);
        Assert.Contains("没有安装", mismatch.Body, StringComparison.Ordinal);
        Assert.Contains("hash", mismatch.Body, StringComparison.Ordinal);
        Assert.Contains("不能越过", mismatch.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">重试<", mismatch.Body, StringComparison.Ordinal);
        Assert.Null(site.Installed(PluginId));

        // —— 步骤：从地址安装：本机地址缺省不下载，同上传的失败一样出对话框，一句话说清 ——
        var (fromUrl, fromUrlHeaders) = await FormAsync(site, "url", ("url", "http://127.0.0.1:9/acme.install.1.0.0.nupkg"), ("audit", "1"));
        var refused = await site.FormAsync(Path20, fromUrl, site.Admin, fromUrlHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, refused.StatusCode);
        Assert.Contains("没有安装「acme.install.1.0.0.nupkg」", refused.Body, StringComparison.Ordinal);
        Assert.Contains("Plugins:AllowPrivatePackageUrls", refused.Body, StringComparison.Ordinal);
        Assert.Contains("返回上传", refused.Body, StringComparison.Ordinal);
        Assert.Null(site.Installed(PluginId));

        // —— 步骤：审计有错误时列出发现，强制后装上 ——
        var (audit, auditHeaders) = await FormAsync(site, "source", ("id", NeedsId), ("audit", "1"));
        var blocked = await site.FormAsync(Path20, audit, site.Admin, auditHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, blocked.StatusCode);
        Assert.Contains("审计发现", blocked.Body, StringComparison.Ordinal);
        Assert.Contains("dependency-missing", blocked.Body, StringComparison.Ordinal);
        Assert.Contains("可强制", blocked.Body, StringComparison.Ordinal);
        Assert.Contains(">重试<", blocked.Body, StringComparison.Ordinal);
        Assert.Null(site.Installed(NeedsId));

        var (retry, retryHeaders) = await FormAsync(site, "source", ("id", NeedsId), ("audit", "1"), ("force", "1"));
        var forced = await site.FormAsync(Path20, retry, site.Admin, retryHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, forced.StatusCode);
        Assert.Contains("已安装", forced.Body, StringComparison.Ordinal);
        Assert.Equal("1.0.0", site.Installed(NeedsId));

        // —— 步骤：从插件源安装并启用 ——
        var (fields, headers) = await FormAsync(site, "source", ("id", PluginId), ("version", "1.0.0"), ("enable", "1"), ("audit", "1"));
        var posted = await site.FormAsync(Path20, fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("已安装", posted.Body, StringComparison.Ordinal);
        Assert.Contains("已生效，描述版本", posted.Body, StringComparison.Ordinal);
        Assert.Contains(Sha256(InstallSite.Package()), posted.Body, StringComparison.Ordinal);

        Assert.Equal("1.0.0", site.Installed(PluginId));
        Assert.Contains(site.Site.ShellHost.Current.Descriptor.Plugins, p => p.Id == PluginId);
    }

    [Fact]
    public async Task 上传安装不启用()
    {
        await using var site = await InstallSite.CreateAsync(Ct);
        var (fields, headers) = await FormAsync(site, "upload");

        var posted = await site.MultipartAsync(Path20, [("file", PluginId + ".1.0.0.nupkg", InstallSite.Package(), "application/octet-stream")], fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("已安装", posted.Body, StringComparison.Ordinal);
        Assert.Contains("未启用", posted.Body, StringComparison.Ordinal);
        Assert.Contains("去启用", posted.Body, StringComparison.Ordinal);

        Assert.Equal("1.0.0", site.Installed(PluginId));
        Assert.DoesNotContain(site.Site.ShellHost.Current.Descriptor.Plugins, p => p.Id == PluginId);
    }

    [Fact]
    public async Task 同ID上传覆盖已启用插件且回滚包只出现在详情()
    {
        await using var site = await InstallSite.CreateAsync(Ct);
        var installer = site.Site.HostServices.GetRequiredService<IPluginInstaller>();
        using var original = new MemoryStream(InstallSite.Package());
        Assert.True((await installer.InstallAsync(original, cancellationToken: Ct)).Succeeded);

        const string list = "/admin/plugins";
        const string versions = list + "/" + PluginId + "?section=versions";
        var actionPath = Endpoints.PluginActionEndpoints.PluginsPath;
        var (fields, headers) = await FormAsync(site, "plugins", ("action", $"enable:{PluginId}"), ("returnUrl", list));
        Assert.Equal(StatusCodes.Status302Found, (await site.FormAsync(actionPath, fields, site.Admin, headers, Ct)).StatusCode);

        // 即使没有勾选「安装后启用」，覆盖后仍启用新版，旧包从安装目录移除。
        var (uploadFields, uploadHeaders) = await FormAsync(site, "upload");
        var upload = await site.MultipartAsync(Path20, [("file", $"{PluginId}.1.1.0.nupkg", InstallSite.Package(version: "1.1.0"), "application/octet-stream")], uploadFields, site.Admin, uploadHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, upload.StatusCode);
        Assert.Contains("已覆盖已有插件", upload.Body, StringComparison.Ordinal);
        Assert.Equal("1.1.0", Assert.Single(installer.Installed(), p => p.Id == PluginId).Version);
        Assert.Contains(site.Site.ShellHost.Current.Descriptor.Plugins, p => p.Id == PluginId && p.Version.ToNormalizedString() == "1.1.0");

        // 独立的更新入口仍保留回滚包，但列表与筛选继续按插件计数。
        var updater = site.Site.HostServices.GetRequiredService<IPluginUpdater>();
        Assert.True((await updater.UpdateAsync(PluginId, "1.2.0", Ct)).Succeeded);
        foreach (var query in new[] { "", "?filter=enabled", "?filter=installed", "?q=acme" })
        {
            var page = await site.GetAsync(list + query, site.Admin, Ct);
            Assert.Single(Regex.Matches(page.Body, $"<tr[^>]*data-plugin=\"{Regex.Escape(PluginId)}\" data-name="));
            Assert.Contains(">1.2.0</span>", page.Body, StringComparison.Ordinal);
        }
        Assert.DoesNotContain($"data-plugin=\"{PluginId}\"", (await site.GetAsync(list + "?filter=disabled", site.Admin, Ct)).Body, StringComparison.Ordinal);

        var active = await site.GetAsync(versions + "&uninstall=1.2.0", site.Admin, Ct);
        Assert.DoesNotContain("id=\"np-plugin-uninstall\"", active.Body, StringComparison.Ordinal);
        Assert.Contains("uninstall=1.1.0", active.Body, StringComparison.Ordinal);
        var confirm = await site.GetAsync(versions + "&uninstall=1.1.0", site.Admin, Ct);
        Assert.Contains("id=\"np-plugin-uninstall\"", confirm.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"version\" value=\"1.1.0\"", confirm.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"deleteData\"", confirm.Body, StringComparison.Ordinal);

        var (remove, removeHeaders) = await FormAsync(site, "plugins", ("action", $"uninstall:{PluginId}"), ("version", "1.1.0"), ("confirm", "1"), ("returnUrl", versions));
        Assert.Equal(versions, (await site.FormAsync(actionPath, remove, site.Admin, removeHeaders, Ct)).Headers.Location.ToString());
        var kept = Assert.Single(installer.Installed(), p => p.Id == PluginId);
        Assert.Equal("1.2.0", kept.Version);
        Assert.Contains(site.Site.ShellHost.Current.Descriptor.Plugins, p => p.Id == PluginId && p.Version.ToNormalizedString() == kept.Version);
    }

    [Fact]
    public async Task 不可变部署模式只出横幅提交是403()
    {
        await using var site = await InstallSite.CreateAsync(Ct, runtimeInstall: false);

        var page = await site.GetAsync(Path20, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("不可变部署模式", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"q\"", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"file\"", page.Body, StringComparison.Ordinal);

        var (fields, headers) = await FormAsync(site, "source", ("id", PluginId));
        var posted = await site.FormAsync(Path20, fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, posted.StatusCode);
        Assert.Null(site.Installed(PluginId));

        var (fromUrl, fromUrlHeaders) = await FormAsync(site, "url", ("url", "https://example.com/acme.install.1.0.0.nupkg"));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(Path20, fromUrl, site.Admin, fromUrlHeaders, Ct)).StatusCode);
    }

    /// <summary>取防伪令牌与 cookie，拼一张表单；<paramref name="handler"/> 是 <c>@formname</c>（source / upload）。</summary>
    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(InstallSite site, string handler, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path20, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };

        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    /// <summary>
    /// 一个带后台、本地目录插件源与安装目录的站点：源里放两个包，一个能装（<c>acme.install</c>），
    /// 一个清单依赖没装的插件、审计会给 <c>dependency-missing</c> 错误（<c>acme.needs</c>）。
    /// 包里的主程序集借示例插件 HelloHooks 编译出来的真程序集，审计读元数据那一步才有东西可读。
    /// </summary>
    private sealed class InstallSite : IAsyncDisposable
    {
        private const string AssemblyFile = "NetPress.Samples.HelloHooks.dll";

        private static readonly Dictionary<(string Id, string Version), byte[]> Packages = [];

        private readonly ShellFixture _fixture = new();
        private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "netpress-tests", $"p20-{Guid.NewGuid():N}");

        public TestSite Site { get; private set; } = null!;

        public ClaimsPrincipal Admin { get; private set; } = null!;

        public ClaimsPrincipal Subscriber { get; private set; } = null!;

        public static async Task<InstallSite> CreateAsync(CancellationToken cancellationToken, bool runtimeInstall = true)
        {
            var result = new InstallSite();
            var feed = System.IO.Path.Combine(result._root, "feed");
            Directory.CreateDirectory(feed);
            await File.WriteAllBytesAsync(System.IO.Path.Combine(feed, $"{PluginId}.1.0.0.nupkg"), Package(), cancellationToken);
            await File.WriteAllBytesAsync(System.IO.Path.Combine(feed, $"{PluginId}.1.2.0.nupkg"), Package(version: "1.2.0"), cancellationToken);
            await File.WriteAllBytesAsync(System.IO.Path.Combine(feed, $"{NeedsId}.1.0.0.nupkg"), Package(NeedsId, ["acme.helper"]), cancellationToken);

            result.Site = await result._fixture.CreateSiteAsync(
                new TestSiteOptions
                {
                    DatabasePath = System.IO.Path.Combine(result._root, "site.db"),
                    UploadsDirectory = System.IO.Path.Combine(result._root, "uploads"),
                },
                plugins: [],
                configure: kernel => kernel.ConfigurePlugins(options =>
                {
                    options.AllowRuntimeInstall = runtimeInstall;
                    options.InstallDirectory = System.IO.Path.Combine(result._root, "plugins");
                    options.ShadowCopyDirectory = System.IO.Path.Combine(result._root, "shadow");
                    options.SyncPackages = false;
                    options.UpdateObservationPeriod = TimeSpan.Zero;
                    options.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed });
                }),
                cancellationToken: cancellationToken);

            // 「装完启用」要把新描述写回存储：存储里先有当前版本，保存才不冲突
            await result.Site.Store.SaveAsync(result.Site.Shell.Descriptor, cancellationToken);
            await using var scope = result.Site.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            result.Admin = await Create(users, "admin", CoreRoles.Administrator, cancellationToken);
            result.Subscriber = await Create(users, "subscriber", CoreRoles.Subscriber, cancellationToken);
            return result;
        }

        /// <summary>拼一个最小插件包：<c>plugin.json</c> + <c>lib/net10.0/</c> 下的主程序集 + nuspec（包 ID = 插件 ID）。
        /// zip 条目带时间戳，每次拼的字节都不同，所以按 ID 和版本记住第一次的结果：测试才能断言包的 SHA-256。</summary>
        public static byte[] Package(string id = PluginId, IReadOnlyList<string>? dependencies = null, string version = "1.0.0")
        {
            lock (Packages)
            {
                if (!Packages.TryGetValue((id, version), out var cached))
                {
                    cached = Build(id, dependencies, version);
                    Packages[(id, version)] = cached;
                }

                return cached;
            }
        }

        private static byte[] Build(string id, IReadOnlyList<string>? dependencies, string version)
        {
            var dependsOn = dependencies is { Count: > 0 }
                ? ",\n  \"dependencies\": { " + string.Join(", ", dependencies.Select(static d => $"\"{d}\": \"*\"")) + " }"
                : "";
            var manifest = $$"""
                {
                  "id": "{{id}}",
                  "name": "安装测试插件",
                  "version": "{{version}}",
                  "assembly": "{{AssemblyFile}}"{{dependsOn}}
                }
                """;
            var nuspec = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{id}</id>
                    <version>{version}</version>
                    <description>安装测试</description>
                    <authors>netpress</authors>
                  </metadata>
                </package>
                """;

            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                Add(zip, "plugin.json", Encoding.UTF8.GetBytes(manifest));
                Add(zip, "lib/net10.0/" + AssemblyFile, File.ReadAllBytes(System.IO.Path.Combine(SampleDirectory, AssemblyFile)));
                Add(zip, id + ".nuspec", Encoding.UTF8.GetBytes(nuspec));
            }

            return buffer.ToArray();
        }

        public Task<TestResponse> GetAsync(string path, ClaimsPrincipal? user, CancellationToken cancellationToken) =>
            Site.SendAsync(new TestRequest(path) { User = user }, cancellationToken);

        public Task<TestResponse> FormAsync(string path, IEnumerable<KeyValuePair<string, string>> fields, ClaimsPrincipal? user, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken) =>
            Site.SendAsync(new TestRequest(path)
            {
                Method = "POST",
                User = user,
                Body = string.Join('&', fields.Select(static kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))),
                ContentType = "application/x-www-form-urlencoded",
                Headers = headers,
            }, cancellationToken);

        public Task<TestResponse> MultipartAsync(
            string path,
            IEnumerable<(string Field, string FileName, byte[] Content, string Mime)> files,
            IEnumerable<KeyValuePair<string, string>> fields,
            ClaimsPrincipal? user,
            IReadOnlyDictionary<string, string> headers,
            CancellationToken cancellationToken)
        {
            var boundary = "----np" + Guid.NewGuid().ToString("N");
            using var stream = new MemoryStream();
            foreach (var (name, value) in fields)
            {
                stream.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n"));
            }

            foreach (var (field, fileName, content, mime) in files)
            {
                stream.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{field}\"; filename=\"{fileName}\"\r\nContent-Type: {mime}\r\n\r\n"));
                stream.Write(content);
                stream.Write(Encoding.UTF8.GetBytes("\r\n"));
            }

            stream.Write(Encoding.UTF8.GetBytes($"--{boundary}--\r\n"));
            return Site.SendAsync(new TestRequest(path)
            {
                Method = "POST",
                User = user,
                RawBody = stream.ToArray(),
                ContentType = "multipart/form-data; boundary=" + boundary,
                Headers = headers,
            }, cancellationToken);
        }

        /// <summary>已安装的某个包的版本；没装为 <see langword="null"/>。</summary>
        public string? Installed(string id)
        {
            using var scope = Site.CreateScope();
            return scope.ServiceProvider.GetRequiredService<IPluginInstaller>().Installed().FirstOrDefault(p => p.Id == id)?.Version;
        }

        public async ValueTask DisposeAsync()
        {
            await _fixture.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(_root))
                {
                    Directory.Delete(_root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 加载上下文回收前程序集仍被锁定
            }
        }

        /// <summary>示例插件的输出目录：与本测试程序集同一配置（artifacts/bin/{项目}/{debug|release}）。</summary>
        private static string SampleDirectory
        {
            get
            {
                var testDirectory = System.IO.Path.GetDirectoryName(typeof(InstallSite).Assembly.Location)!;
                var configuration = System.IO.Path.GetFileName(testDirectory);
                return System.IO.Path.GetFullPath(System.IO.Path.Combine(testDirectory, "..", "..", "NetPress.Samples.HelloHooks", configuration));
            }
        }

        private static void Add(ZipArchive zip, string path, byte[] content)
        {
            using var entry = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
            entry.Write(content);
        }

        private static async Task<ClaimsPrincipal> Create(IUserDirectory users, string name, string role, CancellationToken cancellationToken)
        {
            var result = await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.com", DisplayName = name + "显示名", Roles = [role] }, "secret-pass-1", cancellationToken);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return NetPressClaims.ForUser(result.User!.Id, name);
        }
    }
}
