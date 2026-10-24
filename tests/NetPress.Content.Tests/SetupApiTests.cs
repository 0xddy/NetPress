using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary><c>/api/v1/setup</c>（安装向导 35 P27 的接口）：未安装时匿名可读可装，装好之后 GET 404、POST 409，填错 422。</summary>
public sealed class SetupApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 没装过时给出检查结果()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], install: false, cancellationToken: Ct);

        // 匿名可读
        var response = await ApiClient.GetAsync(site, "/api/v1/setup", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var body = ApiClient.Json(response);
        Assert.False(body.GetProperty("isInstalled").GetBoolean());
        Assert.True(body.GetProperty("canInstall").GetBoolean());
        Assert.Equal("sqlite", body.GetProperty("database").GetString());
        Assert.NotEmpty(body.GetProperty("databaseLocation").GetString()!);
        Assert.NotEmpty(body.GetProperty("timeZone").GetString()!);
        Assert.NotEmpty(body.GetProperty("locale").GetString()!);

        // 检查项：数据库、数据表、三个目录
        var checks = body.GetProperty("checks").EnumerateArray().ToList();
        Assert.Equal(["database", "migrations", "data", "uploads", "plugins"], checks.Select(static c => c.GetProperty("key").GetString()));
        Assert.All(checks, static c => Assert.True(c.GetProperty("ok").GetBoolean()));

        // 连接串里的东西不回显：位置只给库文件路径
        Assert.DoesNotContain("Data Source=", body.GetProperty("databaseLocation").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task 装好之后两个端点都关门()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/setup", cancellationToken: Ct)).StatusCode);

        var posted = await ApiClient.SendAsync(site, "POST", "/api/v1/setup", new { name = "再装一次", url = "https://again.example.com", userName = "root", email = "root@again.example.com", password = "again-pass-1" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, posted.StatusCode);
    }

    [Fact]
    public async Task 装站并校验填错的内容()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], install: false, cancellationToken: Ct);

        // 填错：422，原因按字段给
        var invalid = await ApiClient.SendAsync(site, "POST", "/api/v1/setup", new { name = "", url = "shanhai.example.com", userName = "zhou", email = "不是邮箱", password = "短" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, invalid.StatusCode);
        var reasons = ApiClient.Json(invalid).GetProperty("errors").EnumerateArray().Select(static e => e.GetString()).ToList();
        Assert.Contains("要填站点名。", reasons);
        Assert.Contains("站点地址必须是 http(s) 绝对地址。", reasons);
        Assert.Contains("邮箱不合法。", reasons);
        Assert.Contains("密码至少 8 位。", reasons);

        // 装：201，各步都有结果
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/setup", new { name = "山海笔记", description = "走过的山", url = "https://shanhai.example.com/", locale = "zh-CN", timeZone = "Asia/Tokyo", userName = "zhou", email = "zhou@shanhai.example.com", password = "shanhai-pass-1" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var body = ApiClient.Json(created);
        Assert.True(body.GetProperty("installed").GetBoolean());
        Assert.Equal("山海笔记", body.GetProperty("name").GetString());
        Assert.Equal("https://shanhai.example.com", body.GetProperty("url").GetString());
        Assert.Equal("zhou", body.GetProperty("adminUserName").GetString());
        Assert.Equal(1, body.GetProperty("descriptorVersion").GetInt64());
        Assert.Equal("aurora", body.GetProperty("theme").GetString());
        Assert.Contains(CoreRoles.Administrator, body.GetProperty("roles").EnumerateArray().Select(static r => r.GetString()));
        var steps = body.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(["database", "migrate", "shell", "roles", "admin", "settings"], steps.Select(static s => s.GetProperty("key").GetString()));
        Assert.All(steps, static s => Assert.True(s.GetProperty("ok").GetBoolean()));

        // 站点设置生效，管理员能登录
        var settings = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/settings/site", cancellationToken: Ct));
        Assert.True(settings.GetProperty("isInstalled").GetBoolean());
        Assert.Equal("山海笔记", settings.GetProperty("name").GetString());
        Assert.Equal("Asia/Tokyo", settings.GetProperty("timeZone").GetString());

        await using var scope = site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        Assert.NotNull(await users.CheckPasswordAsync("zhou", "shanhai-pass-1", Ct));

        // 再装一次：409
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "POST", "/api/v1/setup", new { name = "又一次", url = "https://again.example.com", userName = "root", email = "root@again.example.com", password = "again-pass-1" }, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/setup", cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 安装服务自己也认得已安装()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var installer = scope.ServiceProvider.GetRequiredService<SiteInstaller>();
        Assert.True(await installer.IsInstalledAsync(Ct));

        var result = await installer.InstallAsync(new SiteInstallRequest { Name = "再装一次", Url = "https://again.example.com" }, Ct);
        Assert.Equal(SiteInstallOutcome.AlreadyInstalled, result.Outcome);
        Assert.Equal("NetPress", result.Site!.Name);
    }
}
