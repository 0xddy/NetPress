using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Settings;

namespace NetPress.Admin.Tests;

/// <summary>后台的注册页（41 第 2 周，照 wp-login.php?action=register）：匿名可访问的静态表单，提交到前台账户端点；关着成员资格时 404，开着时登录页与找回密码页多一个「注册」。</summary>
public sealed class RegisterPageTests
{
    private const string Path = "/admin/register";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 关着成员资格时注册页404且别的页不链过来()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        // 页面本身：只有「未开放」那一句，没有表单。响应码 404 由真服务器上的 E2E 盯着
        // （这一页要等渲染完才改响应码——改早了 Blazor 会当成「这一页不存在」丢掉内容；
        //   而内存里的 DefaultHttpContext 不跑 OnStarting 回调，所以这里看到的还是 200）
        var page = await site.GetAsync(Path, cancellationToken: Ct);
        Assert.Contains("用户注册当前未开放。", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("action=\"/account/register\"", page.Body, StringComparison.Ordinal);

        foreach (var path in new[] { "/admin/login", "/admin/lost-password" })
        {
            Assert.DoesNotContain("href=\"/admin/register\"", (await site.GetAsync(path, cancellationToken: Ct)).Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 注册页是静态表单提交到账户端点()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await OpenAsync(site);
        var page = await site.GetAsync(Path, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Contains("<title>注册 · ", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/account/register\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"resetUrl\" value=\"/admin/reset-password\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"doneUrl\" value=\"/admin/register\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"failureUrl\" value=\"/admin/register\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"userName\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"email\"", html, StringComparison.Ordinal);
        Assert.Contains("注册确认将会通过电子邮件发送给您。", html, StringComparison.Ordinal);
        Assert.Contains(">注册</button>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/login\">登录</a>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/lost-password\">忘记密码？</a>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-banner", html, StringComparison.Ordinal);

        // 注册成功回到这页：绿色提示
        var registered = await site.GetAsync(Path + "?registered=1", cancellationToken: Ct);
        Assert.Contains("np-banner--success", registered.Body, StringComparison.Ordinal);
        Assert.Contains("注册完成，请查收电子邮件设置密码。", registered.Body, StringComparison.Ordinal);

        // 失败回到这页：端点带回来的整句原样显示，填过的值回填
        var failed = await site.GetAsync(Path + "?error=" + Uri.EscapeDataString("该用户名已被注册。") + "&userName=lin&email=lin%40example.com", cancellationToken: Ct);
        Assert.Contains("np-banner--danger", failed.Body, StringComparison.Ordinal);
        Assert.Contains("该用户名已被注册。", failed.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"lin\"", failed.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"lin@example.com\"", failed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 开着成员资格时登录页与找回密码页多一个注册()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await OpenAsync(site);
        foreach (var path in new[] { "/admin/login", "/admin/lost-password" })
        {
            var html = (await site.GetAsync(path, cancellationToken: Ct)).Body;
            Assert.Contains("href=\"/admin/register\">注册</a>", html, StringComparison.Ordinal);
            Assert.Contains("pg-auth__nav-sep", html, StringComparison.Ordinal);
        }
    }

    /// <summary>开放注册。</summary>
    private static async Task OpenAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<IGeneralSettings>();
        await settings.SaveAsync((await settings.GetAsync(Ct)) with { Membership = true }, Ct);
    }
}
