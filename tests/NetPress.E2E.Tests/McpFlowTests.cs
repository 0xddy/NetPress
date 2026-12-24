using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace NetPress.E2E.Tests;

/// <summary>真实 Kestrel 宿主下的 MCP Streamable HTTP 端到端流程：官方 McpClient 握手、工具/资源/提示词、安全边界与令牌即时吊销。</summary>
/// <param name="host">夹具。</param>
public sealed class McpFlowTests(HostFixture host) : E2EFlow(host)
{
    private const string McpPath = "/api/netpress.mcp/v1/mcp";
    private const string McpPrmPath = "/.well-known/oauth-protected-resource/api/netpress.mcp/v1/mcp";

    [Fact]
    public async Task 官方McpClient握手_工具资源提示词闭环_安全拒绝与吊销即时生效()
    {
        Ready();
        var ct = TestContext.Current.CancellationToken;
        await using var session = await SignInAsync();
        var page = session.Page;
        var endpoint = new Uri(Host.Url(McpPath));

        // 1. 匿名返回 401 且带 MCP 路径级 resource_metadata；Cookie 返回 403
        using var anonHttp = new HttpClient();
        anonHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        anonHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using (var anonReq = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"))
        using (var anonRes = await anonHttp.PostAsync(endpoint, anonReq, ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);
            Assert.Contains(McpPrmPath, anonRes.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }

        using (var prmRes = await anonHttp.GetAsync(Host.Url(McpPrmPath), ct))
        {
            Assert.Equal(HttpStatusCode.OK, prmRes.StatusCode);
            using var prmDoc = JsonDocument.Parse(await prmRes.Content.ReadAsStringAsync(ct));
            Assert.Equal(endpoint.ToString(), prmDoc.RootElement.GetProperty("resource").GetString());
        }

        var cookieStatus = await page.EvaluateAsync<int>(
            """
            async (path) => {
              const csrfRes = await fetch('/api/v1/account/csrf', { credentials: 'same-origin' });
              const csrf = await csrfRes.json();
              const res = await fetch(path, {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                  'Content-Type': 'application/json',
                  Accept: 'application/json, text/event-stream',
                  [csrf.headerName]: csrf.token,
                },
                body: JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list', params: {} }),
              });
              return res.status;
            }
            """,
            McpPath);
        Assert.Equal(403, cookieStatus);

        // 2. 创建限定范围个人访问令牌并用官方 McpClient 跑通完整 Tools / Resources / Prompts 闭环
        var createdToken = await page.EvaluateAsync<JsonElement>(
            """
            async () => {
              const csrfRes = await fetch('/api/v1/account/csrf', { credentials: 'same-origin' });
              const csrf = await csrfRes.json();
              const res = await fetch('/api/v1/me/tokens', {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', [csrf.headerName]: csrf.token },
                body: JSON.stringify({ name: 'mcp-e2e', scopes: ['content:post:create', 'content:post:edit'] }),
              });
              if (res.status !== 201) throw new Error('创建令牌失败 ' + res.status);
              return res.json();
            }
            """);
        var secret = createdToken.GetProperty("secret").GetString()!;
        var tokenId = createdToken.GetProperty("token").GetProperty("id").GetInt64();

        try
        {
            // 非法 Origin 返回 403
            using (var originHttp = new HttpClient())
            {
                originHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                originHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                originHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                originHttp.DefaultRequestHeaders.Add("Origin", "https://evil.example");
                using var req = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json");
                using var res = await originHttp.PostAsync(endpoint, req, ct);
                Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            }

            using var authedHttp = new HttpClient();
            authedHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            await using var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
            }, authedHttp);
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
            Assert.False(string.IsNullOrWhiteSpace(client.ServerInstructions));

            var tools = await client.ListToolsAsync(cancellationToken: ct);
            var toolNames = tools.Select(static t => t.Name).ToArray();
            Assert.Contains("core.post.create-draft", toolNames);
            Assert.Contains("core.content.list", toolNames);
            Assert.DoesNotContain("core.site.get", toolNames);
            var updateDraftTool = Assert.Single(tools, static t => t.Name == "core.post.update-draft");
            Assert.True(updateDraftTool.ProtocolTool.Annotations?.DestructiveHint);
            Assert.True(updateDraftTool.ProtocolTool.Annotations?.IdempotentHint);

            var draftTitle = "MCP E2E " + Guid.NewGuid().ToString("N");
            var created = await client.CallToolAsync("core.post.create-draft", new Dictionary<string, object?>
            {
                ["title"] = draftTitle,
                ["text"] = "官方 McpClient E2E 正文",
            }, cancellationToken: ct);
            Assert.False(created.IsError == true);
            var postId = created.StructuredContent!.Value.GetProperty("id").GetInt64();
            var version = created.StructuredContent.Value.GetProperty("version").GetInt32();

            var updated = await client.CallToolAsync("core.post.update-draft", new Dictionary<string, object?>
            {
                ["id"] = postId,
                ["version"] = version,
                ["title"] = draftTitle + "（已改标题）",
            }, cancellationToken: ct);
            Assert.False(updated.IsError == true);
            Assert.Equal(draftTitle + "（已改标题）", updated.StructuredContent!.Value.GetProperty("title").GetString());

            var listed = await client.CallToolAsync("core.content.list", new Dictionary<string, object?>
            {
                ["type"] = "post",
                ["status"] = "draft",
                ["search"] = draftTitle,
            }, cancellationToken: ct);
            Assert.False(listed.IsError == true);
            Assert.Contains(listed.StructuredContent!.Value.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == postId);

            var readRes = await client.ReadResourceAsync($"netpress://content/post/{postId}", cancellationToken: ct);
            var textRes = Assert.IsType<TextResourceContents>(Assert.Single(readRes.Contents));
            Assert.Contains("官方 McpClient E2E 正文", textRes.Text, StringComparison.Ordinal);

            var promptRes = await client.GetPromptAsync("core.post.draft-review", new Dictionary<string, object?>
            {
                ["id"] = postId.ToString(CultureInfo.InvariantCulture),
            }, cancellationToken: ct);
            Assert.NotEmpty(promptRes.Messages);

            // 吊销令牌后立刻 401
            await page.EvaluateAsync(
                """
                async (id) => {
                  const csrfRes = await fetch('/api/v1/account/csrf', { credentials: 'same-origin' });
                  const csrf = await csrfRes.json();
                  const res = await fetch('/api/v1/me/tokens/' + id, {
                    method: 'DELETE',
                    credentials: 'same-origin',
                    headers: { [csrf.headerName]: csrf.token },
                  });
                  if (res.status !== 204) throw new Error('吊销失败 ' + res.status);
                }
                """,
                tokenId);
            tokenId = 0;

            using var revokedReq = new StringContent("""{"jsonrpc":"2.0","id":9,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json");
            authedHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            authedHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using var revokedRes = await authedHttp.PostAsync(endpoint, revokedReq, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
        }
        finally
        {
            if (tokenId > 0)
            {
                await page.EvaluateAsync(
                    """
                    async (id) => {
                      const csrfRes = await fetch('/api/v1/account/csrf', { credentials: 'same-origin' });
                      const csrf = await csrfRes.json();
                      await fetch('/api/v1/me/tokens/' + id, {
                        method: 'DELETE',
                        credentials: 'same-origin',
                        headers: { [csrf.headerName]: csrf.token },
                      });
                    }
                    """,
                    tokenId);
            }
        }
    }
}
