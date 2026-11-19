using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Identity;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个完整站点覆盖公共客户端的授权码、S256、真实会话、委托能力和即时失效边界。</summary>
public sealed class OAuthFlowTests
{
    private const string CreateScope = "content:post:create";
    private const string Callback = "https://client.example.test/callback";
    private const string CreateDraft = "/api/v1/abilities/core.post.create-draft/run";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 公共客户端PKCE授权草稿工作流与身份撤销安全边界()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(OAuthFlowProbePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;
        var resource = site.Services.GetRequiredService<ISiteInfo>().Current.Url.TrimEnd('/') + "/";

        // 系统身份通过 SDK 登记公共客户端，非法登记不产生应用。
        var application = await RegisterAsync(site);
        Assert.False(string.IsNullOrWhiteSpace(application.ClientId));
        Assert.Equal("OAuth 草稿助手", application.Name);
        Assert.Equal([Callback], application.RedirectUris);
        Assert.Equal([CreateScope], application.Scopes);

        var discovery = await SendAsync(site, new TestRequest("/.well-known/oauth-authorization-server"));
        AssertStatus(StatusCodes.Status200OK, discovery);
        var metadata = ApiClient.Json(discovery);
        Assert.Equal(new Uri(resource), new Uri(metadata.GetProperty("issuer").GetString()!));
        Assert.Equal("/connect/authorize", new Uri(metadata.GetProperty("authorization_endpoint").GetString()!).AbsolutePath);
        Assert.Equal("/connect/token", new Uri(metadata.GetProperty("token_endpoint").GetString()!).AbsolutePath);
        Assert.Equal("/connect/revoke", new Uri(metadata.GetProperty("revocation_endpoint").GetString()!).AbsolutePath);
        Assert.Equal(["authorization_code"], Strings(metadata.GetProperty("grant_types_supported")));
        Assert.Equal(["code"], Strings(metadata.GetProperty("response_types_supported")));
        Assert.Equal(["S256"], Strings(metadata.GetProperty("code_challenge_methods_supported")));
        Assert.Contains("none", Strings(metadata.GetProperty("token_endpoint_auth_methods_supported")));
        Assert.Contains(CreateScope, Strings(metadata.GetProperty("scopes_supported")));
        Assert.DoesNotContain("openid", Strings(metadata.GetProperty("scopes_supported")));
        Assert.DoesNotContain("offline_access", Strings(metadata.GetProperty("scopes_supported")));
        var protectedResource = await SendAsync(site, new TestRequest("/.well-known/oauth-protected-resource"));
        AssertStatus(StatusCodes.Status200OK, protectedResource);
        var resourceMetadata = ApiClient.Json(protectedResource);
        Assert.Equal(resource, resourceMetadata.GetProperty("resource").GetString());
        Assert.Equal([resource], Strings(resourceMetadata.GetProperty("authorization_servers")));
        Assert.Equal(["header"], Strings(resourceMetadata.GetProperty("bearer_methods_supported")));
        Assert.Contains(CreateScope, Strings(resourceMetadata.GetProperty("scopes_supported")));
        var anonymous = await JsonAsync(site, "POST", CreateDraft, new { title = "匿名" });
        AssertStatus(StatusCodes.Status401Unauthorized, anonymous);
        Assert.Contains(resource + ".well-known/oauth-protected-resource", anonymous.Headers.WWWAuthenticate.ToString(), StringComparison.Ordinal);

        var cookie = await LoginAsync(site, "author", TestUsers.Password);
        var authorization = Parameters(application.ClientId, resource);
        var insecure = await site.SendAsync(new TestRequest(AuthorizePath(authorization)), Ct);
        AssertStatus(StatusCodes.Status400BadRequest, insecure);
        Assert.True(string.IsNullOrEmpty(insecure.Headers.Location));
        var loginRequired = await SendAsync(site, new TestRequest(AuthorizePath(authorization)));
        AssertStatus(StatusCodes.Status302Found, loginRequired);
        Assert.Contains("/account/login", loginRequired.Headers.Location.ToString(), StringComparison.Ordinal);

        // 授权入口拒绝缺少挑战、明文 PKCE、未登记的回调和超出登记范围的 scope。
        var missingChallenge = new Dictionary<string, string>(authorization);
        missingChallenge.Remove("code_challenge");
        missingChallenge.Remove("code_challenge_method");
        AssertAuthorizationRequestError(await AuthorizeGetAsync(site, missingChallenge, cookie), "invalid_request", authorization["state"]);
        var plain = new Dictionary<string, string>(authorization) { ["code_challenge_method"] = "plain" };
        AssertAuthorizationRequestError(await AuthorizeGetAsync(site, plain, cookie), "invalid_request", authorization["state"]);
        var badRedirect = new Dictionary<string, string>(authorization) { ["redirect_uri"] = Callback + "/unregistered" };
        var rejectedRedirect = await AuthorizeGetAsync(site, badRedirect, cookie);
        AssertStatus(StatusCodes.Status400BadRequest, rejectedRedirect);
        Assert.True(string.IsNullOrEmpty(rejectedRedirect.Headers.Location));
        var excessiveScope = new Dictionary<string, string>(authorization) { ["scope"] = "content:post:edit" };
        AssertAuthorizationRequestError(await AuthorizeGetAsync(site, excessiveScope, cookie), "invalid_request", authorization["state"]);
        var wrongResource = new Dictionary<string, string>(authorization) { ["resource"] = "https://other.example.test/" };
        AssertAuthorizationRequestError(await AuthorizeGetAsync(site, wrongResource, cookie), "invalid_target", authorization["state"]);
        var subscriberCookie = await LoginAsync(site, "subscriber", TestUsers.Password);
        AssertAuthorizationError(await AuthorizeGetAsync(site, authorization, subscriberCookie), "access_denied", authorization["state"]);

        var consent = await ConsentAsync(site, authorization, cookie);
        var withoutCsrf = new Dictionary<string, string>(authorization) { ["decision"] = "allow" };
        AssertStatus(StatusCodes.Status400BadRequest, await FormAsync(site, "/connect/authorize", withoutCsrf, consent.Cookie));
        var forgedCsrf = new Dictionary<string, string>(consent.Fields) { ["__RequestVerificationToken"] = "forged" };
        AssertStatus(StatusCodes.Status400BadRequest, await FormAsync(site, "/connect/authorize", forgedCsrf, consent.Cookie));
        consent.Fields["decision"] = "deny";
        AssertAuthorizationError(await FormAsync(site, "/connect/authorize", consent.Fields, consent.Cookie), "access_denied", authorization["state"]);
        Assert.Empty(await WithCookieAsync(site, cookie, service => service.ListGrantsAsync(Ct)));

        // 每次失败兑换使用独立授权码，避免一次失败掩盖另一条边界。
        foreach (var verifier in new string?[] { null, new('x', 43) })
        {
            var pending = await AuthorizeAsync(site, application.ClientId, resource, cookie);
            var rejected = await ExchangeAsync(site, application.ClientId, pending.Code, verifier);
            AssertTokenError(rejected, verifier is null ? "invalid_request" : "invalid_grant");
        }

        var mismatchedCode = await AuthorizeAsync(site, application.ClientId, resource, cookie);
        AssertTokenError(await ExchangeAsync(site, application.ClientId, mismatchedCode.Code, mismatchedCode.Verifier, Callback + "/unregistered"), "invalid_grant");

        // 真实 Cookie 同意后只凭客户端 ID、授权码与 verifier 兑换，不提供 secret。
        var code = await AuthorizeAsync(site, application.ClientId, resource, cookie);
        var accessToken = ReadToken(await ExchangeAsync(site, application.ClientId, code.Code, code.Verifier));
        factory.Recorder.Clear();
        var created = await JsonAsync(site, "POST", CreateDraft, new { title = "OAuth 草稿", text = "<b>委托内容</b>" }, bearer: accessToken);
        AssertStatus(StatusCodes.Status200OK, created);
        var post = ApiClient.Json(created);
        var postId = post.GetProperty("id").GetInt64();
        Assert.Equal(authorId, post.GetProperty("authorId").GetInt64());
        Assert.Equal(ContentStatus.Draft, post.GetProperty("status").GetString());
        Assert.Contains($"oauth:{authorId}:{application.ClientId}:{CreateScope}", factory.Recorder.Events);
        Assert.Equal(ContentStatus.Draft, (await site.Content.GetAsync(postId, Ct))!.Status);
        AssertStatus(StatusCodes.Status403Forbidden, await JsonAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run",
            new { id = postId, version = 0, title = "越权修改" }, bearer: accessToken));
        Assert.Equal("OAuth 草稿", (await site.Content.GetAsync(postId, Ct))!.Title);
        AssertStatus(StatusCodes.Status403Forbidden, await JsonAsync(site, "POST", "/api/v1/me/tokens", new { name = "委托再委托" }, bearer: accessToken));

