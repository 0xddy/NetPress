using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace NetPress.E2E.Tests;

/// <summary>真宿主 OAuth 授权码与 PKCE 经官方 MCP 客户端创建草稿的完整场景。</summary>
/// <param name="host">临时站点与浏览器夹具。</param>
public sealed class OAuthMcpFlowTests(HostFixture host) : E2EFlow(host)
{
    private const string McpPath = "/api/netpress.mcp/v1/mcp";
    private const string RedirectUri = "http://127.0.0.1/callback";
    private const string Scope = "content:post:create";
    private const string ProtocolVersion = "2025-11-25";
    private const string ListRequest = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";

    /// <summary>登记公共客户端、浏览器同意、PKCE 换令牌、发现 MCP 并持久化草稿，撤销授权后拒绝旧令牌。</summary>
    [Fact]
    public async Task OAuth授权码PKCE经官方MCP创建草稿_发现元数据并撤销授权()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var cancellationToken = TestContext.Current.CancellationToken;
        var endpoint = new Uri(Host.Url(McpPath));
        using var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        http.DefaultRequestHeaders.Add("MCP-Protocol-Version", ProtocolVersion);

        // 从端点实际返回的挑战发现元数据，并访问该地址。
        using (var request = new StringContent(ListRequest, Encoding.UTF8, "application/json"))
        using (var response = await http.PostAsync(endpoint, request, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var challenge = Assert.Single(response.Headers.WwwAuthenticate, static value => value.Scheme == "Bearer");
            Assert.NotNull(challenge.Parameter);
            var metadataParameter = Assert.Single(challenge.Parameter.Split(',').Select(static value => value.Trim()),
                static value => value.StartsWith("resource_metadata=", StringComparison.Ordinal));
            var metadataUri = new Uri(metadataParameter["resource_metadata=".Length..].Trim('"'));
            Assert.Equal(Host.Url("/.well-known/oauth-protected-resource"), metadataUri.AbsoluteUri);
            using var metadataResponse = await http.GetAsync(metadataUri, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);
            using var metadata = JsonDocument.Parse(await metadataResponse.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(Host.BaseUrl + "/", metadata.RootElement.GetProperty("resource").GetString());
            Assert.Equal(Host.BaseUrl + "/", Assert.Single(metadata.RootElement.GetProperty("authorization_servers").EnumerateArray()).GetString());
            Assert.Contains(metadata.RootElement.GetProperty("scopes_supported").EnumerateArray(), static scope => scope.GetString() == Scope);
            Assert.Contains(metadata.RootElement.GetProperty("bearer_methods_supported").EnumerateArray(), static method => method.GetString() == "header");
        }

        var me = await ApiAsync(page, "/api/v1/me");
        var applicationName = "OAuth MCP E2E " + Guid.NewGuid().ToString("N");
        var application = await ApiAsync(page, "/api/v1/oauth/applications", "POST", new
        {
            name = applicationName,
            redirectUris = new[] { RedirectUri },
            scopes = new[] { Scope },
        }, expectedStatus: 201);
        var clientId = application.GetProperty("clientId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(clientId));

        try
        {
            await page.GotoAsync("/admin/applications");
            await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("应用");
            await ExpectVisibleAsync(page.GetByText(applicationName, new PageGetByTextOptions { Exact = true }));
            await ScreenshotAsync(page, "applications.png");

            var accessToken = await AuthorizeAsync(session, http, clientId, applicationName);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            await using var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
            }, http);
            await using var client = await McpClient.CreateAsync(transport,
                new McpClientOptions { ProtocolVersion = ProtocolVersion }, cancellationToken: cancellationToken);
            Assert.Null(client.SessionId);
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            Assert.Equal(new[] { "core.post.create-draft", "core.site.get" },
                tools.Select(static tool => tool.Name).Order(StringComparer.Ordinal));
            var site = ReadResult(await client.CallToolAsync("core.site.get", new Dictionary<string, object?>(), cancellationToken: cancellationToken));
            Assert.Equal("E2E", site.GetProperty("name").GetString());
            Assert.Equal(Host.BaseUrl, site.GetProperty("url").GetString()?.TrimEnd('/'));

            var title = "OAuth MCP 草稿 " + Guid.NewGuid().ToString("N");
            const string Text = "真实 OAuth 授权后由官方 MCP 客户端创建的正文。";
            var created = ReadResult(await client.CallToolAsync("core.post.create-draft", new Dictionary<string, object?>
            {
                ["title"] = title,
                ["text"] = Text,
            }, cancellationToken: cancellationToken));
            var postId = created.GetProperty("id").GetInt64();
            Assert.True(postId > 0);
            Assert.Equal(title, created.GetProperty("title").GetString());
            Assert.Equal("draft", created.GetProperty("status").GetString());
            Assert.Equal(me.GetProperty("id").GetInt64(), created.GetProperty("authorId").GetInt64());
            var paragraph = Assert.Single(created.GetProperty("body").GetProperty("blocks").EnumerateArray());
            Assert.Equal("core/paragraph", paragraph.GetProperty("type").GetString());
            Assert.Equal(Text, paragraph.GetProperty("attrs").GetProperty("text").GetString());
            using var persisted = JsonDocument.Parse(await FetchContentAsync(page, postId));
            foreach (var property in created.EnumerateObject())
            {
                Assert.True(JsonElement.DeepEquals(property.Value, persisted.RootElement.GetProperty(property.Name)),
                    "REST 持久化字段不一致 " + property.Name);
            }

            var grants = await ApiAsync(page, "/api/v1/oauth/grants");
            var grant = Assert.Single(grants.GetProperty("items").EnumerateArray(), item => item.GetProperty("clientId").GetString() == clientId);
            Assert.Equal(Scope, Assert.Single(grant.GetProperty("scopes").EnumerateArray()).GetString());
            var grantId = grant.GetProperty("id").GetString()!;
            await ApiAsync(page, "/api/v1/oauth/grants/" + Uri.EscapeDataString(grantId), "DELETE", expectedStatus: 204);

            // 使用同一客户端的 HTTP 通道发真实请求，避免工具列表缓存掩盖撤销效果。
            using var revokedRequest = new StringContent(ListRequest, Encoding.UTF8, "application/json");
            using var revokedResponse = await http.PostAsync(endpoint, revokedRequest, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
        }
        finally
        {
            await ApiAsync(page, "/api/v1/oauth/applications/" + Uri.EscapeDataString(clientId), "DELETE", expectedStatus: 204);
        }
    }

    /// <summary>用真实登录 cookie 和同意页防伪表单取得授权码，再以 S256 的验证器交换令牌。</summary>
    private async Task<string> AuthorizeAsync(AdminSession session, HttpClient http, string clientId, string applicationName)
    {
        var verifier = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var state = Guid.NewGuid().ToString("N");
        using var query = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = Scope,
            ["resource"] = Host.BaseUrl + "/",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
        });
        var page = await session.Context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        // 回调只由浏览器本地接收，授权端点的 GET/POST 都访问真实宿主。
        await page.RouteAsync(RedirectUri + "?*", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 200,
            ContentType = "text/plain",
            Body = "OAuth callback received",
        }));
        var response = await page.GotoAsync(Host.Url("/connect/authorize?") + await query.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(response);
        Assert.True(response.Status == 200,
            "授权同意页 GET 失败，HTTP " + response.Status.ToString(CultureInfo.InvariantCulture)
            + (response.Status == 200 ? "" : " " + await response.TextAsync()));
        await ExpectVisibleAsync(page.GetByText(applicationName, new PageGetByTextOptions { Exact = true }));
        var allow = page.Locator("button[name='decision'][value='allow']");
        await ExpectVisibleAsync(allow);
        await ScreenshotAsync(page, "authorize.png");
        var accessibility = await page.RunAxe();
        Assert.DoesNotContain(accessibility.Violations, static violation => violation.Impact is "critical" or "serious");
        var consent = await page.RunAndWaitForResponseAsync(() => allow.ClickAsync(),
            result => result.Request.Method == "POST" && new Uri(result.Url).AbsolutePath == "/connect/authorize");
        Assert.True(consent.Status == 302,
            "授权同意页 POST 失败，HTTP " + consent.Status.ToString(CultureInfo.InvariantCulture)
            + (consent.Status == 302 ? "" : " " + await consent.TextAsync()));
        var location = await consent.HeaderValueAsync("location");
        Assert.NotNull(location);
        var callback = new Uri(location);
        Assert.Equal(RedirectUri, callback.GetLeftPart(UriPartial.Path));
        var parameters = HttpUtility.ParseQueryString(callback.Query);
        Assert.Null(parameters["error"]);
        Assert.Equal(state, parameters["state"]);
        var code = parameters["code"];
        Assert.False(string.IsNullOrWhiteSpace(code));

        using var tokenForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = verifier,
        });
        using var tokenResponse = await http.PostAsync(new Uri(Host.Url("/connect/token")), tokenForm, TestContext.Current.CancellationToken);
        var tokenBody = await tokenResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(tokenResponse.StatusCode == HttpStatusCode.OK,
            "授权码换令牌失败，HTTP " + ((int)tokenResponse.StatusCode).ToString(CultureInfo.InvariantCulture)
            + (tokenResponse.IsSuccessStatusCode ? "" : " " + tokenBody));
        using var token = JsonDocument.Parse(tokenBody);
        Assert.Equal("Bearer", token.RootElement.GetProperty("token_type").GetString(), ignoreCase: true);
        Assert.True(token.RootElement.GetProperty("expires_in").GetInt32() > 0);
        var accessToken = token.RootElement.GetProperty("access_token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(accessToken));
        await page.CloseAsync();
        return accessToken;
    }

    /// <summary>记录固定视口截图，输出到 Git 已忽略的 OAuth 视觉复核目录。</summary>
    private static async Task ScreenshotAsync(IPage page, string fileName)
    {
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "oauth");
        Directory.CreateDirectory(directory);
        await page.SetViewportSizeAsync(1440, 900);
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(directory, fileName), FullPage = false });
    }

    /// <summary>从后台页面携带 cookie 与 meta 防伪令牌调用 REST。</summary>
    private static async Task<JsonElement> ApiAsync(IPage page, string path, string method = "GET", object? body = null, int expectedStatus = 200)
    {
        var response = await page.EvaluateAsync<JsonElement>(
            """
            async ({ path, method, payload, expectedStatus }) => {
              const meta = document.querySelector("meta[name='np-csrf']");
              const response = await fetch(path, {
                method, credentials: 'same-origin', redirect: 'manual',
                headers: { 'Content-Type': 'application/json', Accept: 'application/json', [meta.dataset.header]: meta.content },
                body: payload === null ? undefined : payload,
              });
              return {
                status: response.status,
                body: response.status === expectedStatus && response.status !== 204 ? await response.json() : null,
              };
            }
            """, new { path, method, payload = body is null ? null : JsonSerializer.Serialize(body), expectedStatus });
        Assert.Equal(expectedStatus, response.GetProperty("status").GetInt32());
        return response.GetProperty("body");
    }

    /// <summary>验证官方客户端返回的结构化结果与文本 JSON 一致。</summary>
    private static JsonElement ReadResult(CallToolResult result)
    {
        Assert.False(result.IsError is true);
        Assert.NotNull(result.StructuredContent);
        var structured = result.StructuredContent.Value;
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        using var document = JsonDocument.Parse(text.Text);
        Assert.True(JsonElement.DeepEquals(structured, document.RootElement));
        return structured;
    }
}
