using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace NetPress.E2E.Tests;

/// <summary>真宿主上的 MCP 场景，覆盖 PAT 认证、能力发现、草稿持久化、版本更新与吊销。</summary>
/// <param name="host">临时站点与浏览器夹具。</param>
public sealed class McpFlowTests(HostFixture host) : E2EFlow(host)
{
    private const string McpPath = "/api/netpress.mcp/v1/mcp";
    private const string ProtocolVersion = "2025-11-25";
    private const string ListRequest = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";

    /// <summary>在一个登录会话中签发限定 PAT，经官方无状态 HTTP 客户端完成草稿工作流。</summary>
    [Fact]
    public async Task MCP限定令牌发现并创建草稿_编辑令牌读取更新_无效调用与吊销被拒绝()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var cancellationToken = TestContext.Current.CancellationToken;
        var endpoint = new Uri(Host.Url(McpPath));
        var tokenIds = new List<long>();

        using var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false };
        using var createHttp = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        createHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        createHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        createHttp.DefaultRequestHeaders.Add("MCP-Protocol-Version", ProtocolVersion);

        // 匿名与带有效登录 cookie 的请求都要经过真实端点的认证授权。
        using (var request = new StringContent(ListRequest, Encoding.UTF8, "application/json"))
        using (var response = await createHttp.PostAsync(endpoint, request, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var cookieStatus = await page.EvaluateAsync<int>(
            """
            async ([path, body, version]) => {
              const meta = document.querySelector("meta[name='np-csrf']");
              const response = await fetch(path, {
                method: 'POST', credentials: 'same-origin', redirect: 'manual',
                headers: {
                  'Content-Type': 'application/json', Accept: 'application/json, text/event-stream',
                  'MCP-Protocol-Version': version, [meta.dataset.header]: meta.content,
                },
                body,
              });
              return response.status;
            }
            """, new[] { McpPath, ListRequest, ProtocolVersion });
        Assert.Equal(403, cookieStatus);
        var me = await ApiAsync(page, "/api/v1/me");
        var authorId = me.GetProperty("id").GetInt64();

        try
        {
            var createSecret = await CreateTokenAsync(page, "content:post:create", tokenIds);
            var createTokenId = tokenIds[0];
            createHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", createSecret);
            await using var createTransport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
            }, createHttp);
            await using var creator = await McpClient.CreateAsync(createTransport,
                new McpClientOptions { ProtocolVersion = ProtocolVersion }, cancellationToken: cancellationToken);
            Assert.Null(creator.SessionId);

            var createTools = await creator.ListToolsAsync(cancellationToken: cancellationToken);
            Assert.Equal(new[] { "core.post.create-draft", "core.site.get" },
                createTools.Select(static tool => tool.Name).Order(StringComparer.Ordinal));
            var site = ReadResult(await creator.CallToolAsync("core.site.get", new Dictionary<string, object?>(), cancellationToken: cancellationToken));
            Assert.Equal("E2E", site.GetProperty("name").GetString());
            Assert.Equal(Host.BaseUrl, site.GetProperty("url").GetString()?.TrimEnd('/'));

            var title = "MCP E2E " + Guid.NewGuid().ToString("N");
            const string Text = "官方 MCP 客户端创建的草稿正文。";
            var created = ReadResult(await creator.CallToolAsync("core.post.create-draft", new Dictionary<string, object?>
            {
                ["title"] = title,
                ["text"] = Text,
            }, cancellationToken: cancellationToken));
            var postId = created.GetProperty("id").GetInt64();
            var version = created.GetProperty("version").GetInt32();
            Assert.True(postId > 0);
            Assert.True(version >= 0);
            Assert.Equal(title, created.GetProperty("title").GetString());
            Assert.Equal("draft", created.GetProperty("status").GetString());
            Assert.Equal(authorId, created.GetProperty("authorId").GetInt64());
            var paragraph = Assert.Single(created.GetProperty("body").GetProperty("blocks").EnumerateArray());
            Assert.Equal("core/paragraph", paragraph.GetProperty("type").GetString());
            Assert.Equal(Text, paragraph.GetProperty("attrs").GetProperty("text").GetString());
            await AssertPersistedAsync(page, postId, created);

            var deniedRead = await creator.CallToolAsync("core.post.get", new Dictionary<string, object?>
            {
                ["id"] = postId,
            }, cancellationToken: cancellationToken);
            Assert.True(deniedRead.IsError);
            var deniedUpdate = await creator.CallToolAsync("core.post.update-draft", new Dictionary<string, object?>
            {
                ["id"] = postId,
                ["version"] = version,
                ["title"] = "越权修改",
            }, cancellationToken: cancellationToken);
            Assert.True(deniedUpdate.IsError);
            await AssertPersistedAsync(page, postId, created);

            // 缺少必填标题时拒绝调用，REST 计数验证没有创建任何内容。
            var beforeInvalid = await ApiAsync(page, "/api/v1/content/post/counts");
            var invalid = await creator.CallToolAsync("core.post.create-draft", new Dictionary<string, object?>
            {
                ["text"] = "缺少标题的请求",
            }, cancellationToken: cancellationToken);
            Assert.True(invalid.IsError);
            Assert.Contains(invalid.Content, static content => content is TextContentBlock { Text.Length: > 0 });
            var afterInvalid = await ApiAsync(page, "/api/v1/content/post/counts");
            Assert.True(JsonElement.DeepEquals(beforeInvalid, afterInvalid));

            var unknown = await creator.CallToolAsync("core.post.unknown", new Dictionary<string, object?>(), cancellationToken: cancellationToken);
            Assert.True(unknown.IsError);

            var editSecret = await CreateTokenAsync(page, "content:post:edit", tokenIds);
            using var editHttp = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
            editHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", editSecret);
            await using var editTransport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
            }, editHttp);
            // 同时覆盖客户端缺省协商和前面的 2025-11-25 协议。
            await using var editor = await McpClient.CreateAsync(editTransport, cancellationToken: cancellationToken);
            Assert.Null(editor.SessionId);
            var editTools = await editor.ListToolsAsync(cancellationToken: cancellationToken);
            Assert.Equal(new[] { "core.post.get", "core.post.update-draft", "core.site.get" },
                editTools.Select(static tool => tool.Name).Order(StringComparer.Ordinal));
            var read = ReadResult(await editor.CallToolAsync("core.post.get", new Dictionary<string, object?>
            {
                ["id"] = postId,
            }, cancellationToken: cancellationToken));
            Assert.True(JsonElement.DeepEquals(created, read));

            var updated = ReadResult(await editor.CallToolAsync("core.post.update-draft", new Dictionary<string, object?>
            {
                ["id"] = postId,
                ["version"] = read.GetProperty("version").GetInt32(),
                ["title"] = title + " 已修改",
                ["text"] = "编辑令牌更新后的正文。",
            }, cancellationToken: cancellationToken));
            Assert.Equal(postId, updated.GetProperty("id").GetInt64());
            Assert.Equal(version + 1, updated.GetProperty("version").GetInt32());
            Assert.Equal(title + " 已修改", updated.GetProperty("title").GetString());
            Assert.Equal("draft", updated.GetProperty("status").GetString());
            Assert.Equal(authorId, updated.GetProperty("authorId").GetInt64());
            Assert.Equal("编辑令牌更新后的正文。", Assert.Single(updated.GetProperty("body").GetProperty("blocks").EnumerateArray())
                .GetProperty("attrs").GetProperty("text").GetString());
            await AssertPersistedAsync(page, postId, updated);

            // 同一客户端底层的 HttpClient 直接发 list，保证吊销验证真正到达宿主。
            using (var request = new StringContent(ListRequest, Encoding.UTF8, "application/json"))
            using (var response = await createHttp.PostAsync(endpoint, request, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.False(response.Headers.Contains("Mcp-Session-Id"));
            }

            await ApiAsync(page, "/api/v1/me/tokens/" + createTokenId.ToString(CultureInfo.InvariantCulture), "DELETE", expectedStatus: 204);
            tokenIds.Remove(createTokenId);
            using (var request = new StringContent(ListRequest, Encoding.UTF8, "application/json"))
            using (var response = await createHttp.PostAsync(endpoint, request, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
        }
        finally
        {
            foreach (var id in tokenIds)
            {
                await ApiAsync(page, "/api/v1/me/tokens/" + id.ToString(CultureInfo.InvariantCulture), "DELETE", expectedStatus: 204);
            }
        }
    }

    /// <summary>从后台页面携带 cookie 与 meta 防伪令牌调用 REST，断言只包含 HTTP 状态。</summary>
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

    /// <summary>通过正常个人令牌入口签发 PAT，先登记清理 ID，再取仅在内存使用的明文。</summary>
    private static async Task<string> CreateTokenAsync(IPage page, string scope, List<long> tokenIds)
    {
        var created = await ApiAsync(page, "/api/v1/me/tokens", "POST", new
        {
            name = "MCP E2E " + Guid.NewGuid().ToString("N"),
            scopes = new[] { scope },
            expiresAt = TimeProvider.System.GetUtcNow().AddHours(1),
        }, expectedStatus: 201);
        tokenIds.Add(created.GetProperty("token").GetProperty("id").GetInt64());
        return created.GetProperty("secret").GetString()!;
    }

    /// <summary>验证成功结果同时包含一致的文本 JSON 与结构化对象。</summary>
    private static JsonElement ReadResult(CallToolResult result)
    {
        Assert.False(result.IsError is true);
        Assert.NotNull(result.StructuredContent);
        var structured = result.StructuredContent.Value;
        Assert.Equal(JsonValueKind.Object, structured.ValueKind);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        using var document = JsonDocument.Parse(text.Text);
        Assert.True(JsonElement.DeepEquals(structured, document.RootElement));
        return structured;
    }

    /// <summary>独立从普通内容 REST 接口读取草稿，逐项验证 MCP 返回的持久化字段。</summary>
    private static async Task AssertPersistedAsync(IPage page, long id, JsonElement expected)
    {
        using var document = JsonDocument.Parse(await FetchContentAsync(page, id));
        foreach (var property in expected.EnumerateObject())
        {
            Assert.True(JsonElement.DeepEquals(property.Value, document.RootElement.GetProperty(property.Name)), "REST 持久化字段不一致 " + property.Name);
        }
    }
}
