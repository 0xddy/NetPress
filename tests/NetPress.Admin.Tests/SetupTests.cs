using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>安装向导（照 WordPress wp-admin/install.php）：未安装时后台与前台都跳 <c>/setup</c>、四步的渲染与校验、装完之后向导关门。</summary>
public sealed partial class SetupTests
{
    private const string Path = "/setup";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 没装过时后台与前台都跳安装向导()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        foreach (var path in new[] { AdminPaths.Root, AdminPaths.Login, "/", "/admin/settings" })
        {
            var response = await site.GetAsync(path, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
            Assert.Equal(Path, response.Headers.Location.ToString());
        }

        // 向导本身与 REST 的安装端点照常
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync(Path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync("/api/v1/setup", cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 第一步列出检查项()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync(Path, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Contains("<title>安装 NetPress</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1>欢迎</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<h2>检查环境</h2>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-setup__card\"", html, StringComparison.Ordinal);

        // 检查项：数据库连上了，三个目录可写
        Assert.Contains("数据库连接", html, StringComparison.Ordinal);
        Assert.Contains("数据目录", html, StringComparison.Ordinal);
        Assert.Contains("上传目录", html, StringComparison.Ordinal);
        Assert.Contains("插件目录", html, StringComparison.Ordinal);
        Assert.DoesNotContain("is-failed", html, StringComparison.Ordinal);
        Assert.Contains("class=\"np-settings__row is-done\"", html, StringComparison.Ordinal);
        Assert.Contains(">下一步<", Compact(html), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 四步一路填下去装好站点()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);

        // 第一步 → 第二步：站点信息，地址预填当前请求的域名
        var second = await PostAsync(site, ("step", "1"), ("go", "next"));
        Assert.Equal(StatusCodes.Status200OK, second.StatusCode);
        Assert.Contains("站点信息", second.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"url\" value=\"http://localhost\"", second.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"Asia/Shanghai\"[^>]*selected", second.Body);

        // 第二步 → 第三步：管理员
        var third = await PostAsync(
            site,
            ("step", "2"),
            ("go", "next"),
            ("name", "山海笔记"),
            ("description", "走过的山，记下的路"),
            ("url", "https://shanhai.example.com/"),
            ("locale", "zh-CN"),
            ("timeZone", "Asia/Tokyo"));
        Assert.Equal(StatusCodes.Status200OK, third.StatusCode);
        Assert.Contains("管理员", third.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"userName\"", third.Body, StringComparison.Ordinal);

        // 前两步的值用隐藏字段带着走，密码不带
        Assert.Contains("type=\"hidden\" name=\"name\" value=\"山海笔记\"", third.Body, StringComparison.Ordinal);
        Assert.Contains("type=\"hidden\" name=\"timeZone\" value=\"Asia/Tokyo\"", third.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"password\" value=", third.Body, StringComparison.Ordinal);

        // 第三步 → 完成：真的装
        var done = await PostAsync(
            site,
            ("step", "3"),
            ("go", "next"),
            ("name", "山海笔记"),
            ("description", "走过的山，记下的路"),
            ("url", "https://shanhai.example.com/"),
            ("locale", "zh-CN"),
            ("timeZone", "Asia/Tokyo"),
            ("userName", "zhou"),
            ("email", "zhou@shanhai.example.com"),
            ("password", "shanhai-pass-1"),
            ("passwordConfirm", "shanhai-pass-1"));
        Assert.Equal(StatusCodes.Status200OK, done.StatusCode);
        // 照 install.php 的「成功！」：站点、用户名、「您选择的密码。」，下面一个「登录」按钮
        Assert.Contains("<h1>成功！</h1>", done.Body, StringComparison.Ordinal);
        Assert.Contains("山海笔记 · https://shanhai.example.com", done.Body, StringComparison.Ordinal);
        Assert.Contains("您选择的密码。", done.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("is-failed", done.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"{AdminPaths.Login}\"", done.Body, StringComparison.Ordinal);
        Assert.Contains(">登录</a>", done.Body, StringComparison.Ordinal);

        // 站点设置生效（地址去掉尾斜杠）
        var current = site.Site.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal("山海笔记", current.Name);
        Assert.Equal("走过的山，记下的路", current.Description);
        Assert.Equal("https://shanhai.example.com", current.Url);
        Assert.Equal("Asia/Tokyo", current.TimeZone);

        // 管理员建好了，密码能登录
        await using var scope = site.Site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        var admin = await users.FindByNameAsync("zhou", Ct);
        Assert.NotNull(admin);
        Assert.Contains(CoreRoles.Administrator, admin.Roles);
        Assert.NotNull(await users.CheckPasswordAsync("zhou", "shanhai-pass-1", Ct));
        Assert.Null(await users.CheckPasswordAsync("zhou", "不是这个密码", Ct));

        // 装好了：向导关门，后台不再跳向导
        var again = await site.GetAsync(Path, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, again.StatusCode);
        Assert.EndsWith(AdminPaths.Login, again.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(AdminPaths.Root, cancellationToken: Ct)).StatusCode);
        Assert.Contains(AdminPaths.Login, (await site.GetAsync(AdminPaths.Root, cancellationToken: Ct)).Headers.Location.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 站点信息校验没过回到这一步并带着填过的值()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        var bad = await PostAsync(
            site,
            ("step", "2"),
            ("go", "next"),
            ("name", "  "),
            ("description", "走过的山"),
            ("url", "shanhai.example.com"),
            ("locale", "zh-CN"),
            ("timeZone", "Mars/Olympus"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("要填站点名。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("站点地址必须是 http(s) 绝对地址。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("时区 Mars/Olympus 不存在。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"url\" value=\"shanhai.example.com\"", bad.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"走过的山\"", bad.Body, StringComparison.Ordinal);

        // 什么也没装
        Assert.False(await site.Site.Services.GetRequiredService<SiteInstaller>().IsInstalledAsync(Ct));
    }

    [Fact]
    public async Task 管理员校验没过回到这一步并给出密码强度()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        var bad = await PostAsync(
            site,
            ("step", "3"),
            ("go", "next"),
            ("name", "山海笔记"),
            ("url", "https://shanhai.example.com"),
            ("locale", "zh-CN"),
            ("timeZone", "Asia/Shanghai"),
            ("userName", "zhou"),
            ("email", "不是邮箱"),
            ("password", "短"),
            ("passwordConfirm", "短短"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("邮箱不合法。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("密码至少 8 位。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"userName\" value=\"zhou\"", bad.Body, StringComparison.Ordinal);
        // 强度由脚本实时算（install.php 的 #pass-strength-result）；填过密码再回来时不再生成新密码
        Assert.Contains("data-np-pw-strength=\"np-setup-pass-strength\"", bad.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-pw-generate", bad.Body, StringComparison.Ordinal);
        Assert.False(await site.Site.Services.GetRequiredService<SiteInstaller>().IsInstalledAsync(Ct));

        // 两次不一致单独报
        var mismatch = await PostAsync(
            site,
            ("step", "3"),
            ("go", "next"),
            ("name", "山海笔记"),
            ("url", "https://shanhai.example.com"),
            ("locale", "zh-CN"),
            ("timeZone", "Asia/Shanghai"),
            ("userName", "zhou"),
            ("email", "zhou@shanhai.example.com"),
            ("password", "shanhai-pass-1"),
            ("passwordConfirm", "shanhai-pass-2"));
        Assert.Contains("两次输入不一致。", mismatch.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 上一步回到站点信息()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        var back = await PostAsync(
            site,
            ("step", "3"),
            ("go", "back"),
            ("name", "山海笔记"),
            ("url", "https://shanhai.example.com"),
            ("locale", "zh-CN"),
            ("timeZone", "Asia/Shanghai"),
            ("userName", "zhou"),
            ("email", "zhou@shanhai.example.com"));
        Assert.Equal(StatusCodes.Status200OK, back.StatusCode);
        Assert.Contains("name=\"name\" value=\"山海笔记\"", back.Body, StringComparison.Ordinal);
        Assert.Contains("type=\"hidden\" name=\"userName\" value=\"zhou\"", back.Body, StringComparison.Ordinal);
    }

    /// <summary>先 GET 取防伪令牌与表单处理器名，再把字段 POST 回 <c>/setup</c>。</summary>
    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        Assert.Equal("setup", handler);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var form = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };
        form.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        return await site.FormAsync(Path, form, headers: headers, cancellationToken: Ct);
    }

    /// <summary>把跨行的属性挤成一行，方便断言按钮文字。</summary>
    private static string Compact(string html) => WhitespacePattern().Replace(html, "");

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex WhitespacePattern();
}
