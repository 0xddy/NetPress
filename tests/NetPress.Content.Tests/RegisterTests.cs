using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api.Endpoints;
using NetPress.Jobs;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>前台注册（41 第 2 周）：<c>/account/register</c>——「成员资格」关着时整条路 404；开着时建号、发「你的账户」邮件、照链接设密码。</summary>
public sealed partial class RegisterTests
{
    private const string RegisterPath = "/account/register";
    private const string ResetPath = "/account/reset-password";

    /// <summary>限速的次数上限（端点里的常量是内部的，这里写同一个值）。</summary>
    private const int AddressLimit = 5;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 关着成员资格时注册页不存在()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);

        var page = await ApiClient.GetAsync(site, RegisterPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status404NotFound, page.StatusCode);
        Assert.Contains("页面不存在", page.Body, StringComparison.Ordinal);

        // POST 也一样（关着的时候连表单都没有，这里直接打端点）
        var posted = await ApiClient.FormAsync(site, RegisterPath, new Dictionary<string, string>(StringComparer.Ordinal) { ["userName"] = "zhou", ["email"] = "zhou@example.com" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status404NotFound, posted.StatusCode);
        Assert.Null(await site.Users.FindByNameAsync("zhou", Ct));

        // 登录页与找回密码页也不画「注册」
        Assert.DoesNotContain(RegisterPath, (await ApiClient.GetAsync(site, "/account/login", cancellationToken: Ct)).Body, StringComparison.Ordinal);
        Assert.DoesNotContain(RegisterPath, (await ApiClient.GetAsync(site, "/account/lost-password", cancellationToken: Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 注册建号发信并能照链接设密码()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        await OpenAsync(site, CoreRoles.Contributor);
        var (token, cookie) = await FormTokenAsync(site, RegisterPath);

        var page = await ApiClient.GetAsync(site, RegisterPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("name=\"userName\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"email\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("注册确认将会通过电子邮件发送给您。", page.Body, StringComparison.Ordinal);

        var done = await PostAsync(site, RegisterPath, token, cookie, ("userName", "lin"), ("email", "lin@example.com"));
        Assert.Equal(StatusCodes.Status200OK, done.StatusCode);
        Assert.Contains(AccountPages.Registered, done.Body, StringComparison.Ordinal);

        // 账号建好了：显示名取用户名，角色取「新用户默认角色」，还没有能用的密码
        var created = await site.Users.FindByNameAsync("lin", Ct);
        Assert.NotNull(created);
        Assert.Equal("lin@example.com", created.Email);
        Assert.Equal("lin", created.DisplayName);
        Assert.Equal([CoreRoles.Contributor], created.Roles);

        // 「你的账户」邮件里是设密码的链接
        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        var newest = Mails(site).OrderBy(static f => f, StringComparer.Ordinal).Last();
        var mime = await MimeKit.MimeMessage.LoadAsync(newest, Ct);
        Assert.Contains("你的账户", mime.Subject, StringComparison.Ordinal);
        Assert.Equal("lin@example.com", Assert.Single(mime.To.Mailboxes).Address);
        var match = LinkPattern().Match(mime.TextBody ?? "");
        Assert.True(match.Success, mime.TextBody);
        var (uid, resetToken) = Parse(match.Value);

        // 照链接设密码之后就能登录
        const string Password = "Lin-Pass-2026";
        var saved = await PostAsync(site, ResetPath, token, cookie, ("uid", uid), ("token", resetToken), ("password", Password), ("password2", Password));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        var login = await PostAsync(site, "/account/login", token, cookie, ("userName", "lin"), ("password", Password));
        Assert.Equal(StatusCodes.Status302Found, login.StatusCode);
        Assert.Contains(login.Headers.SetCookie, static c => c!.StartsWith("np_auth=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 开放注册时登录页与找回密码页多一个注册链接()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await OpenAsync(site);

        foreach (var path in new[] { "/account/login", "/account/lost-password" })
        {
            var body = (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).Body;
            Assert.Contains($"href=\"{RegisterPath}\"", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 重名重邮箱与坏邮箱各有提示()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        await OpenAsync(site);
        var (token, cookie) = await FormTokenAsync(site, RegisterPath);

        Assert.Contains("请输入用户名。", (await PostAsync(site, RegisterPath, token, cookie, ("userName", "  "), ("email", "a@example.com"))).Body, StringComparison.Ordinal);
        Assert.Contains("该用户名已被注册。", (await PostAsync(site, RegisterPath, token, cookie, ("userName", "editor"), ("email", "a@example.com"))).Body, StringComparison.Ordinal);
        Assert.Contains("请输入有效的电子邮箱地址。", (await PostAsync(site, RegisterPath, token, cookie, ("userName", "lin"), ("email", "不是邮箱"))).Body, StringComparison.Ordinal);
        Assert.Contains("该电子邮箱地址已被注册，请换一个。", (await PostAsync(site, RegisterPath, token, cookie, ("userName", "lin"), ("email", "editor@example.com"))).Body, StringComparison.Ordinal);
        Assert.Null(await site.Users.FindByNameAsync("lin", Ct));

        // 给了 failureUrl（后台页用）就带着整句与填过的值跳回去
        var back = await PostAsync(site, RegisterPath, token, cookie, ("userName", "editor"), ("email", "a@example.com"), ("failureUrl", "/admin/register"));
        Assert.Equal(StatusCodes.Status302Found, back.StatusCode);
        Assert.Equal(
            "/admin/register?error=" + Uri.EscapeDataString("该用户名已被注册。") + "&userName=editor&email=" + Uri.EscapeDataString("a@example.com"),
            back.Headers.Location.ToString());
    }

    [Fact]
    public async Task 给了完成地址就跳回去带已注册标记()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await OpenAsync(site);
        var (token, cookie) = await FormTokenAsync(site, RegisterPath);

        var done = await PostAsync(site, RegisterPath, token, cookie, ("userName", "lin"), ("email", "lin@example.com"), ("resetUrl", "/admin/reset-password"), ("doneUrl", "/admin/register"));
        Assert.Equal(StatusCodes.Status302Found, done.StatusCode);
        Assert.Equal("/admin/register?registered=1", done.Headers.Location.ToString());

        _ = await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        var mime = await MimeKit.MimeMessage.LoadAsync(Mails(site).Single(), Ct);
        Assert.Contains("/admin/reset-password?uid=", mime.TextBody ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task 同一来源十分钟最多五次()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await OpenAsync(site);
        var (token, cookie) = await FormTokenAsync(site, RegisterPath);

        // 前五次（都因为重名失败，照样算额度）
        for (var i = 0; i < AddressLimit; i++)
        {
            _ = await PostAsync(site, RegisterPath, token, cookie, ("userName", ""), ("email", "a@example.com"));
        }

        var blocked = await PostAsync(site, RegisterPath, token, cookie, ("userName", "lin"), ("email", "lin@example.com"));
        Assert.Contains("请求太频繁，过一会儿再试。", blocked.Body, StringComparison.Ordinal);
        Assert.Null(await site.Users.FindByNameAsync("lin", Ct));

        // 过了窗口额度回来
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        var ok = await PostAsync(site, RegisterPath, token, cookie, ("userName", "lin"), ("email", "lin@example.com"));
        Assert.Contains(AccountPages.Registered, ok.Body, StringComparison.Ordinal);
        Assert.NotNull(await site.Users.FindByNameAsync("lin", Ct));
    }

    /// <summary>开放注册（并可指定新用户默认角色）。</summary>
    private static async Task OpenAsync(TestSite site, string? defaultRole = null)
    {
        await using var scope = site.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<IGeneralSettings>();
        var current = await settings.GetAsync(Ct);
        await settings.SaveAsync(current with { Membership = true, DefaultRole = defaultRole ?? current.DefaultRole }, Ct);
    }

    private static string[] Mails(TestSite site) =>
        Directory.Exists(site.MailDirectory!) ? Directory.GetFiles(site.MailDirectory!, "*.eml") : [];

    private static async Task<(string Token, string Cookie)> FormTokenAsync(TestSite site, string path)
    {
        var page = await ApiClient.GetAsync(site, path, cancellationToken: Ct);
        return (TokenPattern().Match(page.Body).Groups[1].Value, ApiClient.Cookie(page, "np_csrf"));
    }

    private static Task<TestResponse> PostAsync(TestSite site, string path, string token, string cookie, params (string Name, string Value)[] fields)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal) { ["__RequestVerificationToken"] = token };
        foreach (var (name, value) in fields)
        {
            form[name] = value;
        }

        return ApiClient.FormAsync(site, path, form, ApiClient.Headers(("Cookie", cookie)), Ct);
    }

    private static (string Uid, string Token) Parse(string link)
    {
        var pairs = link[(link.IndexOf('?', StringComparison.Ordinal) + 1)..]
            .Split('&')
            .Select(static p => p.Split('=', 2))
            .ToDictionary(static p => p[0], static p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);
        return (pairs["uid"], pairs["token"]);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"https?://\S*reset-password\?\S+")]
    private static partial Regex LinkPattern();
}
