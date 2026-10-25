using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api.Endpoints;
using NetPress.Jobs;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>找回密码（41 第 1 周）：<c>/account/lost-password</c> 与 <c>/account/reset-password</c> 两个端点——不暴露账号、限速、令牌一次有效。</summary>
public sealed partial class LostPasswordTests
{
    private const string LostPath = "/account/lost-password";
    private const string ResetPath = "/account/reset-password";

    /// <summary>限速的次数上限（端点里的常量是内部的，这里写同一个值）。</summary>
    private const int AddressLimit = 5;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 申请重置发出带链接的邮件并能用它设新密码()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        var (token, cookie) = await FormTokenAsync(site, LostPath);

        var page = await ApiClient.GetAsync(site, LostPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("name=\"userName\"", page.Body, StringComparison.Ordinal);

        var sent = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"));
        Assert.Equal(StatusCodes.Status200OK, sent.StatusCode);
        Assert.Contains(AccountPages.ResetRequested, sent.Body, StringComparison.Ordinal);

        // 发件走任务队列：跑一次任务才落到投递目录
        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        var link = await LinkAsync(site, Ct);
        Assert.Contains("reset-password?uid=", link, StringComparison.Ordinal);
        var (uid, resetToken) = Parse(link);

        var form = await ApiClient.GetAsync(site, $"{ResetPath}?uid={uid}&token={Uri.EscapeDataString(resetToken)}", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, form.StatusCode);
        Assert.Contains($"name=\"uid\" value=\"{uid}\"", form.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"password2\"", form.Body, StringComparison.Ordinal);

        const string NewPassword = "New-Pass-2026";
        var saved = await PostAsync(site, ResetPath, token, cookie, ("uid", uid), ("token", resetToken), ("password", NewPassword), ("password2", NewPassword));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("/account/login?reset=1", saved.Headers.Location.ToString());

        // 新密码能登录，旧的不能
        var ok = await PostAsync(site, "/account/login", token, cookie, ("userName", "editor"), ("password", NewPassword));
        Assert.Equal(StatusCodes.Status302Found, ok.StatusCode);
        Assert.Contains(ok.Headers.SetCookie, static c => c!.StartsWith("np_auth=", StringComparison.Ordinal));
        var old = await PostAsync(site, "/account/login", token, cookie, ("userName", "editor"), ("password", TestUsers.Password));
        Assert.Equal(StatusCodes.Status200OK, old.StatusCode);
        Assert.Contains("登录名或密码不对", old.Body, StringComparison.Ordinal);

        // 同一个令牌再用一次被拒
        var again = await PostAsync(site, ResetPath, token, cookie, ("uid", uid), ("token", resetToken), ("password", "Other-Pass-2026"), ("password2", "Other-Pass-2026"));
        Assert.Equal(StatusCodes.Status200OK, again.StatusCode);
        Assert.Contains(AccountPages.LinkExpired, again.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 登录页有忘记密码的入口()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var page = await ApiClient.GetAsync(site, "/account/login", cancellationToken: Ct);
        Assert.Contains($"href=\"{LostPath}\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("忘记密码？", page.Body, StringComparison.Ordinal);

        var reset = await ApiClient.GetAsync(site, "/account/login?reset=1", cancellationToken: Ct);
        Assert.Contains("密码已重置，请登录。", reset.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 账号不存在也回同一句但不发信()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        var (token, cookie) = await FormTokenAsync(site, LostPath);

        var response = await PostAsync(site, LostPath, token, cookie, ("userName", "nobody@example.com"));
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains(AccountPages.ResetRequested, response.Body, StringComparison.Ordinal);
        Assert.Equal(0, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        Assert.Empty(Mails(site));
    }

    [Fact]
    public async Task 给了完成地址就跳回去带已发标记()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        var (token, cookie) = await FormTokenAsync(site, LostPath);

        var response = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"), ("resetUrl", "/admin/reset-password"), ("doneUrl", "/admin/lost-password"));
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/lost-password?sent=1", response.Headers.Location.ToString());

        _ = await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        Assert.Contains("/admin/reset-password?uid=", await LinkAsync(site, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 同一账号两分钟内只发一封()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        var (token, cookie) = await FormTokenAsync(site, LostPath);

        _ = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"));
        var second = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"));
        Assert.Contains(AccountPages.ResetRequested, second.Body, StringComparison.Ordinal);
        _ = await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        Assert.Single(Mails(site));

        // 过了窗口可以再申请
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        _ = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"));
        _ = await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        Assert.Equal(2, Mails(site).Length);
    }

    [Fact]
    public async Task 同一来源十分钟内最多五次()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await TestUsers.CreateAsync(site, Ct);
        var (token, cookie) = await FormTokenAsync(site, LostPath);

        // 先用不存在的账号把五次额度用光（不存在的账号也算一次申请）
        for (var i = 0; i < AddressLimit; i++)
        {
            _ = await PostAsync(site, LostPath, token, cookie, ("userName", $"nobody{i}@example.com"));
        }

        var blocked = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"));
        Assert.Contains(AccountPages.ResetRequested, blocked.Body, StringComparison.Ordinal);
        Assert.Equal(0, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));

        // 过了窗口额度回来
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        _ = await PostAsync(site, LostPath, token, cookie, ("userName", "editor"));
        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task 坏令牌与两次不一致都带错误回来()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var id = users.Editor.GetUserId()!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (token, cookie) = await FormTokenAsync(site, $"{ResetPath}?uid={id}&token=x");

        var bad = await PostAsync(site, ResetPath, token, cookie, ("uid", id), ("token", "不是令牌"), ("password", "New-Pass-2026"), ("password2", "New-Pass-2026"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains(AccountPages.LinkExpired, bad.Body, StringComparison.Ordinal);

        var mismatch = await PostAsync(site, ResetPath, token, cookie, ("uid", id), ("token", "x"), ("password", "New-Pass-2026"), ("password2", "New-Pass-2027"));
        Assert.Contains("两次输入的密码不一样。", mismatch.Body, StringComparison.Ordinal);

        // 缺 uid / token 也是失效；给了 failureUrl 就带着整句跳回去（后台页用）
        var missing = await PostAsync(site, ResetPath, token, cookie, ("password", "New-Pass-2026"), ("password2", "New-Pass-2026"));
        Assert.Contains(AccountPages.LinkExpired, missing.Body, StringComparison.Ordinal);
        var back = await PostAsync(site, ResetPath, token, cookie, ("uid", id), ("token", "x"), ("password", "a"), ("password2", "b"), ("failureUrl", "/admin/reset-password?uid=" + id));
        Assert.Equal(StatusCodes.Status302Found, back.StatusCode);
        Assert.Equal($"/admin/reset-password?uid={id}&error=" + Uri.EscapeDataString("两次输入的密码不一样。"), back.Headers.Location.ToString());

        // 没有防伪字段：400
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, LostPath, new Dictionary<string, string>(StringComparer.Ordinal) { ["userName"] = "editor" }, cancellationToken: Ct)).StatusCode);
    }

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

    /// <summary>投递目录里最新一封邮件正文里的那条链接。</summary>
    private static async Task<string> LinkAsync(TestSite site, CancellationToken cancellationToken)
    {
        var newest = Mails(site).OrderBy(static f => f, StringComparer.Ordinal).Last();
        var mime = await MimeKit.MimeMessage.LoadAsync(newest, cancellationToken);
        var body = mime.TextBody ?? "";
        var match = LinkPattern().Match(body);
        Assert.True(match.Success, body);
        return match.Value;
    }

    /// <summary>投递目录里的 .eml（一封都没发过时目录还不存在）。</summary>
    private static string[] Mails(TestSite site) =>
        Directory.Exists(site.MailDirectory!) ? Directory.GetFiles(site.MailDirectory!, "*.eml") : [];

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
