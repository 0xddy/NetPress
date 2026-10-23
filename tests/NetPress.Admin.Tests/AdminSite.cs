using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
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

    public TestSite Site { get; private set; } = null!;

    public ClaimsPrincipal Admin { get; private set; } = null!;

    public ClaimsPrincipal Editor { get; private set; } = null!;

    public ClaimsPrincipal Author { get; private set; } = null!;

    public ClaimsPrincipal Subscriber { get; private set; } = null!;

    public static async Task<AdminSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, CancellationToken cancellationToken)
    {
        var result = new AdminSite();
        result.Site = await result._fixture.CreateSiteAsync(new TestSiteOptions { DatabasePath = result._path, UploadsDirectory = result._uploads }, plugins, cancellationToken: cancellationToken);
        await using var scope = result.Site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        result.Admin = await Create(users, "admin", CoreRoles.Administrator, cancellationToken);
        result.Editor = await Create(users, "editor", CoreRoles.Editor, cancellationToken);
        result.Author = await Create(users, "author", CoreRoles.Author, cancellationToken);
        result.Subscriber = await Create(users, "subscriber", CoreRoles.Subscriber, cancellationToken);
        return result;
    }

    public Task<TestResponse> GetAsync(string path, ClaimsPrincipal? user = null, CancellationToken cancellationToken = default) =>
        Site.SendAsync(new TestRequest(path) { User = user }, cancellationToken);

    public Task<TestResponse> FormAsync(string path, IEnumerable<KeyValuePair<string, string>> fields, ClaimsPrincipal? user = null, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default) =>
        Site.SendAsync(new TestRequest(path)
        {
            Method = "POST",
            User = user,
            Body = string.Join('&', fields.Select(static kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))),
            ContentType = "application/x-www-form-urlencoded",
            Headers = headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        }, cancellationToken);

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
