using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>我的账户页（35 P15）：三个命名表单（资料 / 密码 / 新建令牌）、令牌明文只出现一次、吊销动作端点、匿名跳登录。</summary>
public sealed partial class AccountTests
{
    private const string Path = "/admin/account";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 登录用户看到自己的资料与只读的登录名和角色()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync(Path, site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">我的账户</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>我的账户 · ", html, StringComparison.Ordinal);

        // 资料表单回填的是本人的值
        Assert.Contains("name=\"displayName\" value=\"author显示名\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"email\" value=\"author@example.com\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"avatarMediaId\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"slug\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"bio\"", html, StringComparison.Ordinal);

        // 登录名与角色只读：只在 dl 里显示，没有对应的输入框
        Assert.Contains("<dt>登录名</dt>", html, StringComparison.Ordinal);
        Assert.Contains("<dd>author</dd>", html, StringComparison.Ordinal);
        Assert.Contains("<dt>角色</dt>", html, StringComparison.Ordinal);
        Assert.Contains("<dd>作者</dd>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"userName\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"roles\"", html, StringComparison.Ordinal);

        // 三张命名表单各有自己的处理器名
        foreach (var handler in new[] { "profile", "password", "token" })
        {
            Assert.NotEmpty(HandlerValue(html, handler));
        }

        // 密码与新建令牌的字段
        Assert.Contains("name=\"currentPassword\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"newPassword\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"confirmPassword\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"tokenName\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"scope\" value=\"pick\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"expires\" value=\"90\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"expiresAt\"", html, StringComparison.Ordinal);
        // 范围只能从本人拥有的能力里选：作者有 content:post:edit，没有 site:settings
        Assert.Contains("name=\"caps\" value=\"content:post:edit\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"site:settings\"", html, StringComparison.Ordinal);

