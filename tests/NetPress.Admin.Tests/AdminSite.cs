using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.ClassicEditor;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>起一个带后台的完整站点（SQLite 临时库），并建好五种核心角色的用户。</summary>
internal sealed class AdminSite : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "netpress-tests", $"admin-{Guid.NewGuid():N}.db");
    private readonly string _uploads = Path.Combine(Path.GetTempPath(), "netpress-tests", $"admin-uploads-{Guid.NewGuid():N}");
    private readonly ShellFixture _fixture = new();

    public const string Password = "secret-pass-1";

    /// <summary>独立 Liquid 主题夹具目录：指定 Aurora 的模板、主题能力等场景起站点时用它。</summary>
    public static string ThemesPath { get; } =
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(AdminSite).Assembly.Location)!, "..", "..", "..", "..", "tests", "Fixtures", "themes"));

    public TestSite Site { get; private set; } = null!;

    public ClaimsPrincipal Admin { get; private set; } = null!;

    public ClaimsPrincipal Editor { get; private set; } = null!;

    public ClaimsPrincipal Author { get; private set; } = null!;

    public ClaimsPrincipal Subscriber { get; private set; } = null!;

    /// <summary>投稿者：能写草稿、提交审核，不能发布。</summary>
    public ClaimsPrincipal Contributor { get; private set; } = null!;

    public static Task<AdminSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, CancellationToken cancellationToken) =>
        CreateAsync(plugins, themesPath: null, theme: null, cancellationToken);

    /// <summary>起一个启用经典编辑器并允许切换的站点，供经典界面的场景使用。</summary>
    public static async Task<AdminSite> CreateWithClassicEditorAsync(
        IReadOnlyList<TypePluginSource.Entry> plugins,
        CancellationToken cancellationToken,
        string? themesPath = null,
        string? theme = null,
        Action<IServiceCollection>? hostServices = null)
    {
        var site = await CreateAsync([.. plugins, typeof(ClassicEditorPlugin)], themesPath, theme, install: true, hostServices, cancellationToken);
        try
        {
            await using var scope = site.Site.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IClassicEditor>()
                .SaveSettingsAsync(new ClassicEditorSettings(AllowSwitching: true), cancellationToken);
            return site;
        }
        catch
        {
            await site.DisposeAsync();
            throw;
        }
    }

    /// <summary>起一个没装过的站点：没有站点行、没有存着的站点描述、没有用户（安装向导 P27 的测试用）。</summary>
    public static Task<AdminSite> CreateUninstalledAsync(IReadOnlyList<TypePluginSource.Entry> plugins, CancellationToken cancellationToken) =>
        CreateAsync(plugins, themesPath: null, theme: null, install: false, cancellationToken);

    /// <summary>起站点时指定主题目录与启用的主题（主题页测试用；省略时不装主题）。</summary>
    public static Task<AdminSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, string? themesPath, string? theme, CancellationToken cancellationToken, Action<IServiceCollection>? hostServices = null, IConfiguration? configuration = null) =>
        CreateAsync(plugins, themesPath, theme, install: true, hostServices, cancellationToken, configuration);

    /// <summary>起站点时往宿主容器里再加服务（在后台子系统之后调用，所以能覆盖 <see cref="AdminOptions"/> 这类单例）。</summary>
    public static Task<AdminSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, Action<IServiceCollection> hostServices, CancellationToken cancellationToken) =>
        CreateAsync(plugins, themesPath: null, theme: null, install: true, hostServices, cancellationToken);

    private static Task<AdminSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, string? themesPath, string? theme, bool install, CancellationToken cancellationToken) =>
        CreateAsync(plugins, themesPath, theme, install, hostServices: null, cancellationToken);

    private static async Task<AdminSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, string? themesPath, string? theme, bool install, Action<IServiceCollection>? hostServices, CancellationToken cancellationToken, IConfiguration? configuration = null)
    {
        var result = new AdminSite();
        result.Site = await result._fixture.CreateSiteAsync(new TestSiteOptions { DatabasePath = result._path, UploadsDirectory = result._uploads, ThemesPath = themesPath, Theme = theme, Install = install, Configuration = configuration }, plugins, hostServices: hostServices, cancellationToken: cancellationToken);
        if (!install)
        {
            // 没装过：站点描述也还没存过（安装向导存版本 1），用户一个也没有
            return result;
        }

        // 夹具只在内存里把 Shell 启动到初始描述，不会先存一次（真宿主启动时 ShellBootstrapper 负责）；
        // ShellChanges（切主题、启停插件）存新版本时要求存储里已有当前版本，这里补上，否则第一次改动必冲突。
        await using (var seedScope = result.Site.CreateScope())
        {
            var store = seedScope.ServiceProvider.GetRequiredService<IShellDescriptorStore>();
            if (await store.LoadAsync(cancellationToken) is null)
            {
                await store.SaveAsync(result.Site.Shell.Descriptor, cancellationToken);
            }
        }

        await using var scope = result.Site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        result.Admin = await Create(users, "admin", CoreRoles.Administrator, cancellationToken);
        result.Editor = await Create(users, "editor", CoreRoles.Editor, cancellationToken);
        result.Author = await Create(users, "author", CoreRoles.Author, cancellationToken);
        result.Subscriber = await Create(users, "subscriber", CoreRoles.Subscriber, cancellationToken);
        result.Contributor = await Create(users, "contributor", CoreRoles.Contributor, cancellationToken);
        return result;
    }

    public Task<TestResponse> GetAsync(string path, ClaimsPrincipal? user = null, CancellationToken cancellationToken = default) =>
        Site.SendAsync(new TestRequest(path) { User = user }, cancellationToken);

    /// <summary>带自定义请求头的 GET（主题预览测试要带着预览 cookie）。</summary>
    public Task<TestResponse> GetAsync(string path, ClaimsPrincipal? user, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken) =>
        Site.SendAsync(new TestRequest(path) { User = user, Headers = headers }, cancellationToken);

    public Task<TestResponse> FormAsync(string path, IEnumerable<KeyValuePair<string, string>> fields, ClaimsPrincipal? user = null, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default) =>
        Site.SendAsync(new TestRequest(path)
        {
            Method = "POST",
            User = user,
            Body = string.Join('&', fields.Select(static kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))),
            ContentType = "application/x-www-form-urlencoded",
            Headers = headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        }, cancellationToken);

    /// <summary>发一个 multipart/form-data 的 POST（上传）：<paramref name="files"/> 是 (字段名, 文件名, 内容, 类型)。</summary>
    public Task<TestResponse> MultipartAsync(
        string path,
        IEnumerable<(string Field, string FileName, byte[] Content, string Mime)> files,
        IEnumerable<KeyValuePair<string, string>> fields,
        ClaimsPrincipal? user = null,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken cancellationToken = default)
    {
        var boundary = "----np" + Guid.NewGuid().ToString("N");
        using var stream = new MemoryStream();
        foreach (var (name, value) in fields)
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n"));
        }

        foreach (var (field, fileName, content, mime) in files)
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{field}\"; filename=\"{fileName}\"\r\nContent-Type: {mime}\r\n\r\n"));
            stream.Write(content);
            stream.Write(System.Text.Encoding.UTF8.GetBytes("\r\n"));
        }

        stream.Write(System.Text.Encoding.UTF8.GetBytes($"--{boundary}--\r\n"));
        return Site.SendAsync(new TestRequest(path)
        {
            Method = "POST",
            User = user,
            RawBody = stream.ToArray(),
            ContentType = "multipart/form-data; boundary=" + boundary,
            Headers = headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        }, cancellationToken);
    }

    private static async Task<ClaimsPrincipal> Create(IUserDirectory users, string name, string role, CancellationToken cancellationToken)
    {
        var result = await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.com", DisplayName = name + "显示名", Roles = [role] }, Password, cancellationToken);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return NetPressClaims.ForUser(result.User!.Id, name);
    }

    public async ValueTask DisposeAsync()
    {
        await _fixture.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_path);
            if (Directory.Exists(_uploads))
            {
                Directory.Delete(_uploads, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
