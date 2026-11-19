using Microsoft.AspNetCore.Http;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>找回密码的两页（41 第 1 周，照 wp-login.php 的 lostpassword / rp）一条场景：找回密码页的静态表单与发完的提示 → 设置新密码页带着链接参数提交 → 链接缺参数或带错误时的提示 → 登录页的入口与重置后的提示。</summary>
public sealed class LostPasswordPagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 二〇二五公开账户端点使用具名模板()
    {
        var themes = Path.GetFullPath(Path.Combine(AdminSite.ThemesPath, "..", "..", "..", "themes"));
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, "twentytwentyfive", Ct);
        foreach (var action in new[] { "login", "lost-password" })
        {
            var response = await site.GetAsync("/account/" + action, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Contains($"class=\"account account-{action}\"", response.Body, StringComparison.Ordinal);
            Assert.Contains($"action=\"/account/{action}\"", response.Body, StringComparison.Ordinal);
        }

        const string resetPath = "/account/reset-password";
        var missing = await site.GetAsync(resetPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, missing.StatusCode);
        Assert.Equal("/account/lost-password?invalid=1", missing.Headers.Location);

        var subscriber = (await site.Site.Users.FindByNameAsync("subscriber", Ct))!;
        var token = await site.Site.Users.CreatePasswordResetTokenAsync(subscriber.Id, Ct);
        Assert.NotNull(token);
        var landing = await site.GetAsync($"{resetPath}?uid={subscriber.Id}&token={Uri.EscapeDataString(token)}", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, landing.StatusCode);
        Assert.Equal(resetPath, landing.Headers.Location);
        var grant = Assert.Single(landing.Headers.SetCookie, cookie => cookie!.StartsWith("np_password_reset=", StringComparison.Ordinal))!;
        var reset = await site.GetAsync(resetPath, null, new Dictionary<string, string> { ["Cookie"] = grant.Split(';')[0] }, Ct);
        Assert.Equal(StatusCodes.Status200OK, reset.StatusCode);
        Assert.Contains("class=\"account account-reset-password\"", reset.Body, StringComparison.Ordinal);
        Assert.Contains($"action=\"{resetPath}\"", reset.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"resetId\"", reset.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"token\"", reset.Body, StringComparison.Ordinal);

        var denied = await site.GetAsync("/account/denied", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.Contains("class=\"account account-denied\"", denied.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 找回密码与设置新密码的两页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：找回密码页是静态表单提交到账户端点 ——
        var page = await site.GetAsync("/admin/lost-password", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Contains("<title>找回密码 · ", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/account/lost-password\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"resetUrl\" value=\"/admin/reset-password\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"doneUrl\" value=\"/admin/lost-password\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"userName\"", html, StringComparison.Ordinal);
        Assert.Contains("用户名或电子邮箱地址", html, StringComparison.Ordinal);
        Assert.Contains(">获取新密码</button>", html, StringComparison.Ordinal);
        Assert.Contains("请输入你的用户名或电子邮箱地址，你会收到一封设置新密码的电子邮件。", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"pg-auth__nav\">", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/login\">登录</a>", html, StringComparison.Ordinal);
        // 箭头实体跟在翻译调用前面时 Blazor 按文本输出（←），不再是 &larr;；两种都认
        Assert.Matches("(&larr;|←) 返回到 ", html);
        Assert.DoesNotContain("np-banner--success", html, StringComparison.Ordinal);

        // 发完回到这页：绿色提示换掉那段说明，账号存不存在都是同一句
        var sent = await site.GetAsync("/admin/lost-password?sent=1", cancellationToken: Ct);
        Assert.Contains("np-banner--success", sent.Body, StringComparison.Ordinal);
        Assert.Contains("如果这个账号存在，重置链接已发到它的邮箱。", sent.Body, StringComparison.Ordinal);

        // —— 步骤：设置新密码页带着链接参数提交 ——
        var reset = await site.GetAsync("/admin/reset-password?uid=7&token=abc", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, reset.StatusCode);
        var resetHtml = reset.Body;
        Assert.Contains("<title>设置新密码 · ", resetHtml, StringComparison.Ordinal);
        Assert.Contains("action=\"/account/reset-password\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"uid\" value=\"7\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"token\" value=\"abc\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"doneUrl\" value=\"/admin/login?reset=1\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"failureUrl\" value=\"/admin/reset-password?uid=7&amp;token=abc\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"password2\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains(">新密码</label>", resetHtml, StringComparison.Ordinal);
        Assert.Contains(">确认新密码</label>", resetHtml, StringComparison.Ordinal);
        Assert.Contains(">保存密码</button>", resetHtml, StringComparison.Ordinal);
        // 显示密码与实时强度（npui 的密码行为）
        Assert.Contains("data-np-reveal=\"np-rp-pass\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-pw-strength=\"np-rp-strength\"", resetHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-pw-confirm=\"np-rp-pass2\"", resetHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("np-banner--danger", resetHtml, StringComparison.Ordinal);

        // —— 步骤：链接缺参数或带错误时出提示 ——
        // 没有 uid / token：不画表单，只说失效并给「重新申请」
        var bare = await site.GetAsync("/admin/reset-password", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bare.StatusCode);
        Assert.Contains("np-banner--danger", bare.Body, StringComparison.Ordinal);
        Assert.Contains("这个链接已失效，重新申请一次。", bare.Body, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/admin/lost-password\">重新申请</a>", bare.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("action=\"/account/reset-password\"", bare.Body, StringComparison.Ordinal);

        // 端点带回来的整句原样显示，表单还在（可以再试一次）
        var failed = await site.GetAsync("/admin/reset-password?uid=7&token=abc&error=" + Uri.EscapeDataString("两次输入的密码不一样。"), cancellationToken: Ct);
        Assert.Contains("np-banner--danger", failed.Body, StringComparison.Ordinal);
        Assert.Contains("两次输入的密码不一样。", failed.Body, StringComparison.Ordinal);
        Assert.Contains("action=\"/account/reset-password\"", failed.Body, StringComparison.Ordinal);

        // —— 步骤：登录页有忘记密码入口与重置后的提示 ——
        var login = await site.GetAsync("/admin/login", cancellationToken: Ct);
        Assert.Contains("href=\"/admin/lost-password\">忘记密码？</a>", login.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-banner--success", login.Body, StringComparison.Ordinal);

        var afterReset = await site.GetAsync("/admin/login?reset=1", cancellationToken: Ct);
        Assert.Contains("np-banner--success", afterReset.Body, StringComparison.Ordinal);
        Assert.Contains("密码已重置，请登录。", afterReset.Body, StringComparison.Ordinal);

        // 登录失败的红横幅优先于重置提示
        var loginFailed = await site.GetAsync("/admin/login?reset=1&error=1", cancellationToken: Ct);
        Assert.Contains("np-banner--danger", loginFailed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-banner--success", loginFailed.Body, StringComparison.Ordinal);
    }
}