        var oldShell = site.Shell;
        await site.ReloadAsync([typeof(PostsPlugin), typeof(OAuthFlowProbePlugin)], Ct);
        Assert.NotSame(oldShell, site.Shell);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: accessToken));
        AssertTokenError(await ExchangeAsync(site, application.ClientId, code.Code, code.Verifier), "invalid_grant");

        // 标准撤销端点与用户授权撤销都在下一个资源请求生效。
        var revocable = await IssueTokenAsync(site, application.ClientId, resource, cookie);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: revocable));
        AssertStatus(StatusCodes.Status200OK, await FormAsync(site, "/connect/revoke", new Dictionary<string, string>
        {
            ["client_id"] = application.ClientId,
            ["token"] = revocable,
            ["token_type_hint"] = "access_token",
        }));
        AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "GET", "/api/v1/me", bearer: revocable));
        var previousGrants = await WithCookieAsync(site, cookie, service => service.ListGrantsAsync(Ct));
        var revokedByUser = await IssueTokenAsync(site, application.ClientId, resource, cookie);
        var grants = await WithCookieAsync(site, cookie, service => service.ListGrantsAsync(Ct));
        var grant = Assert.Single(grants, item => previousGrants.All(previous => previous.Id != item.Id));
        Assert.Equal(application.ClientId, grant.ClientId);
        Assert.Equal([CreateScope], grant.Scopes);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: revokedByUser));
        Assert.False(await WithCookieAsync(site, cookie, service => service.RevokeGrantAsync("not-a-grant", Ct)));
        Assert.True(await WithCookieAsync(site, cookie, service => service.RevokeGrantAsync(grant.Id, Ct)));
        Assert.DoesNotContain(await WithCookieAsync(site, cookie, service => service.ListGrantsAsync(Ct)), item => item.Id == grant.Id);
        AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "GET", "/api/v1/me", bearer: revokedByUser));

        // 连续输错密码锁定账户，已签发的访问令牌与未兑换的授权码都失效。
        var lockedToken = await IssueTokenAsync(site, application.ClientId, resource, cookie);
        var lockedCode = await AuthorizeAsync(site, application.ClientId, resource, cookie);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: lockedToken));
        for (var attempt = 0; attempt < 10; attempt++)
        {
            AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = "wrong-password" }));
        }

        await using (var scope = site.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.True((await directory.GetAsync(authorId, Ct))!.IsLockedOut);
        }

        AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "GET", "/api/v1/me", bearer: lockedToken));
        AssertTokenError(await ExchangeAsync(site, application.ClientId, lockedCode.Code, lockedCode.Verifier), "invalid_grant");
        await using (var scope = site.CreateScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<IUserDirectory>().UnlockAsync(authorId, Ct));
        }

        cookie = await LoginAsync(site, "author", TestUsers.Password);
        var stampedToken = await IssueTokenAsync(site, application.ClientId, resource, cookie);
        var stampedCode = await AuthorizeAsync(site, application.ClientId, resource, cookie);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: stampedToken));
        const string newPassword = "oauth-new-password-2";
        await using (var scope = site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SetPasswordAsync(authorId, newPassword, Ct)).Vetoed);
        }

        AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "GET", "/api/v1/me", bearer: stampedToken));
        AssertTokenError(await ExchangeAsync(site, application.ClientId, stampedCode.Code, stampedCode.Verifier), "invalid_grant");

        // FakeTimeProvider 驱动协议期限，授权码五分钟、访问令牌十五分钟。
        cookie = await LoginAsync(site, "author", newPassword);
        var expiredCode = await AuthorizeAsync(site, application.ClientId, resource, cookie);
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        AssertTokenError(await ExchangeAsync(site, application.ClientId, expiredCode.Code, expiredCode.Verifier), "invalid_grant");
        var expiredToken = await IssueTokenAsync(site, application.ClientId, resource, cookie);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: expiredToken));
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "GET", "/api/v1/me", bearer: expiredToken));

        // 原 PAT 流程继续经真实 Cookie 与 CSRF 创建，Bearer 能调用同一个草稿能力。
        var csrf = await JsonAsync(site, "GET", "/api/v1/account/csrf", cookie: cookie);
        AssertStatus(StatusCodes.Status200OK, csrf);
        var pat = await SendAsync(site, new TestRequest("/api/v1/me/tokens")
        {
            Method = "POST",
            Body = "{\"name\":\"兼容 PAT\",\"scopes\":[\"content:post:create\"]}",
            Headers = ApiClient.Headers(("Cookie", cookie + "; " + ApiClient.Cookie(csrf, "np_csrf")), ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!)),
        });
        AssertStatus(StatusCodes.Status201Created, pat);
        var patSecret = ApiClient.Json(pat).GetProperty("secret").GetString()!;
        Assert.StartsWith("np_", patSecret, StringComparison.Ordinal);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "POST", CreateDraft, new { title = "PAT 草稿" }, bearer: patSecret));
        AssertStatus(StatusCodes.Status403Forbidden, await JsonAsync(site, "POST", "/api/v1/me/tokens", new { name = "PAT 再委托" }, bearer: patSecret));

        // 修改站点地址立即更新发现和验证配置，旧地址的令牌不能继续访问。
        var oldAddressToken = await IssueTokenAsync(site, application.ClientId, resource, cookie);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: oldAddressToken));
        var adminCookie = await LoginAsync(site, "admin", TestUsers.Password);
        var adminCsrf = await JsonAsync(site, "GET", "/api/v1/account/csrf", cookie: adminCookie);
        AssertStatus(StatusCodes.Status200OK, adminCsrf);
        const string newResource = "https://renamed.example.test/";
        AssertStatus(StatusCodes.Status200OK, await SendAsync(site, new TestRequest("/api/v1/settings/site")
        {
            Method = "PUT",
            Body = "{\"url\":\"https://renamed.example.test\"}",
            Headers = ApiClient.Headers(("Cookie", adminCookie + "; " + ApiClient.Cookie(adminCsrf, "np_csrf")), ("X-CSRF-Token", ApiClient.Json(adminCsrf).GetProperty("token").GetString()!)),
        }));
        var renamedDiscovery = await SendAsync(site, new TestRequest("/.well-known/oauth-authorization-server"));
        AssertStatus(StatusCodes.Status200OK, renamedDiscovery);
        Assert.Equal(new Uri(newResource), new Uri(ApiClient.Json(renamedDiscovery).GetProperty("issuer").GetString()!));
        var renamedResource = await SendAsync(site, new TestRequest("/.well-known/oauth-protected-resource"));
        AssertStatus(StatusCodes.Status200OK, renamedResource);
        Assert.Equal(newResource, ApiClient.Json(renamedResource).GetProperty("resource").GetString());
        AssertStatus(StatusCodes.Status401Unauthorized, await JsonAsync(site, "GET", "/api/v1/me", bearer: oldAddressToken));
        var newAddressToken = await IssueTokenAsync(site, application.ClientId, newResource, cookie);
        AssertStatus(StatusCodes.Status200OK, await JsonAsync(site, "GET", "/api/v1/me", bearer: newAddressToken));
    }

    private static async Task<OAuthApplication> RegisterAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IOAuthApplicationService>();
        Assert.True(scope.ServiceProvider.GetRequiredService<ICurrentUser>().Principal.IsSystem());
        var draft = new OAuthApplicationDraft { Name = " OAuth 草稿助手 ", RedirectUris = [Callback], Scopes = [CreateScope] };
        foreach (var invalid in new[]
        {
            draft with { Name = " " }, draft with { Name = new string('长', 201) }, draft with { RedirectUris = [] },
            draft with { RedirectUris = ["/callback"] }, draft with { RedirectUris = ["http://client.example.test/callback"] },
            draft with { RedirectUris = [Callback + "#fragment"] }, draft with { RedirectUris = ["https://user:pass@client.example.test/callback"] },
            draft with { Scopes = ["unknown:scope"] },
        })
        {
            await Assert.ThrowsAsync<UserException>(() => service.CreateAsync(invalid, Ct));
        }

        Assert.Empty(await service.ListAsync(Ct));
        var application = await service.CreateAsync(draft, Ct);
        var loopback = await service.CreateAsync(draft with { Name = "本机客户端", RedirectUris = ["http://127.0.0.1:8765/callback"] }, Ct);
        Assert.NotEqual(application.ClientId, loopback.ClientId);
        Assert.Equal(["http://127.0.0.1:8765/callback"], loopback.RedirectUris);
        Assert.True(await service.DeleteAsync(loopback.ClientId, Ct));
        Assert.Equal(application.ClientId, Assert.Single(await service.ListAsync(Ct)).ClientId);
        return application;
    }

    private static Dictionary<string, string> Parameters(string clientId, string resource, string? verifier = null) => new()
    {
        ["client_id"] = clientId,
        ["redirect_uri"] = Callback,
        ["response_type"] = "code",
        ["scope"] = CreateScope,
        ["resource"] = resource,
        ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier ?? new string('v', 43)))),
        ["code_challenge_method"] = "S256",
        ["state"] = Guid.NewGuid().ToString("N"),
    };

    private static string AuthorizePath(Dictionary<string, string> parameters) =>
        "/connect/authorize" + QueryString.Create(parameters.Select(static pair => new KeyValuePair<string, string?>(pair.Key, pair.Value))).ToUriComponent();

    private static Task<TestResponse> AuthorizeGetAsync(TestSite site, Dictionary<string, string> parameters, string cookie) =>
        SendAsync(site, new TestRequest(AuthorizePath(parameters)) { Headers = ApiClient.Headers(("Cookie", cookie)) });

    private static async Task<(Dictionary<string, string> Fields, string Cookie)> ConsentAsync(TestSite site, Dictionary<string, string> parameters, string cookie)
    {
        var page = await AuthorizeGetAsync(site, parameters, cookie);
        AssertStatus(StatusCodes.Status200OK, page);
        Assert.Contains("no-store", page.Headers.CacheControl.ToString().Split(',', StringSplitOptions.TrimEntries));
        Assert.Equal("no-referrer", page.Headers["Referrer-Policy"].ToString());
        var match = Regex.Match(page.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, page.Body);
        return (new Dictionary<string, string>(parameters)
        {
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups[1].Value),
            ["decision"] = "allow",
        }, cookie + "; " + ApiClient.Cookie(page, "np_csrf"));
    }

    private static async Task<(string Code, string Verifier)> AuthorizeAsync(TestSite site, string clientId, string resource, string cookie)
    {
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var parameters = Parameters(clientId, resource, verifier);
        var consent = await ConsentAsync(site, parameters, cookie);
        var response = await FormAsync(site, "/connect/authorize", consent.Fields, consent.Cookie);
        AssertStatus(StatusCodes.Status302Found, response);
        var redirect = new Uri(response.Headers.Location.ToString());
        Assert.Equal(Callback, redirect.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal(parameters["state"], query["state"].ToString());
        Assert.False(query.ContainsKey("error"), response.Headers.Location.ToString());
        Assert.False(string.IsNullOrWhiteSpace(query["code"]));
        return (query["code"].ToString(), verifier);
    }

    private static Task<TestResponse> ExchangeAsync(TestSite site, string clientId, string code, string? verifier, string redirect = Callback)
    {
        var fields = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code,
            ["redirect_uri"] = redirect,
        };
        if (verifier is not null)
        {
            fields["code_verifier"] = verifier;
        }

        return FormAsync(site, "/connect/token", fields);
    }

    private static async Task<string> IssueTokenAsync(TestSite site, string clientId, string resource, string cookie)
    {
        var code = await AuthorizeAsync(site, clientId, resource, cookie);
        return ReadToken(await ExchangeAsync(site, clientId, code.Code, code.Verifier));
    }

    private static string ReadToken(TestResponse response)
    {
        AssertStatus(StatusCodes.Status200OK, response);
        var token = ApiClient.Json(response);
        Assert.Equal("Bearer", token.GetProperty("token_type").GetString());
        Assert.Equal(900, token.GetProperty("expires_in").GetInt32());
        Assert.Equal(CreateScope, token.GetProperty("scope").GetString());
        Assert.False(token.TryGetProperty("refresh_token", out _));
        Assert.False(token.TryGetProperty("id_token", out _));
        var accessToken = token.GetProperty("access_token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(accessToken));
        return accessToken;
    }

    /// <summary>协议校验可能在回调地址获信任前终止，此时校验本地错误而不要求重定向。</summary>
    private static void AssertAuthorizationRequestError(TestResponse response, string error, string state)
    {
        if (response.StatusCode == StatusCodes.Status400BadRequest)
        {
            Assert.True(string.IsNullOrEmpty(response.Headers.Location));
            Assert.Equal("error:" + error, response.Body.Split('\n')[0].TrimEnd('\r'));
            Assert.DoesNotContain("code:", response.Body, StringComparison.Ordinal);
            return;
        }

        AssertAuthorizationError(response, error, state);
    }

    private static void AssertAuthorizationError(TestResponse response, string error, string state)
    {
        AssertStatus(StatusCodes.Status302Found, response);
        var redirect = new Uri(response.Headers.Location.ToString());
        Assert.Equal(Callback, redirect.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal(error, query["error"].ToString());
        Assert.Equal(state, query["state"].ToString());
        Assert.False(query.ContainsKey("code"));
    }

    private static void AssertTokenError(TestResponse response, string error)
    {
        AssertStatus(StatusCodes.Status400BadRequest, response);
        var json = ApiClient.Json(response);
        Assert.Equal(error, json.GetProperty("error").GetString());
        Assert.False(json.TryGetProperty("access_token", out _));
    }

    private static void AssertStatus(int status, TestResponse response) =>
        Assert.True(response.StatusCode == status, $"预期 HTTP {status}，实际 {response.StatusCode}；Location={response.Headers.Location}；Body={response.Body}");

    private static string?[] Strings(System.Text.Json.JsonElement value) => [.. value.EnumerateArray().Select(static item => item.GetString())];

    private static async Task<string> LoginAsync(TestSite site, string userName, string password)
    {
        var response = await JsonAsync(site, "POST", "/api/v1/account/login", new { userName, password });
        AssertStatus(StatusCodes.Status200OK, response);
        return ApiClient.Cookie(response, "np_auth");
    }

    /// <summary>仅授权管理辅助直接调用 SDK，用户身份仍从真实登录 Cookie 验证取得。</summary>
    private static async Task<T> WithCookieAsync<T>(TestSite site, string cookie, Func<IOAuthApplicationService, Task<T>> action)
    {
        await using var scope = site.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = Ct };
        context.Request.Scheme = "https";
        context.Request.Headers.Cookie = cookie;
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = context;
        try
        {
            var login = await context.AuthenticateAsync(NetPressAuthentication.CookieScheme);
            Assert.True(login.Succeeded);
            context.User = login.Principal!;
            return await action(scope.ServiceProvider.GetRequiredService<IOAuthApplicationService>());
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private static Task<TestResponse> JsonAsync(TestSite site, string method, string path, object? body = null, string? cookie = null, string? bearer = null)
    {
        var headers = new Dictionary<string, string>();
        if (cookie is not null)
        {
            headers["Cookie"] = cookie;
        }

        if (bearer is not null)
        {
            headers["Authorization"] = "Bearer " + bearer;
        }

        return SendAsync(site, new TestRequest(path)
        {
            Method = method,
            Headers = headers,
            Body = body is null ? null : System.Text.Json.JsonSerializer.Serialize(body, body.GetType(), System.Text.Json.JsonSerializerOptions.Web),
        });
    }

    private static Task<TestResponse> FormAsync(TestSite site, string path, Dictionary<string, string> fields, string? cookie = null) =>
        SendAsync(site, new TestRequest(path)
        {
            Method = "POST",
            ContentType = "application/x-www-form-urlencoded",
            Body = string.Join('&', fields.Select(static pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))),
            Headers = cookie is null ? new Dictionary<string, string>() : ApiClient.Headers(("Cookie", cookie)),
        });

    /// <summary>复用完整 Shell 请求管线，只将测试运输协议设置为 HTTPS，保留生产安全选项。</summary>
    private static async Task<TestResponse> SendAsync(TestSite site, TestRequest request)
    {
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Request.Method = request.Method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost");
        var question = request.Path.IndexOf('?', StringComparison.Ordinal);
        context.Request.Path = question < 0 ? request.Path : request.Path[..question];
        context.Request.QueryString = question < 0 ? QueryString.Empty : new QueryString(request.Path[question..]);
        foreach (var (name, value) in request.Headers)
        {
            context.Request.Headers[name] = value;
        }

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request.Body ?? ""));
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(request.Body is not null));
        context.Request.Body = input;
        context.Request.ContentLength = input.Length;
        context.Request.ContentType = request.ContentType;
        using var output = new MemoryStream();
        context.Response.Body = output;
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = context;
        try
        {
            var middleware = new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost);
            await middleware.InvokeAsync(context);
        }
        finally
        {
            accessor.HttpContext = null;
        }

        return new TestResponse(context.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), context.Response.Headers);
    }

    private sealed class BodyDetection(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }
}

/// <summary>从真实内容保存钩子观察当前用户的委托声明。</summary>
public sealed class OAuthFlowProbePlugin : Plugin
{
    public override void Configure(IShellBuilder shell) =>
        shell.Hooks.On(ContentHooks.Saved, static (_, context) =>
        {
            var current = context.Services.GetRequiredService<ICurrentUser>();
            context.Services.GetRequiredService<Recorder>().Add($"oauth:{current.Id}:{current.Principal.FindFirst(NetPressClaims.OAuthClientId)?.Value}:{current.Principal.FindFirst(NetPressClaims.TokenScopes)?.Value}");
            return ValueTask.CompletedTask;
        }, id: "oauth-identity");
}
