using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Identity;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>一个站点完成应用登记、权限与防伪校验、同意模板、当前用户授权隔离及撤销删除。</summary>
public sealed partial class ApplicationsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 应用管理与当前用户授权场景()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)],
            static services => services.AddSingleton(new NetPressIdentityOptions { AllowInsecureOAuth = true }), Ct);

        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(ApplicationAdminService.PagePath, cancellationToken: Ct)).StatusCode);
        var authorPage = await site.GetAsync(ApplicationAdminService.PagePath, site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, authorPage.StatusCode);
        Assert.Contains("我的授权", authorPage.Body, StringComparison.Ordinal);
        Assert.Contains("users:applications", authorPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"redirectUris\"", authorPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("应用列表", authorPage.Body, StringComparison.Ordinal);
        var page = await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">应用</h1>", page.Body, StringComparison.Ordinal);
        Assert.Contains("users:applications", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"redirectUris\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"scopes\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("尚无应用。", page.Body, StringComparison.Ordinal);
        Assert.Contains("尚无授权。", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("client_secret", page.Body, StringComparison.Ordinal);

        List<KeyValuePair<string, string>> draft =
        [
            new("action", "create"), new("name", "测试 <应用>"),
            new("redirectUris", " https://client.example/callback\r\n\r\nhttp://127.0.0.1/callback \n"),
            new("scopes", "content:post:edit"),
        ];
        Assert.Equal(StatusCodes.Status401Unauthorized,
            (await site.FormAsync(ApplicationAdminService.ActionPath, draft, cancellationToken: Ct)).StatusCode);
        AssertFlash(await site.FormAsync(ApplicationAdminService.ActionPath, draft, site.Admin, cancellationToken: Ct), "error");
        AssertFlash(await Post(site, draft, site.Author), "error");
        AssertFlash(await Post(site, [new("action", "create"), new("name", "空回调")]), "error");
        AssertFlash(await Post(site, [new("action", "create"), new("name", "错误回调"), new("redirectUris", "http://client.example/callback")]), "error");
        AssertFlash(await Post(site, [.. draft.Where(static field => field.Key != "scopes"), new("scopes", "unknown:scope")]), "error");
        Assert.Contains("尚无应用。", (await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct)).Body, StringComparison.Ordinal);

        AssertFlash(await Post(site, draft), "success");
        page = await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct);
        Assert.Contains("测试 &lt;应用&gt;", page.Body, StringComparison.Ordinal);
        Assert.Contains("https://client.example/callback", page.Body, StringComparison.Ordinal);
        Assert.Contains("http://127.0.0.1/callback", page.Body, StringComparison.Ordinal);
        var clientId = Hidden(page.Body).Single(static field => field.Key == "clientId").Value;
        Assert.NotEmpty(clientId);

        // 真实登录会话打开同意页，检查动态内容编码、隐藏参数、防伪和两个决策按钮。
        var auth = await Login(site, "admin");
        var authorizePath = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = "https://client.example/callback",
            ["response_type"] = "code",
            ["scope"] = "content:post:edit",
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = new string('a', 43),
            ["state"] = "state<&\"",
        });
        var consent = await site.GetAsync(authorizePath, null, Headers(auth), Ct);
        Assert.Equal(StatusCodes.Status200OK, consent.StatusCode);
        Assert.Contains("<h1>授权应用</h1>", consent.Body, StringComparison.Ordinal);
        Assert.Contains("测试 &lt;应用&gt;", consent.Body, StringComparison.Ordinal);
        Assert.Contains("class=\"account-form\"", consent.Body, StringComparison.Ordinal);
        Assert.Contains("action=\"" + WebUtility.HtmlEncode(authorizePath) + "\"", consent.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"decision\" value=\"allow\">允许</button>", consent.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"decision\" value=\"deny\">取消</button>", consent.Body, StringComparison.Ordinal);
        var parameters = Hidden(consent.Body);
        Assert.Contains(parameters, static field => field.Key == "state" && field.Value == "state<&\"");
        Assert.Contains(parameters, field => field.Key == "client_id" && field.Value == clientId);
        Assert.Contains(parameters, static field => field.Key == "scope" && field.Value == "content:post:edit");
        var consentCookies = auth + "; " + Cookie(consent, "np_csrf");
        var forged = await site.FormAsync(authorizePath, [new("decision", "allow")], headers: Headers(auth), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, forged.StatusCode);
        var denied = await site.FormAsync(authorizePath, [.. parameters, new("decision", "deny")], headers: Headers(consentCookies), cancellationToken: Ct);
        Assert.Contains("error=access_denied", denied.Headers.Location.ToString(), StringComparison.Ordinal);
        var allowed = await site.FormAsync(authorizePath, [.. parameters, new("decision", "allow")], headers: Headers(consentCookies), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, allowed.StatusCode);
        Assert.Contains("code=", allowed.Headers.Location.ToString(), StringComparison.Ordinal);
        page = await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct);
        var grantId = Hidden(page.Body).Single(static field => field.Key == "grantId").Value;

        // 另一用户同意同一应用后，后台仍只列出当前用户的授权，伪造他人授权标识不能撤销。
        var authorAuth = await Login(site, "author");
        var authorConsent = await site.GetAsync(authorizePath, null, Headers(authorAuth), Ct);
        var authorAllowed = await site.FormAsync(authorizePath, [.. Hidden(authorConsent.Body), new("decision", "allow")],
            headers: Headers(authorAuth + "; " + Cookie(authorConsent, "np_csrf")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, authorAllowed.StatusCode);
        using var grants = JsonDocument.Parse((await site.GetAsync("/api/v1/oauth/grants", site.Author, Ct)).Body);
        var otherGrantId = grants.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetString()!;
        authorPage = await site.GetAsync(ApplicationAdminService.PagePath, site.Author, Ct);
        Assert.Equal(otherGrantId, Hidden(authorPage.Body).Single(static field => field.Key == "grantId").Value);
        Assert.DoesNotContain("name=\"redirectUris\"", authorPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("应用列表", authorPage.Body, StringComparison.Ordinal);
        AssertFlash(await Post(site, [new("action", "revoke"), new("grantId", grantId)], site.Author), "error");
        page = await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct);
        Assert.Equal(grantId, Hidden(page.Body).Single(static field => field.Key == "grantId").Value);
        AssertFlash(await Post(site, [new("action", "revoke"), new("grantId", otherGrantId)]), "error");
        AssertFlash(await site.FormAsync(ApplicationAdminService.ActionPath, [new("action", "revoke"), new("grantId", grantId)], site.Admin, cancellationToken: Ct), "error");
        AssertFlash(await Post(site, [new("action", "revoke"), new("grantId", grantId)]), "success");
        Assert.Contains("尚无授权。", (await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct)).Body, StringComparison.Ordinal);
        using var remaining = JsonDocument.Parse((await site.GetAsync("/api/v1/oauth/grants", site.Author, Ct)).Body);
        Assert.Equal(otherGrantId, remaining.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetString());
        AssertFlash(await Post(site, [new("action", "revoke"), new("grantId", otherGrantId)], site.Author), "success");
        Assert.Contains("尚无授权。", (await site.GetAsync(ApplicationAdminService.PagePath, site.Author, Ct)).Body, StringComparison.Ordinal);

        AssertFlash(await Post(site, [new("action", "delete"), new("clientId", clientId)], site.Author), "error");
        AssertFlash(await site.FormAsync(ApplicationAdminService.ActionPath, [new("action", "delete"), new("clientId", clientId)], site.Admin, cancellationToken: Ct), "error");
        AssertFlash(await Post(site, [new("action", "delete"), new("clientId", clientId)]), "success");
        Assert.Contains("尚无应用。", (await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct)).Body, StringComparison.Ordinal);
        AssertFlash(await Post(site, [new("action", "delete"), new("clientId", clientId)]), "error");
    }

    private static async Task<TestResponse> Post(AdminSite site, List<KeyValuePair<string, string>> fields, ClaimsPrincipal? user = null)
    {
        user ??= site.Admin;
        var page = await site.GetAsync("/admin", user, Ct);
        return await site.FormAsync(ApplicationAdminService.ActionPath,
            [.. fields, Hidden(page.Body).First(static field => field.Key == "__RequestVerificationToken")],
            user, Headers(Cookie(page, "np_csrf")), Ct);
    }

    private static async Task<string> Login(AdminSite site, string userName)
    {
        var page = await site.GetAsync("/admin/login", cancellationToken: Ct);
        var login = await site.FormAsync("/account/login",
            [new("userName", userName), new("password", AdminSite.Password), Hidden(page.Body).First(static field => field.Key == "__RequestVerificationToken")],
            headers: Headers(Cookie(page, "np_csrf")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, login.StatusCode);
        return Cookie(login, "np_auth");
    }

    private static Dictionary<string, string> Headers(string cookies) => new(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookies };

    private static string Cookie(TestResponse response, string name) => response.Headers.SetCookie.Select(static cookie => cookie!.Split(';')[0])
        .First(cookie => cookie.StartsWith(name + "=", StringComparison.Ordinal));

    private static List<KeyValuePair<string, string>> Hidden(string html) =>
        [.. HiddenPattern().Matches(html).Cast<Match>().Select(static match =>
            new KeyValuePair<string, string>(WebUtility.HtmlDecode(match.Groups[1].Value), WebUtility.HtmlDecode(match.Groups[2].Value)))];

    private static void AssertFlash(TestResponse response, string tone)
    {
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(ApplicationAdminService.PagePath, response.Headers.Location.ToString());
        Assert.Contains(tone, Cookie(response, "np_flash"), StringComparison.Ordinal);
    }

    [GeneratedRegex("<input[^>]*type=\"hidden\"[^>]*name=\"([^\"]+)\"[^>]*value=\"([^\"]*)\"")]
    private static partial Regex HiddenPattern();
}