        // 还没有令牌：空态 + 只显示一次的提示
        Assert.Contains("还没有令牌", html, StringComparison.Ordinal);
        Assert.Contains("令牌只在创建时显示一次。", html, StringComparison.Ordinal);
        Assert.Contains($"action=\"{AccountActionEndpoints.Path}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 改显示名与简介生效()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var before = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(before);

        var (fields, headers) = await FormAsync(
            site,
            site.Author,
            "profile",
            ("displayName", "周以宁"),
            ("email", before.Email),
            ("slug", before.Slug),
            ("bio", "山海笔记的主编。"));
        var posted = await site.FormAsync(Path, fields, site.Author, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        Assert.Equal(Path, PathOf(posted.Headers.Location));
        Assert.Equal(("success", "已保存。"), Flash(posted));

        var after = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(after);
        Assert.Equal("周以宁", after.DisplayName);
        Assert.Equal("山海笔记的主编。", after.Bio);
        Assert.Equal("author", Assert.Single(after.Roles));
        Assert.Equal("author", after.UserName);
        Assert.Contains("value=\"周以宁\"", (await site.GetAsync(Path, site.Author, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 资料没填邮箱时回到页面带错误()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (fields, headers) = await FormAsync(site, site.Author, "profile", ("displayName", "author显示名"), ("email", ""), ("bio", "改了一半"));
        var posted = await site.FormAsync(Path, fields, site.Author, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("np-errsum", posted.Body, StringComparison.Ordinal);
        // 用户填的值留在页面上
        Assert.Contains("改了一半", posted.Body, StringComparison.Ordinal);
        var unchanged = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(unchanged);
        Assert.Equal("author显示名", unchanged.DisplayName);
    }

    [Fact]
    public async Task 当前密码不对时回到页面带错误()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (fields, headers) = await FormAsync(
            site,
            site.Author,
            "password",
            ("currentPassword", "不是我的密码"),
            ("newPassword", "another-pass-2"),
            ("confirmPassword", "another-pass-2"));
        var posted = await site.FormAsync(Path, fields, site.Author, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("当前密码不对。", posted.Body, StringComparison.Ordinal);
        Assert.Contains("强度：", posted.Body, StringComparison.Ordinal);
        Assert.NotNull(await site.Site.Users.CheckPasswordAsync("author", AdminSite.Password, Ct));
    }

    [Fact]
    public async Task 两次新密码不一致时回到页面带错误()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (fields, headers) = await FormAsync(
            site,
            site.Author,
            "password",
            ("currentPassword", AdminSite.Password),
            ("newPassword", "another-pass-2"),
            ("confirmPassword", "another-pass-3"));
        var posted = await site.FormAsync(Path, fields, site.Author, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("两次密码不一致。", posted.Body, StringComparison.Ordinal);
        Assert.NotNull(await site.Site.Users.CheckPasswordAsync("author", AdminSite.Password, Ct));
    }

    [Fact]
    public async Task 改密码成功后新密码可用()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        const string fresh = "another-pass-2";
        var (fields, headers) = await FormAsync(
            site,
            site.Author,
            "password",
            ("currentPassword", AdminSite.Password),
            ("newPassword", fresh),
            ("confirmPassword", fresh));
        var posted = await site.FormAsync(Path, fields, site.Author, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        Assert.Equal(("success", "已改密码。"), Flash(posted));
        Assert.NotNull(await site.Site.Users.CheckPasswordAsync("author", fresh, Ct));
        Assert.Null(await site.Site.Users.CheckPasswordAsync("author", AdminSite.Password, Ct));
    }

    [Fact]
    public async Task 新建令牌后明文只出现这一次吊销后从列表消失()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (fields, headers) = await FormAsync(
            site,
            site.Author,
            "token",
            ("tokenName", "发布脚本"),
            ("scope", "pick"),
            ("caps", "content:post:edit"),
            ("expires", "30"));
        var created = await site.FormAsync(Path, fields, site.Author, headers, Ct);

        // 不跳转：明文就在这一次的响应里，并且既不进闪存 cookie 也不进地址
        Assert.Equal(StatusCodes.Status200OK, created.StatusCode);
        Assert.Contains("令牌已创建", created.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-copy=", created.Body, StringComparison.Ordinal);
        Assert.Contains("我已保存", created.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(created.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal));

        var user = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(user);
        var token = Assert.Single(await TokensAsync(site, user.Id));
        Assert.Equal("发布脚本", token.Name);
        Assert.NotNull(token.Scopes);
        Assert.Equal("content:post:edit", Assert.Single(token.Scopes));
        Assert.NotNull(token.ExpiresAt);
        var secret = SecretPattern().Match(created.Body).Groups[1].Value;
        Assert.StartsWith("np_" + token.Prefix + "_", secret, StringComparison.Ordinal);

        // 再打开：列表里有它，明文没有了
        var again = await site.GetAsync(Path, site.Author, Ct);
        Assert.Contains("发布脚本", again.Body, StringComparison.Ordinal);
        Assert.Contains("np_" + token.Prefix, again.Body, StringComparison.Ordinal);
        Assert.Contains("content:post:edit", again.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, again.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("令牌已创建", again.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"{AccountActionEndpoints.Revoke}{token.Id.ToString(CultureInfo.InvariantCulture)}\"", again.Body, StringComparison.Ordinal);

        // 吊销
        var revoked = await ActionAsync(site, site.Author, AccountActionEndpoints.Revoke + token.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(StatusCodes.Status302Found, revoked.StatusCode);
        Assert.Equal(("success", "已吊销令牌。"), Flash(revoked));
        var gone = await site.GetAsync(Path, site.Author, Ct);
        Assert.DoesNotContain("发布脚本", gone.Body, StringComparison.Ordinal);
        Assert.Contains("还没有令牌", gone.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 令牌没名字或没选能力时回到页面带错误()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (noName, headers) = await FormAsync(site, site.Author, "token", ("tokenName", "  "), ("expires", "never"));
        var nameless = await site.FormAsync(Path, noName, site.Author, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, nameless.StatusCode);
        Assert.Contains("令牌要有名字。", nameless.Body, StringComparison.Ordinal);

        var (noCaps, headers2) = await FormAsync(site, site.Author, "token", ("tokenName", "照片同步"), ("scope", "pick"), ("expires", "never"));
        var empty = await site.FormAsync(Path, noCaps, site.Author, headers2, Ct);
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("选至少一个能力。", empty.Body, StringComparison.Ordinal);
        // 填过的名字留在页面上
        Assert.Contains("value=\"照片同步\"", empty.Body, StringComparison.Ordinal);

        var user = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(user);
        Assert.Empty(await TokensAsync(site, user.Id));
    }

    [Fact]
    public async Task 令牌登录的会话不能建令牌()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var user = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(user);
        var identity = new ClaimsIdentity(
            [
                new Claim(NetPressClaims.UserId, user.Id.ToString(CultureInfo.InvariantCulture)),
                new Claim(NetPressClaims.UserName, user.UserName),
                new Claim(NetPressClaims.TokenId, "1"),
            ],
            NetPressClaims.AuthenticationType);
        var byToken = new ClaimsPrincipal(identity);

        var page = await site.GetAsync(Path, byToken, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("用令牌登录时不能建令牌。", page.Body, StringComparison.Ordinal);
        Assert.Matches("name=\"tokenName\"[^>]*disabled", page.Body);

        var (fields, headers) = await FormAsync(site, byToken, "token", ("tokenName", "绕过去"), ("expires", "never"));
        var posted = await site.FormAsync(Path, fields, byToken, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("用令牌登录时不能建令牌。", posted.Body, StringComparison.Ordinal);
        Assert.Empty(await TokensAsync(site, user.Id));
    }

    [Fact]
    public async Task 吊销别人的令牌与防伪令牌不对时都不吊销()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(editor);
        await using (var scope = site.Site.CreateScope())
        {
            var tokens = scope.ServiceProvider.GetRequiredService<IAccessTokenService>();
            await tokens.CreateAsync(editor.Id, "编辑的令牌", null, null, Ct);
        }

        var mine = Assert.Single(await TokensAsync(site, editor.Id));

        // 作者吊销不了别人的
        var other = await ActionAsync(site, site.Author, AccountActionEndpoints.Revoke + mine.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(StatusCodes.Status302Found, other.StatusCode);
        Assert.Equal("error", Flash(other).Tone);
        Assert.Single(await TokensAsync(site, editor.Id));

        // 没有防伪令牌
        var forged = await site.FormAsync(
            AccountActionEndpoints.Path,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = AccountActionEndpoints.Revoke + mine.Id.ToString(CultureInfo.InvariantCulture) },
            site.Editor,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, forged.StatusCode);
        Assert.Equal("error", Flash(forged).Tone);
        Assert.Single(await TokensAsync(site, editor.Id));

        // 匿名
        var anonymous = await site.FormAsync(
            AccountActionEndpoints.Path,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "revoke:1" },
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task 匿名跳登录()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync(Path, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/login?returnUrl=" + Uri.EscapeDataString(Path), response.Headers.Location.ToString());
    }

    private static async Task<IReadOnlyList<AccessToken>> TokensAsync(AdminSite site, long userId)
    {
        await using var scope = site.Site.CreateScope();
        var tokens = scope.ServiceProvider.GetRequiredService<IAccessTokenService>();
        return [.. (await tokens.ListAsync(userId, Ct)).Where(static t => t.RevokedAt is null)];
    }

    /// <summary>打开账户页拿防伪令牌与某张命名表单的处理器名，拼成要 POST 的字段与请求头。</summary>
    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(
        AdminSite site,
        ClaimsPrincipal user,
        string form,
        params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", HandlerValue(page.Body, form)),
        };

        if (VersionPattern().Match(page.Body) is { Success: true } version)
        {
            list.Add(new KeyValuePair<string, string>("version", version.Groups[1].Value));
        }

        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    /// <summary>吊销动作：带防伪令牌提交到动作端点。</summary>
    private static async Task<TestResponse> ActionAsync(AdminSite site, ClaimsPrincipal user, string action)
    {
        var page = await site.GetAsync(Path, user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return await site.FormAsync(
            AccountActionEndpoints.Path,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = action, ["__RequestVerificationToken"] = token, ["returnUrl"] = Path },
            user,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
            Ct);
    }

    /// <summary>页面上某张命名表单的 <c>_handler</c> 值（有表单映射范围时会带前缀）。</summary>
    private static string HandlerValue(string html, string form)
    {
        foreach (Match match in HandlerPattern().Matches(html))
        {
            var value = match.Groups[1].Value;
            if (string.Equals(value, form, StringComparison.Ordinal) || value.EndsWith("." + form, StringComparison.Ordinal))
            {
                return value;
            }
        }

        Assert.Fail($"页面上没有名为「{form}」的表单");
        return "";
    }

    private static string PathOf(Microsoft.Extensions.Primitives.StringValues location) =>
        Uri.TryCreate(location.ToString(), UriKind.Absolute, out var uri) ? uri.PathAndQuery : location.ToString();

    private static (string Tone, string Text) Flash(TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex("name=\"version\"[^>]*value=\"([0-9]+)\"")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("data-np-copy=\"([^\"]+)\"")]
    private static partial Regex SecretPattern();
}
