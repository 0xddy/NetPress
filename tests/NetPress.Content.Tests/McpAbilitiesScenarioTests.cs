using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Abilities;
using NetPress.Api.Abilities;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Localization;
using NetPress.Modules.Mcp;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>单站点综合覆盖 MCP 内核基座：能力/资源/模板/提示词扩展、钩子、草稿局部更新保正文、分页、协议错误码、OAuth 资源链、Origin 与限流。</summary>
public sealed class McpAbilitiesScenarioTests
{
    private const string McpPath = "/api/netpress.mcp/v1/mcp";
    private const string McpPrmPath = "/.well-known/oauth-protected-resource/api/netpress.mcp/v1/mcp";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MCP内核基座与能力资源提示词钩子及OAuth互操作综合场景()
    {
        var logCollector = new RecordingLoggerProvider();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:AllowInsecureOAuth"] = "true",
                ["Api:RateLimits:McpPermitLimit"] = "50",
                ["Mcp:AllowedOrigins:0"] = "https://inspector.example",
            })
            .Build();

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(McpPlugin), typeof(McpScenarioPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            configuration: config,
            hostServices: services => services.AddSingleton<ILoggerProvider>(logCollector));
        var users = await TestUsers.CreateAsync(site, Ct);
        var probe = site.Shell.Services.GetRequiredService<McpScenarioProbe>();

        // 1. 准备基础数据：分类、Author 富区块含 customCss 草稿与本人受密码保护已发布文章、Editor 草稿/私密文章/公开文章/受密码保护文章
        long richDraftId;
        int richDraftVersion;
        long authorProtectedId;
        long editorDraftId;
        long editorPrivateId;
        long publicPostId;
        long protectedPostId;
        await using (var seedScope = site.CreateScope())
        {
            var terms = seedScope.ServiceProvider.GetRequiredService<ITermStore>();
            var cat = (await terms.SaveAsync(new TermDraft("category") { Name = "工程笔记", Slug = "engineering" }, Ct)).Term!;
            var contents = seedScope.ServiceProvider.GetRequiredService<IContentStore>();

            var richBlock = new Block
            {
                Type = "core/paragraph",
                Attrs = Json("""{"text":"富文本段落","customCss":"color: red;"}"""),
            };
            var richSave = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "含样式富区块草稿",
                Excerpt = "原始摘要",
                Status = ContentStatus.Draft,
                AuthorId = users.Author.GetUserId(),
                Body = new BlockTree { Blocks = [richBlock] },
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [cat.Id] },
                AllowCustomCss = true,
            }, Ct);
            Assert.False(richSave.Vetoed);
            richDraftId = richSave.Content!.Id;
            richDraftVersion = richSave.Content.Version;

            var authorProtectedSave = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "作者加密已发布文章",
                Excerpt = "作者本人机密摘要",
                Status = ContentStatus.Published,
                Password = "author-secret",
                AuthorId = users.Author.GetUserId(),
                Body = BlockTree.FromText("作者机密正文"),
            }, Ct);
            authorProtectedId = authorProtectedSave.Content!.Id;

            var editorSave = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "编辑草稿",
                Status = ContentStatus.Draft,
                AuthorId = users.Editor.GetUserId(),
                Body = BlockTree.FromText("他人草稿正文"),
            }, Ct);
            editorDraftId = editorSave.Content!.Id;

            var editorPrivateSave = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "编辑私密文章",
                Excerpt = "仅私密可读摘要",
                Status = ContentStatus.Private,
                AuthorId = users.Editor.GetUserId(),
                Body = BlockTree.FromText("真正 Private 状态正文"),
            }, Ct);
            editorPrivateId = editorPrivateSave.Content!.Id;

            var publicSave = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "公开工程文章",
                Excerpt = "公开摘要",
                Status = ContentStatus.Published,
                AuthorId = users.Editor.GetUserId(),
                Body = BlockTree.FromText("公开正文内容"),
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [cat.Id] },
            }, Ct);
            publicPostId = publicSave.Content!.Id;

            var protectedSave = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "加密文章",
                Excerpt = "敏感摘要不可泄露",
                Status = ContentStatus.Published,
                Password = "secret-password",
                AuthorId = users.Editor.GetUserId(),
                Body = BlockTree.FromText("机密正文"),
            }, Ct);
            protectedPostId = protectedSave.Content!.Id;
        }

        // 2. REST /api/v1/abilities 契约：元数据增强、ExposeToMcp=false 仍对 REST 可见、字段级校验错误、钩子否决、invalid_output 服务端日志
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/abilities", cancellationToken: Ct)).StatusCode);
        var restList = await ApiClient.GetAsync(site, "/api/v1/abilities", users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, restList.StatusCode);
        var restItems = ApiClient.Json(restList).GetProperty("items").EnumerateArray().ToArray();
        var internalTool = Assert.Single(restItems, static item => item.GetProperty("name").GetString() == McpScenarioPlugin.RestOnlyToolName);
        Assert.False(internalTool.GetProperty("exposeToMcp").GetBoolean());
        Assert.Equal("demo", internalTool.GetProperty("category").GetString());
        var externalTool = Assert.Single(restItems, static item => item.GetProperty("name").GetString() == McpScenarioPlugin.ExternalToolName);
        Assert.True(externalTool.GetProperty("destructive").GetBoolean());
        Assert.True(externalTool.GetProperty("openWorld").GetBoolean());
        Assert.Equal("外部参数说明", externalTool.GetProperty("inputSchema").GetProperty("properties").GetProperty("target").GetProperty("description").GetString());

        // 字段级输入校验错误提示（缺少必填 title）
        var badInput = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { text = "缺少标题" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, badInput.StatusCode);
        var badDetail = ApiClient.Json(badInput).GetProperty("detail").GetString() ?? "";
        Assert.Contains("title", badDetail, StringComparison.OrdinalIgnoreCase);

        // AbilityHooks.Executing 否决返回 422 且恰好记录一次 Executed 钩子；观测钩子自身抛异常也不影响业务成功或二次派发
        probe.Executed.Clear();
        probe.VetoTarget = McpScenarioPlugin.RestOnlyToolName;
        var vetoedRest = await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{McpScenarioPlugin.RestOnlyToolName}/run", new { }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, vetoedRest.StatusCode);
        Assert.Contains("策略拦截", ApiClient.Json(vetoedRest).GetProperty("detail").GetString(), StringComparison.Ordinal);
        var vetoEvent = Assert.Single(probe.Executed, static e => e.Kind == AbilityInvocationKind.Tool && e.Target == McpScenarioPlugin.RestOnlyToolName);
        Assert.False(vetoEvent.Succeeded);
        Assert.Equal("rejected", vetoEvent.ErrorCode);
        probe.VetoTarget = null;

        probe.Executed.Clear();
        probe.ThrowInExecutedTarget = McpScenarioPlugin.RestOnlyToolName;
        var okDespiteHookErr = await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{McpScenarioPlugin.RestOnlyToolName}/run", new { }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, okDespiteHookErr.StatusCode);
        Assert.True(ApiClient.Json(okDespiteHookErr).GetProperty("ok").GetBoolean());
        Assert.Single(probe.Executed, static e => e.Kind == AbilityInvocationKind.Tool && e.Target == McpScenarioPlugin.RestOnlyToolName && e.Succeeded);
        probe.ThrowInExecutedTarget = null;

        // invalid_output 必须写服务端 Error 日志并返回 500
        logCollector.Clear();
        var badOutput = await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{McpScenarioPlugin.BrokenOutputToolName}/run", new { }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status500InternalServerError, badOutput.StatusCode);
        Assert.Contains(logCollector.Entries, static e => e.Level == LogLevel.Error && e.Message.Contains(McpScenarioPlugin.BrokenOutputToolName, StringComparison.Ordinal));

        // 3. 修复验证：core.post.update-draft 局部更新（省略 text）完整保留原富区块与 customCss；
        //    旧版本冲突返回 409 且不改正文/修订；传入 text 真正替换数据库正文并新增一条捕获替换前富文本的新修订
        var titleOnlyUpdate = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new
        {
            id = richDraftId,
            version = richDraftVersion,
            title = "只改标题保留样式",
        }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, titleOnlyUpdate.StatusCode);
        var updatedJson = ApiClient.Json(titleOnlyUpdate);
        var nextVersion = updatedJson.GetProperty("version").GetInt32();
        var preservedAttrs = Assert.Single(updatedJson.GetProperty("body").GetProperty("blocks").EnumerateArray()).GetProperty("attrs");
        Assert.Equal("color: red;", preservedAttrs.GetProperty("customCss").GetString());
        Assert.Equal("富文本段落", preservedAttrs.GetProperty("text").GetString());

        int revCountBeforeReplace;
        await using (var preRevScope = site.CreateScope())
        {
            revCountBeforeReplace = (await preRevScope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(richDraftId, includeAutosaves: false, Ct)).Count;
        }

        // 旧 version 冲突必须被拒绝，正文与修订数量均不变
        var staleConflict = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new
        {
            id = richDraftId,
            version = richDraftVersion,
            text = "冲突请求不得落库",
        }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, staleConflict.StatusCode);
        await using (var conflictCheckScope = site.CreateScope())
        {
            var store = conflictCheckScope.ServiceProvider.GetRequiredService<IContentStore>();
            var currentAfterConflict = (await store.GetAsync(richDraftId, Ct))!;
            Assert.Equal("color: red;", Assert.Single(currentAfterConflict.Body.Blocks).GetString("customCss"));
            Assert.Equal(revCountBeforeReplace, (await store.RevisionsAsync(richDraftId, includeAutosaves: false, Ct)).Count);
        }

        // 清空历史修订（模拟导入或修订裁剪后当前富正文尚未留痕），确保随后唯有 ReplaceWithRevision 能补记替换前的富正文修订
        await using (var clearRevScope = site.CreateScope())
        {
            var db = clearRevScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await db.ContentRevisions.Where(r => r.ContentId == richDraftId).ExecuteDeleteAsync(Ct);
            Assert.Empty(await clearRevScope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(richDraftId, includeAutosaves: false, Ct));
        }

        var bodyReplaceUpdate = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new
        {
            id = richDraftId,
            version = nextVersion,
            text = "全新的纯文本正文",
        }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bodyReplaceUpdate.StatusCode);
        await using (var revScope = site.CreateScope())
        {
            var store = revScope.ServiceProvider.GetRequiredService<IContentStore>();
            var latestContent = (await store.GetAsync(richDraftId, Ct))!;
            var latestBlock = Assert.Single(latestContent.Body.Blocks);
            Assert.Equal("全新的纯文本正文", latestBlock.GetString("text"));
            Assert.Null(latestBlock.GetString("customCss"));

            var revisions = (await store.RevisionsAsync(richDraftId, includeAutosaves: false, Ct))
                .OrderByDescending(static r => r.Id)
                .ToArray();
            // 必须恰好两条：最新一条为替换后的纯文本版本，前一条由 ReplaceWithRevision 补记替换前含 customCss 的富文本快照
            Assert.Equal(2, revisions.Length);
            Assert.Equal("全新的纯文本正文", Assert.Single(revisions[0].Body.Blocks).GetString("text"));
            Assert.Equal("只改标题保留样式", revisions[1].Title);
            var snapshotBlock = Assert.Single(revisions[1].Body.Blocks);
            Assert.Equal("富文本段落", snapshotBlock.GetString("text"));
            Assert.Equal("color: red;", snapshotBlock.GetString("customCss"));
        }

        // 4. 新核心工具权限闭环：含受密码保护文章摘要按 IContentAuthorizer 精准隐藏，以及真正 Private 状态文章跨作者隔离
        var authorDraftList = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.list/run", new { type = "post", status = "draft" }, users.Author, cancellationToken: Ct));
        var draftIds = authorDraftList.GetProperty("items").EnumerateArray().Select(static x => x.GetProperty("id").GetInt64()).ToArray();
        Assert.Contains(richDraftId, draftIds);
        Assert.DoesNotContain(editorDraftId, draftIds);

        var publicList = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.list/run", new { type = "post", status = "published", pageSize = 20 }, users.Author, cancellationToken: Ct));
        var publicItems = publicList.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(publicItems, item => item.GetProperty("id").GetInt64() == publicPostId && item.GetProperty("excerpt").GetString() == "公开摘要");
        var protectedSummary = Assert.Single(publicItems, item => item.GetProperty("id").GetInt64() == protectedPostId);
        Assert.True(protectedSummary.GetProperty("protected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, protectedSummary.GetProperty("excerpt").ValueKind);

        // P1-03 回归：本人已发布受保护文章使用仅 content:post:create 受限令牌不得泄露摘要；
        // Editor 使用仅 content:post:edit-others（无 edit-published）受限令牌亦不得泄露他人已发布受保护摘要
        var (_, authorAuthCookie, _) = await LoginWithCsrfAsync(site, "author", TestUsers.Password);
        var (authorCookies, _, authorCsrf) = await LoginWithCsrfAsync(site, "author", TestUsers.Password);
        var authorCreateOnlyPat = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new
        {
            name = "author-create-only",
            scopes = new[] { "content:post:create" },
        }, headers: ApiClient.Headers(("Cookie", authorCookies), ("X-CSRF-Token", authorCsrf)), cancellationToken: Ct)).GetProperty("secret").GetString()!;
        var authorLimitedList = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.list/run", new { type = "post", status = "published", pageSize = 20 },
            headers: ApiClient.Headers(("Authorization", "Bearer " + authorCreateOnlyPat)), cancellationToken: Ct));
        var ownProtectedByLimited = Assert.Single(authorLimitedList.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == authorProtectedId);
        Assert.Equal(JsonValueKind.Null, ownProtectedByLimited.GetProperty("excerpt").ValueKind);

        var (editorCookies, _, editorCsrf) = await LoginWithCsrfAsync(site, "editor", TestUsers.Password);
        var editorEditOthersOnlyPat = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new
        {
            name = "editor-edit-others-only",
            scopes = new[] { Capabilities.Content("post", Capabilities.EditOthers) },
        }, headers: ApiClient.Headers(("Cookie", editorCookies), ("X-CSRF-Token", editorCsrf)), cancellationToken: Ct)).GetProperty("secret").GetString()!;
        var editorLimitedList = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.list/run", new { type = "post", status = "published", pageSize = 20 },
            headers: ApiClient.Headers(("Authorization", "Bearer " + editorEditOthersOnlyPat)), cancellationToken: Ct));
        var otherProtectedByLimited = Assert.Single(editorLimitedList.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == authorProtectedId);
        Assert.Equal(JsonValueKind.Null, otherProtectedByLimited.GetProperty("excerpt").ValueKind);

        var filteredByTerm = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.list/run", new { type = "post", status = "published", taxonomy = "category", termSlug = "engineering" }, users.Author, cancellationToken: Ct));
        Assert.Equal(publicPostId, Assert.Single(filteredByTerm.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.get/run", new { type = "post", id = publicPostId }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.get/run", new { type = "post", id = editorDraftId }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.get/run", new { type = "post", id = editorPrivateId }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.get/run", new { type = "post", id = editorPrivateId }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.content.get/run", new { type = "post", id = protectedPostId }, users.Author, cancellationToken: Ct)).StatusCode);

        // 5. MCP OAuth 路径级 PRM（RFC 9728 §3.1）+ RFC 8707 完整 MCP URL 资源授权、刷新与访问闭环
        var unauthMcp = await site.SendAsync(new TestRequest(McpPath)
        {
            Method = "POST",
            ContentType = "application/json",
            Body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""",
            Headers = ApiClient.Headers(("Accept", "application/json, text/event-stream")),
        }, Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthMcp.StatusCode);
        Assert.Contains(McpPrmPath, unauthMcp.Headers.WWWAuthenticate.ToString(), StringComparison.Ordinal);

        var mcpPrmRes = await ApiClient.GetAsync(site, McpPrmPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, mcpPrmRes.StatusCode);
        var mcpPrm = ApiClient.Json(mcpPrmRes);
        var mcpResourceUri = mcpPrm.GetProperty("resource").GetString()!;
        Assert.EndsWith(McpPath, mcpResourceUri, StringComparison.Ordinal);
        var mcpScopes = mcpPrm.GetProperty("scopes_supported").EnumerateArray().Select(static x => x.GetString()!).ToArray();
        Assert.Contains("content:post:create", mcpScopes);
        Assert.Contains("content:post:edit", mcpScopes);
        Assert.Contains("site:settings", mcpScopes);
        Assert.DoesNotContain("offline_access", mcpScopes);
        Assert.DoesNotContain("site:plugins", mcpScopes);
        Assert.DoesNotContain("users:delete", mcpScopes);
        Assert.DoesNotContain("html:unfiltered", mcpScopes);

        var rootPrm = ApiClient.Json(await ApiClient.GetAsync(site, "/.well-known/oauth-protected-resource", cancellationToken: Ct));
        var rootResourceUri = rootPrm.GetProperty("resource").GetString()!;

        // 创建 Native 客户端 + Web 客户端，严格验证 RFC 8707 受众隔离、永久授权不跨资源复用、刷新收窄与越界 invalid_target
        var (adminCookies, _, adminCsrf) = await LoginWithCsrfAsync(site, "admin", TestUsers.Password);
        var adminCsrfHeaders = ApiClient.Headers(("Cookie", adminCookies), ("X-CSRF-Token", adminCsrf));
        var createAppRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "标准 MCP OAuth 客户端",
            redirectUris = new[] { "http://127.0.0.1/callback" },
            scopes = new[] { "content:post:create", "content:post:edit", "offline_access" },
        }, headers: adminCsrfHeaders, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, createAppRes.StatusCode);
        var clientId = ApiClient.Json(createAppRes).GetProperty("clientId").GetString()!;

        var createWebAppRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "Web 双资源客户端",
            redirectUris = new[] { "https://mcp-web.example/callback" },
            scopes = new[] { "content:post:create", "content:post:edit", "offline_access" },
        }, headers: adminCsrfHeaders, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, createWebAppRes.StatusCode);
        var webClientId = ApiClient.Json(createWebAppRes).GetProperty("clientId").GetString()!;

        // 非法 resource 被 OpenIddict 拒绝（invalid_target）
        var badResourceAuth = await site.SendAsync(new TestRequest(
            $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString("http://127.0.0.1:49152/callback")}&scope=content:post:edit&resource={Uri.EscapeDataString("https://evil.example/")}&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256")
        {
            Headers = ApiClient.Headers(("Cookie", authorAuthCookie)),
        }, Ct);
        Assert.Contains("invalid_target", badResourceAuth.Headers.Location.ToString() + badResourceAuth.Body, StringComparison.Ordinal);

        // 合法 MCP resource 完成完整 OAuth 授权 + 首次 AT 访问 MCP 200 / 访问 REST 401 + 刷新越界 resource 400 invalid_target + 刷新同资源 200
        var (mcpAt, mcpRt) = await CompleteOAuthFlowAsync(site, authorAuthCookie, clientId, "http://127.0.0.1:49152/callback", "content:post:create content:post:edit offline_access", [mcpResourceUri], [mcpResourceUri]);
        Assert.Equal(StatusCodes.Status200OK, (await SendMcpAsync(site, ApiClient.Headers(("Authorization", "Bearer " + mcpAt), ("Accept", "application/json, text/event-stream")), """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""")).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + mcpAt)), cancellationToken: Ct)).StatusCode);

        var outOfGrantRefresh = await ApiClient.FormAsync(site, "/connect/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = mcpRt,
            ["resource"] = rootResourceUri,
        }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, outOfGrantRefresh.StatusCode);
        Assert.Equal("invalid_target", ApiClient.Json(outOfGrantRefresh).GetProperty("error").GetString());

        var refreshRes = await ApiClient.FormAsync(site, "/connect/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = mcpRt,
            ["resource"] = mcpResourceUri,
        }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, refreshRes.StatusCode);
        var refreshedAt = ApiClient.Json(refreshRes).GetProperty("access_token").GetString()!;

        // P1-01 & P1-02 Web 授权复用与双资源收窄：
        // 1) Web 客户端先仅授权 REST 根资源 -> AT 可访 REST、访 MCP 401；
        // 2) 同客户端同 Scope 再请求 MCP 资源 -> 绝不静默复用 REST 永久授权，必须重新展示同意页；
        // 3) 授权双资源（REST + MCP）-> 换证收窄为 MCP -> AT 仅限 MCP；用轮换 RT 再收窄为 REST -> AT 仅限 REST。
        var (restOnlyAt, _) = await CompleteOAuthFlowAsync(site, authorAuthCookie, webClientId, "https://mcp-web.example/callback", "content:post:create content:post:edit offline_access", [rootResourceUri], [rootResourceUri]);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + restOnlyAt)), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await SendMcpAsync(site, ApiClient.Headers(("Authorization", "Bearer " + restOnlyAt), ("Accept", "application/json, text/event-stream")), """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""")).StatusCode);

        var crossResourceConsent = await site.SendAsync(new TestRequest(
            $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(webClientId)}&redirect_uri={Uri.EscapeDataString("https://mcp-web.example/callback")}&scope={Uri.EscapeDataString("content:post:create content:post:edit offline_access")}&resource={Uri.EscapeDataString(mcpResourceUri)}&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256")
        {
            Headers = ApiClient.Headers(("Cookie", authorAuthCookie)),
        }, Ct);
        Assert.Equal(StatusCodes.Status200OK, crossResourceConsent.StatusCode);

        var (narrowedMcpAt, dualRt) = await CompleteOAuthFlowAsync(site, authorAuthCookie, webClientId, "https://mcp-web.example/callback", "content:post:create content:post:edit offline_access", [rootResourceUri, mcpResourceUri], [mcpResourceUri]);
        Assert.Equal(StatusCodes.Status200OK, (await SendMcpAsync(site, ApiClient.Headers(("Authorization", "Bearer " + narrowedMcpAt), ("Accept", "application/json, text/event-stream")), """{"jsonrpc":"2.0","id":3,"method":"tools/list","params":{}}""")).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + narrowedMcpAt)), cancellationToken: Ct)).StatusCode);

        var narrowedRestRefresh = await ApiClient.FormAsync(site, "/connect/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = webClientId,
            ["refresh_token"] = dualRt,
            ["resource"] = rootResourceUri,
        }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, narrowedRestRefresh.StatusCode);
        var narrowedRestAt = ApiClient.Json(narrowedRestRefresh).GetProperty("access_token").GetString()!;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + narrowedRestAt)), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await SendMcpAsync(site, ApiClient.Headers(("Authorization", "Bearer " + narrowedRestAt), ("Accept", "application/json, text/event-stream")), """{"jsonrpc":"2.0","id":4,"method":"tools/list","params":{}}""")).StatusCode);

        // 6. MCP Streamable HTTP 协议全闭环：Cookie 403、Origin、分页、注解、未知工具 -32602 vs 业务 isError、Resources & Templates、Prompts、限流 429
        var cookieMcp = await site.SendAsync(new TestRequest(McpPath)
        {
            Method = "POST",
            ContentType = "application/json",
            Body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""",
            Headers = ApiClient.Headers(("Cookie", authorAuthCookie), ("Accept", "application/json, text/event-stream")),
        }, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, cookieMcp.StatusCode);

        var mcpAuthHeaders = ApiClient.Headers(("Authorization", "Bearer " + refreshedAt), ("Accept", "application/json, text/event-stream"));

        // Origin 校验：非法 Origin -> 403；配置白名单 Origin -> 200
        var badOrigin = await site.SendAsync(new TestRequest(McpPath)
        {
            Method = "POST",
            ContentType = "application/json",
            Body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""",
            Headers = ApiClient.Headers(("Authorization", "Bearer " + refreshedAt), ("Accept", "application/json, text/event-stream"), ("Origin", "https://evil.example")),
        }, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, badOrigin.StatusCode);

        var allowedOrigin = await site.SendAsync(new TestRequest(McpPath)
        {
            Method = "POST",
            ContentType = "application/json",
            Body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""",
            Headers = ApiClient.Headers(("Authorization", "Bearer " + refreshedAt), ("Accept", "application/json, text/event-stream"), ("Origin", "https://inspector.example")),
        }, Ct);
        Assert.Equal(StatusCodes.Status200OK, allowedOrigin.StatusCode);

        // tools/list 键集游标分页完整性、无重复、Ordinal 顺序、幂等性、跨类别游标拒绝与 ToolAnnotations
        var page1 = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":10,"method":"tools/list","params":{}}""")).Body);
        var page1Tools = page1.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(50, page1Tools.Length);
        var nextCursor = page1.GetProperty("result").GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(nextCursor));

        var page2 = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":11,"method":"tools/list","params":{"cursor":"{{{nextCursor}}}"}}""")).Body);
        var page2Tools = page2.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.NotEmpty(page2Tools);
        Assert.False(page2.GetProperty("result").TryGetProperty("nextCursor", out var p2Cursor) && p2Cursor.ValueKind == JsonValueKind.String);

        // 同一游标重复请求结果完全一致；Tools 游标传给 Resources / Prompts 必须返回 -32602
        var page2Again = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":110,"method":"tools/list","params":{"cursor":"{{{nextCursor}}}"}}""")).Body);
        Assert.Equal(
            page2Tools.Select(static t => t.GetProperty("name").GetString()!).ToArray(),
            page2Again.GetProperty("result").GetProperty("tools").EnumerateArray().Select(static t => t.GetProperty("name").GetString()!).ToArray());
        var crossKindResourceCursor = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":111,"method":"resources/list","params":{"cursor":"{{{nextCursor}}}"}}""")).Body);
        Assert.Equal(-32602, crossKindResourceCursor.GetProperty("error").GetProperty("code").GetInt32());
        var crossKindPromptCursor = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":112,"method":"prompts/list","params":{"cursor":"{{{nextCursor}}}"}}""")).Body);
        Assert.Equal(-32602, crossKindPromptCursor.GetProperty("error").GetProperty("code").GetInt32());

        var allListedTools = page1Tools.Concat(page2Tools).ToArray();
        var listedNames = allListedTools.Select(static t => t.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(listedNames.Length, listedNames.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(listedNames.Order(StringComparer.Ordinal).ToArray(), listedNames);
        var pagedToolNames = listedNames.Where(static n => n.StartsWith("scenario.page.tool-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(Enumerable.Range(1, 52).Select(static i => $"scenario.page.tool-{i:D2}").ToArray(), pagedToolNames);
        Assert.Contains("core.user.me", listedNames);
        Assert.Contains("core.content.list", listedNames);
        Assert.Contains("core.post.create-draft", listedNames);
        Assert.Contains(McpScenarioPlugin.ExternalToolName, listedNames);
        Assert.DoesNotContain("core.site.get", listedNames); // Author/OAuth 令牌无 site:settings
        Assert.DoesNotContain(McpScenarioPlugin.RestOnlyToolName, listedNames); // ExposeToMcp = false

        var updateDraftTool = Assert.Single(allListedTools, static t => t.GetProperty("name").GetString() == "core.post.update-draft");
        Assert.True(updateDraftTool.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        Assert.True(updateDraftTool.GetProperty("annotations").GetProperty("idempotentHint").GetBoolean());

        var mcpExtTool = Assert.Single(allListedTools, static t => t.GetProperty("name").GetString() == McpScenarioPlugin.ExternalToolName);
        var annotations = mcpExtTool.GetProperty("annotations");
        Assert.False(annotations.GetProperty("readOnlyHint").GetBoolean());
        Assert.True(annotations.GetProperty("destructiveHint").GetBoolean());
        Assert.True(annotations.GetProperty("openWorldHint").GetBoolean());

        // 英文语言环境下验证 Schema 注解本地化为英文，且属性名保持原样
        probe.ForceLocale = "en-US";
        try
        {
            var enTools = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":113,"method":"tools/list","params":{}}""")).Body)
                .GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
            var enCreateDraft = Assert.Single(enTools, static t => t.GetProperty("name").GetString() == "core.post.create-draft");
            Assert.Equal("Create a post draft", enCreateDraft.GetProperty("title").GetString());
            Assert.True(enCreateDraft.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("title", out _));
            Assert.True(enCreateDraft.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("text", out _));
        }
        finally
        {
            probe.ForceLocale = null;
        }

        // 非法分页游标 -> JSON-RPC -32602
        var badCursor = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":12,"method":"tools/list","params":{"cursor":"not-valid-base64!!!"}}""")).Body);
        Assert.Equal(-32602, badCursor.GetProperty("error").GetProperty("code").GetInt32());

        // 未知工具与未暴露工具 -> JSON-RPC -32602；已知工具文章不存在 -> isError=true
        var unknownTool = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"does.not.exist","arguments":{}}}""")).Body);
        Assert.Equal(-32602, unknownTool.GetProperty("error").GetProperty("code").GetInt32());

        var hiddenToolCall = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 14, method = "tools/call", @params = new { name = McpScenarioPlugin.RestOnlyToolName, arguments = new { } } }))).Body);
        Assert.Equal(-32602, hiddenToolCall.GetProperty("error").GetProperty("code").GetInt32());

        var missingPostCall = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"core.post.get","arguments":{"id":999999}}}""")).Body);
        Assert.False(missingPostCall.TryGetProperty("error", out _));
        Assert.True(missingPostCall.GetProperty("result").GetProperty("isError").GetBoolean());

        var meCall = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":16,"method":"tools/call","params":{"name":"core.user.me","arguments":{}}}""")).Body);
        var meStructured = meCall.GetProperty("result").GetProperty("structuredContent");
        Assert.Equal("author", meStructured.GetProperty("userName").GetString());
        Assert.Equal(["content:post:create", "content:post:edit"], meStructured.GetProperty("capabilities").EnumerateArray().Select(static x => x.GetString()).ToArray());

        // resources/list, resources/templates/list, resources/read（含二进制资源、URI 模板解编码、权限过滤与 -32002）
        var resourcesRes = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":20,"method":"resources/list","params":{}}""")).Body);
        var resourceUris = resourcesRes.GetProperty("result").GetProperty("resources").EnumerateArray().Select(static r => r.GetProperty("uri").GetString()!).ToArray();
        Assert.Contains("netpress://site/content-types", resourceUris);
        Assert.Contains(McpScenarioPlugin.BinaryResourceUri, resourceUris);
        Assert.DoesNotContain("netpress://site/info", resourceUris); // 无 site:settings
        Assert.DoesNotContain(McpScenarioPlugin.HiddenResourceUri, resourceUris); // ExposeToMcp = false

        var templatesRes = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":21,"method":"resources/templates/list","params":{}}""")).Body);
        var templateUris = templatesRes.GetProperty("result").GetProperty("resourceTemplates").EnumerateArray().Select(static r => r.GetProperty("uriTemplate").GetString()!).ToArray();
        Assert.Contains("netpress://content/{type}/{id}", templateUris);
        Assert.Contains("netpress://taxonomy/{taxonomy}/terms", templateUris);
        Assert.Contains(McpScenarioPlugin.ItemTemplateUri, templateUris);
        Assert.DoesNotContain(McpScenarioPlugin.HiddenTemplateUri, templateUris);

        var readContentRes = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":22,"method":"resources/read","params":{"uri":"netpress://content/post/{{{richDraftId}}}"}}""")).Body);
        var contentResourceText = Assert.Single(readContentRes.GetProperty("result").GetProperty("contents").EnumerateArray()).GetProperty("text").GetString()!;
        Assert.Contains("只改标题保留样式", contentResourceText, StringComparison.Ordinal);

        var readBinaryRes = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":23,"method":"resources/read","params":{"uri":"{{{McpScenarioPlugin.BinaryResourceUri}}}"}}""")).Body);
        var blobBase64 = Assert.Single(readBinaryRes.GetProperty("result").GetProperty("contents").EnumerateArray()).GetProperty("blob").GetString()!;
        Assert.Equal(McpScenarioPlugin.BinaryPayload, Convert.FromBase64String(blobBase64));

        var readDecodedTemplate = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":24,"method":"resources/read","params":{"uri":"myplugin://items/hello%20world"}}""")).Body);
        Assert.Equal("slug=hello world", Assert.Single(readDecodedTemplate.GetProperty("result").GetProperty("contents").EnumerateArray()).GetProperty("text").GetString());

        // 2025-11-25（及缺省无头）未知/隐藏资源与隐藏模板返回 -32002；2026-07-28 返回 -32602；Text/Data 同时返回触发 invalid_output (-32603)
        var readUnknownResource = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":25,"method":"resources/read","params":{"uri":"myplugin://unknown/none"}}""")).Body);
        Assert.Equal(-32002, readUnknownResource.GetProperty("error").GetProperty("code").GetInt32());

        var readHiddenResource = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":26,"method":"resources/read","params":{"uri":"{{{McpScenarioPlugin.HiddenResourceUri}}}"}}""")).Body);
        Assert.Equal(-32002, readHiddenResource.GetProperty("error").GetProperty("code").GetInt32());

        var readHiddenTemplate = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":261,"method":"resources/read","params":{"uri":"myplugin://secret/1"}}""")).Body);
        Assert.Equal(-32002, readHiddenTemplate.GetProperty("error").GetProperty("code").GetInt32());

        var mcp2026Headers = ApiClient.Headers(
            ("Authorization", "Bearer " + refreshedAt),
            ("Accept", "application/json, text/event-stream"),
            ("MCP-Protocol-Version", "2026-07-28"));
        var readUnknown2026 = ParseMcpJsonRpc((await SendMcpAsync(site, mcp2026Headers, """{"jsonrpc":"2.0","id":262,"method":"resources/read","params":{"uri":"myplugin://unknown/none"}}""")).Body);
        Assert.Equal(-32602, readUnknown2026.GetProperty("error").GetProperty("code").GetInt32());
        var readMissingContent2026 = ParseMcpJsonRpc((await SendMcpAsync(site, mcp2026Headers, """{"jsonrpc":"2.0","id":263,"method":"resources/read","params":{"uri":"netpress://content/post/999999"}}""")).Body);
        Assert.Equal(-32602, readMissingContent2026.GetProperty("error").GetProperty("code").GetInt32());

        var readDualPayloadResource = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, $$$"""{"jsonrpc":"2.0","id":264,"method":"resources/read","params":{"uri":"{{{McpScenarioPlugin.DualPayloadResourceUri}}}"}}""")).Body);
        Assert.Equal(-32603, readDualPayloadResource.GetProperty("error").GetProperty("code").GetInt32());

        // prompts/list & prompts/get（含草稿状态限制、非字符串参数拒绝、未知文章 -32602 与隐藏 Prompt 拒绝）
        var promptsRes = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":30,"method":"prompts/list","params":{}}""")).Body);
        var promptNames = promptsRes.GetProperty("result").GetProperty("prompts").EnumerateArray().Select(static p => p.GetProperty("name").GetString()!).ToArray();
        Assert.Contains("core.post.draft-review", promptNames);
        Assert.Contains(McpScenarioPlugin.CustomPromptName, promptNames);
        Assert.DoesNotContain(McpScenarioPlugin.HiddenPromptName, promptNames);

        var promptGet = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 31, method = "prompts/get", @params = new { name = "core.post.draft-review", arguments = new { id = richDraftId.ToString(CultureInfo.InvariantCulture), focus = "SEO" } } }))).Body);
        var promptMsg = Assert.Single(promptGet.GetProperty("result").GetProperty("messages").EnumerateArray());
        Assert.Equal("user", promptMsg.GetProperty("role").GetString());
        Assert.Contains("SEO", promptMsg.GetProperty("content").GetProperty("text").GetString(), StringComparison.Ordinal);

        var promptMissingArg = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":32,"method":"prompts/get","params":{"name":"core.post.draft-review","arguments":{}}}""")).Body);
        Assert.Equal(-32602, promptMissingArg.GetProperty("error").GetProperty("code").GetInt32());

        var promptNonStringArg = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 321, method = "prompts/get", @params = new { name = "core.post.draft-review", arguments = new { id = richDraftId } } }))).Body);
        Assert.Equal(-32602, promptNonStringArg.GetProperty("error").GetProperty("code").GetInt32());

        // 已发布文章：无 edit-published 权限时拒绝（-32600）；拥有编辑已发布权限时由草稿状态检查拒绝（-32602）
        var promptPublishedForbidden = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 322, method = "prompts/get", @params = new { name = "core.post.draft-review", arguments = new { id = authorProtectedId.ToString(CultureInfo.InvariantCulture) } } }))).Body);
        Assert.Equal(-32600, promptPublishedForbidden.GetProperty("error").GetProperty("code").GetInt32());

        var editorFullPat = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new
        {
            name = "editor-draft-review-check",
            scopes = new[] { Capabilities.Content("post", Capabilities.Edit), Capabilities.Content("post", Capabilities.EditPublished) },
        }, headers: ApiClient.Headers(("Cookie", editorCookies), ("X-CSRF-Token", editorCsrf)), cancellationToken: Ct)).GetProperty("secret").GetString()!;
        var editorMcpHeaders = ApiClient.Headers(("Authorization", "Bearer " + editorFullPat), ("Accept", "application/json, text/event-stream"));
        var promptPublishedPost = ParseMcpJsonRpc((await SendMcpAsync(site, editorMcpHeaders, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 325, method = "prompts/get", @params = new { name = "core.post.draft-review", arguments = new { id = publicPostId.ToString(CultureInfo.InvariantCulture) } } }))).Body);
        Assert.Equal(-32602, promptPublishedPost.GetProperty("error").GetProperty("code").GetInt32());

        var promptMissingPost = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":323,"method":"prompts/get","params":{"name":"core.post.draft-review","arguments":{"id":"999999"}}}""")).Body);
        Assert.Equal(-32602, promptMissingPost.GetProperty("error").GetProperty("code").GetInt32());

        var promptHidden = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 324, method = "prompts/get", @params = new { name = McpScenarioPlugin.HiddenPromptName, arguments = new { } } }))).Body);
        Assert.Equal(-32602, promptHidden.GetProperty("error").GetProperty("code").GetInt32());

        var promptUnknown = ParseMcpJsonRpc((await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":33,"method":"prompts/get","params":{"name":"no.such.prompt","arguments":{}}}""")).Body);
        Assert.Equal(-32602, promptUnknown.GetProperty("error").GetProperty("code").GetInt32());

        // 钩子观测验证：Tool、Resource、Prompt 均触发 Executed
        Assert.Contains(probe.Executed, static e => e.Kind == AbilityInvocationKind.Tool && e.Target == "core.user.me" && e.Succeeded);
        Assert.Contains(probe.Executed, static e => e.Kind == AbilityInvocationKind.Resource && e.Target == McpScenarioPlugin.BinaryResourceUri && e.Succeeded);
        Assert.Contains(probe.Executed, static e => e.Kind == AbilityInvocationKind.Prompt && e.Target == "core.post.draft-review" && e.Succeeded);

        // 限流验证（ShellRateLimiter netpress.mcp，配额 50，超限返 429 + Retry-After）
        TestResponse? throttled = null;
        for (var i = 0; i < 60; i++)
        {
            var r = await SendMcpAsync(site, mcpAuthHeaders, """{"jsonrpc":"2.0","id":99,"method":"tools/list","params":{}}""");
            if (r.StatusCode == StatusCodes.Status429TooManyRequests)
            {
                throttled = r;
                break;
            }
        }

        Assert.NotNull(throttled);
        Assert.False(string.IsNullOrWhiteSpace(throttled.Headers.RetryAfter.ToString()));
    }

    [Fact]
    public void 能力注册表构建期校验与冻结边界()
    {
        var registry = new AbilityRegistry();
        var emptySchema = Json("""{"type":"object"}""");

        // 外部 $ref 必须拒绝
        Assert.Throws<InvalidOperationException>(() => registry.Add(new AbilityDefinition
        {
            Name = "test.external-ref",
            Title = "外链",
            Description = "非法外链 schema",
            InputSchema = Json("""{"type":"object","$ref":"https://evil.example/schema.json"}"""),
            OutputSchema = emptySchema,
            Execute = static _ => ValueTask.FromResult(Json("{}")),
        }));

        // 非法 URI 模板必须拒绝
        foreach (var badTemplate in new[]
        {
            "not-a-uri/{id}",
            "netpress://static/no-var",
            "netpress://dup/{id}/{id}",
            "netpress://adjacent/{a}{b}",
            "netpress://unclosed/{id",
            "netpress://frag/{id}#section",
            "netpress://hyphen/{post-id}",
        })
        {
            Assert.Throws<ArgumentException>(() => registry.AddResourceTemplate(new AbilityResourceTemplateDefinition
            {
                UriTemplate = badTemplate,
                Name = "test.bad-template",
                Title = "坏模板",
                Description = "坏模板",
                Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = "ok" }),
            }));
        }

        // RFC 6570 点分隔变量名应正常编译且不触发正则平衡组错误；结构等价模板必须拒绝；非法百分号编码与控制字符必须不匹配
        registry.AddResourceTemplate(new AbilityResourceTemplateDefinition
        {
            UriTemplate = "test://items/{item.id}",
            Name = "test.dotted-template",
            Title = "点分变量模板",
            Description = "点分变量模板",
            Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = ctx.Parameters["item.id"] }),
        });
        Assert.Throws<InvalidOperationException>(() => registry.AddResourceTemplate(new AbilityResourceTemplateDefinition
        {
            UriTemplate = "test://items/{other_key}",
            Name = "test.equiv-template",
            Title = "结构等价模板",
            Description = "结构等价模板",
            Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = "dup" }),
        }));
        Assert.NotNull(registry.MatchResourceTemplate("test://items/hello%20world"));
        Assert.Null(registry.MatchResourceTemplate("test://items/bad%ZZ"));
        Assert.Null(registry.MatchResourceTemplate("test://items/bad%2"));
        Assert.Null(registry.MatchResourceTemplate("test://items/bad%00"));
        Assert.Null(registry.MatchResourceTemplate("test://items/bad\\slash"));
        Assert.Null(registry.MatchResourceTemplate("test://items/newline\n"));

        // 合法注册后重复登记应失败，冻结后不可再写
        registry.AddResource(new AbilityResourceDefinition
        {
            Uri = "test://one",
            Name = "test.one",
            Title = "资源一",
            Description = "资源一",
            Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = "ok" }),
        });
        Assert.Throws<InvalidOperationException>(() => registry.AddResource(new AbilityResourceDefinition
        {
            Uri = "test://one",
            Name = "test.one-dup",
            Title = "重复",
            Description = "重复",
            Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = "ok" }),
        }));

        registry.Freeze();
        Assert.Throws<InvalidOperationException>(() => registry.AddPrompt(new AbilityPromptDefinition
        {
            Name = "test.after-freeze",
            Title = "冻结后",
            Description = "冻结后",
            Render = static _ => ValueTask.FromResult(new AbilityPromptResult(null, [new AbilityPromptMessage(AbilityPromptRole.User, "hi")])),
        }));
    }

    private static Task<TestResponse> SendMcpAsync(TestSite site, IReadOnlyDictionary<string, string> headers, string jsonBody) =>
        site.SendAsync(new TestRequest(McpPath)
        {
            Method = "POST",
            ContentType = "application/json",
            Body = jsonBody,
            Headers = headers,
        }, Ct);

    private static JsonElement ParseMcpJsonRpc(string body)
    {
        var trimmed = body.Trim();
        string jsonPayload;
        if (trimmed.StartsWith('{'))
        {
            jsonPayload = trimmed;
        }
        else
        {
            var dataLines = trimmed.Split('\n')
                .Select(static l => l.TrimEnd('\r'))
                .Where(static l => l.StartsWith("data:", StringComparison.Ordinal))
                .Select(static l => l["data:".Length..].Trim())
                .Where(static l => l.StartsWith('{'))
                .ToArray();
            Assert.NotEmpty(dataLines);
            jsonPayload = dataLines[^1];
        }

        using var doc = JsonDocument.Parse(jsonPayload);
        return doc.RootElement.Clone();
    }

    private static async Task<(string Cookies, string AuthCookie, string CsrfToken)> LoginWithCsrfAsync(TestSite site, string userName, string password)
    {
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName, password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var auth = ApiClient.Cookie(login, "np_auth");
        var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, csrf.StatusCode);
        var csrfToken = ApiClient.Json(csrf).GetProperty("token").GetString()!;
        return (auth + "; " + ApiClient.Cookie(csrf, "np_csrf"), auth, csrfToken);
    }

    private static async Task<(string AccessToken, string RefreshToken)> CompleteOAuthFlowAsync(
        TestSite site,
        string authCookie,
        string clientId,
        string redirectUri,
        string scope,
        string[] authorizeResources,
        string[] tokenResources)
    {
        var verifier = "netpress-mcp-pkce-verifier-" + Guid.NewGuid().ToString("N");
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var resourceQuery = string.Join("&", authorizeResources.Select(static r => $"resource={Uri.EscapeDataString(r)}"));
        var authorizeUrl = $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}"
            + $"&scope={Uri.EscapeDataString(scope)}"
            + $"&{resourceQuery}"
            + $"&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";

        var consentPage = await site.SendAsync(new TestRequest(authorizeUrl)
        {
            Headers = ApiClient.Headers(("Cookie", authCookie)),
        }, Ct);
        Assert.Equal(StatusCodes.Status200OK, consentPage.StatusCode);
        var csrfMatch = Regex.Match(consentPage.Body, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(csrfMatch.Success);
        var consentCsrfCookie = ApiClient.Cookie(consentPage, "np_csrf");

        var approveBodyParts = new List<string>
        {
            "decision=allow",
            $"__RequestVerificationToken={Uri.EscapeDataString(csrfMatch.Groups[1].Value)}",
            "response_type=code",
            $"client_id={Uri.EscapeDataString(clientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            $"scope={Uri.EscapeDataString(scope)}",
            $"code_challenge={Uri.EscapeDataString(challenge)}",
            "code_challenge_method=S256",
        };
        approveBodyParts.AddRange(authorizeResources.Select(static r => $"resource={Uri.EscapeDataString(r)}"));
        var approve = await site.SendAsync(new TestRequest("/connect/authorize")
        {
            Method = "POST",
            ContentType = "application/x-www-form-urlencoded",
            Body = string.Join('&', approveBodyParts),
            Headers = ApiClient.Headers(("Cookie", $"{authCookie}; {consentCsrfCookie}")),
        }, Ct);
        Assert.Equal(StatusCodes.Status302Found, approve.StatusCode);
        var location = approve.Headers.Location.ToString();
        var codeMatch = Regex.Match(location, "[?&]code=([^&]+)");
        Assert.True(codeMatch.Success, $"授权回调缺少 code：{location}");
        var code = Uri.UnescapeDataString(codeMatch.Groups[1].Value);

        var tokenBodyParts = new List<string>
        {
            "grant_type=authorization_code",
            $"client_id={Uri.EscapeDataString(clientId)}",
            $"code={Uri.EscapeDataString(code)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            $"code_verifier={Uri.EscapeDataString(verifier)}",
        };
        tokenBodyParts.AddRange(tokenResources.Select(static r => $"resource={Uri.EscapeDataString(r)}"));
        var tokenRes = await site.SendAsync(new TestRequest("/connect/token")
        {
            Method = "POST",
            ContentType = "application/x-www-form-urlencoded",
            Body = string.Join('&', tokenBodyParts),
        }, Ct);
        Assert.Equal(StatusCodes.Status200OK, tokenRes.StatusCode);
        var tokenJson = ApiClient.Json(tokenRes);
        return (tokenJson.GetProperty("access_token").GetString()!, tokenJson.GetProperty("refresh_token").GetString()!);
    }

    private static JsonElement Json(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    internal sealed class McpScenarioProbe
    {
        public string? VetoTarget { get; set; }
        public string? ThrowInExecutedTarget { get; set; }
        public string? ForceLocale { get; set; }
        public List<AbilityExecutedArgs> Executed { get; } = [];
    }

    internal sealed class McpScenarioPlugin : Plugin
    {
        public const string RestOnlyToolName = "scenario.internal.only";
        public const string ExternalToolName = "scenario.external.action";
        public const string BrokenOutputToolName = "scenario.broken.output";
        public const string BinaryResourceUri = "myplugin://logo.bin";
        public const string DualPayloadResourceUri = "myplugin://dual-invalid.bin";
        public const string HiddenResourceUri = "myplugin://hidden.json";
        public const string ItemTemplateUri = "myplugin://items/{slug}";
        public const string HiddenTemplateUri = "myplugin://secret/{id}";
        public const string CustomPromptName = "scenario.custom.prompt";
        public const string HiddenPromptName = "scenario.hidden.prompt";
        public static readonly byte[] BinaryPayload = [0x89, 0x50, 0x4E, 0x47, 0x01, 0x02];

        private readonly McpScenarioProbe _probe = new();

        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddSingleton(_probe);
        }

        public override void Configure(IShellBuilder shell)
        {
            var emptyObj = Json("""{"type":"object","additionalProperties":false}""");
            var okOut = Json("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""");

            shell.Abilities.Add(new AbilityDefinition
            {
                Name = RestOnlyToolName,
                Title = "仅 REST 内部工具",
                Description = "只供 REST 调用，不暴露给 MCP",
                Category = "demo",
                ExposeToMcp = false,
                ReadOnly = true,
                Idempotent = true,
                InputSchema = emptyObj,
                OutputSchema = okOut,
                Execute = static _ => ValueTask.FromResult(Json("""{"ok":true}""")),
            });

            shell.Abilities.Add(new AbilityDefinition
            {
                Name = ExternalToolName,
                Title = "外部破坏性操作",
                Description = "测试 Destructive/OpenWorld 与 Schema 展示注解",
                Category = "demo",
                ReadOnly = false,
                Destructive = true,
                Idempotent = false,
                OpenWorld = true,
                RequiredCapabilities = [Capabilities.Content("post", Capabilities.Edit)],
                InputSchema = Json("""{"type":"object","properties":{"target":{"type":"string","description":"外部参数说明"}},"required":["target"],"additionalProperties":false}"""),
                OutputSchema = okOut,
                Execute = static _ => ValueTask.FromResult(Json("""{"ok":true}""")),
            });

            shell.Abilities.Add(new AbilityDefinition
            {
                Name = BrokenOutputToolName,
                Title = "坏输出工具",
                Description = "返回不符 OutputSchema 的数据以验证服务端错误日志",
                Category = "demo",
                InputSchema = emptyObj,
                OutputSchema = okOut,
                Execute = static _ => ValueTask.FromResult(Json("""{"wrong":123}""")),
            });

            // 批量注册 52 个分页工具以验证 tools/list 游标分页
            for (var i = 1; i <= 52; i++)
            {
                var idx = i;
                shell.Abilities.Add(new AbilityDefinition
                {
                    Name = $"scenario.page.tool-{idx:D2}",
                    Title = $"分页工具 {idx:D2}",
                    Description = "用于验证游标分页",
                    Category = "paging",
                    ReadOnly = true,
                    Destructive = false,
                    Idempotent = true,
                    InputSchema = emptyObj,
                    OutputSchema = okOut,
                    Execute = static _ => ValueTask.FromResult(Json("""{"ok":true}""")),
                });
            }

            shell.Abilities.AddResource(new AbilityResourceDefinition
            {
                Uri = BinaryResourceUri,
                Name = "scenario.binary-logo",
                Title = "二进制资源",
                Description = "验证 BlobResourceContents",
                MimeType = "application/octet-stream",
                Category = "demo",
                Read = static ctx => ValueTask.FromResult(new AbilityResourceContent
                {
                    Uri = ctx.Uri,
                    MimeType = "application/octet-stream",
                    Data = BinaryPayload,
                }),
            });

            shell.Abilities.AddResource(new AbilityResourceDefinition
            {
                Uri = DualPayloadResourceUri,
                Name = "scenario.dual-payload",
                Title = "非法双载荷资源",
                Description = "同时返回 Text 与 Data 以验证互斥校验",
                MimeType = "application/octet-stream",
                Read = static ctx => ValueTask.FromResult(new AbilityResourceContent
                {
                    Uri = ctx.Uri,
                    MimeType = "application/octet-stream",
                    Text = "conflict",
                    Data = BinaryPayload,
                }),
            });

            shell.Abilities.AddResource(new AbilityResourceDefinition
            {
                Uri = HiddenResourceUri,
                Name = "scenario.hidden-resource",
                Title = "隐藏资源",
                Description = "不暴露给 MCP",
                ExposeToMcp = false,
                Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = "{}" }),
            });

            shell.Abilities.AddResourceTemplate(new AbilityResourceTemplateDefinition
            {
                UriTemplate = ItemTemplateUri,
                Name = "scenario.item-template",
                Title = "自定义条目模板",
                Description = "验证模板参数提取与 URL 解码",
                MimeType = "text/plain",
                Category = "demo",
                Read = static ctx => ValueTask.FromResult(new AbilityResourceContent
                {
                    Uri = ctx.Uri,
                    MimeType = "text/plain",
                    Text = "slug=" + ctx.Parameters["slug"],
                }),
            });

            shell.Abilities.AddResourceTemplate(new AbilityResourceTemplateDefinition
            {
                UriTemplate = HiddenTemplateUri,
                Name = "scenario.hidden-template",
                Title = "隐藏模板",
                Description = "不暴露给 MCP",
                ExposeToMcp = false,
                Read = static ctx => ValueTask.FromResult(new AbilityResourceContent { Uri = ctx.Uri, Text = "{}" }),
            });

            shell.Abilities.AddPrompt(new AbilityPromptDefinition
            {
                Name = CustomPromptName,
                Title = "自定义提示词",
                Description = "验证插件注册 Prompt",
                Category = "demo",
                Render = static _ => ValueTask.FromResult(new AbilityPromptResult("ok", [new AbilityPromptMessage(AbilityPromptRole.User, "hello")])),
            });

            shell.Abilities.AddPrompt(new AbilityPromptDefinition
            {
                Name = HiddenPromptName,
                Title = "隐藏提示词",
                Description = "不暴露给 MCP",
                ExposeToMcp = false,
                Render = static _ => ValueTask.FromResult(new AbilityPromptResult("hidden", [new AbilityPromptMessage(AbilityPromptRole.User, "secret")])),
            });

            shell.Hooks.Filter(LocalizationHooks.Locale, (current, _) =>
                string.IsNullOrEmpty(_probe.ForceLocale) ? current : _probe.ForceLocale, id: "scenario-locale");

            shell.Hooks.On(AbilityHooks.Executing, static (args, ctx) =>
            {
                var probe = ctx.Services.GetRequiredService<McpScenarioProbe>();
                if (string.Equals(probe.VetoTarget, args.Target, StringComparison.Ordinal))
                {
                    args.Veto("策略拦截");
                }

                return ValueTask.CompletedTask;
            }, id: "scenario-veto");

            shell.Hooks.On(AbilityHooks.Executed, static (args, ctx) =>
            {
                var probe = ctx.Services.GetRequiredService<McpScenarioProbe>();
                probe.Executed.Add(args);
                if (string.Equals(probe.ThrowInExecutedTarget, args.Target, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("观测钩子模拟失败");
                }

                return ValueTask.CompletedTask;
            }, id: "scenario-observe");
        }
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        private readonly Lock _gate = new();
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_gate)
                {
                    return [.. _entries];
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(RecordingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._gate)
                {
                    owner._entries.Add((logLevel, formatter(state, exception)));
                }
            }
        }
    }
}
