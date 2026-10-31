using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Abilities;
using NetPress.Api.Abilities;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个真实站点覆盖操作发现、草稿工作流、插件校验和请求身份，另验注册表生命周期。</summary>
public sealed class AbilityApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 站点操作的发现草稿工作流插件校验与身份边界()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AbilityScenarioPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var empty = Json("{}");
        var pluginId = TypePluginSource.Describe(typeof(AbilityScenarioPlugin)).Id;

        // 匿名不能发现或调用，订阅者只看得到无需内容权限的站点操作。
        foreach (var path in new[] { "/api/v1/abilities", "/api/v1/abilities/core.site.get" })
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).StatusCode);
        }

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.site.get/run", empty, cancellationToken: Ct)).StatusCode);
        var subscriberList = await ApiClient.GetAsync(site, "/api/v1/abilities", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, subscriberList.StatusCode);
        Assert.Equal("core.site.get", Assert.Single(ApiClient.Json(subscriberList).GetProperty("items").EnumerateArray()).GetProperty("name").GetString());
        AssertProblem(await ApiClient.GetAsync(site, "/api/v1/abilities/core.post.create-draft", users.Subscriber, cancellationToken: Ct), StatusCodes.Status404NotFound, "not_found");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "越权" }, users.Subscriber, cancellationToken: Ct), StatusCodes.Status403Forbidden, "forbidden");
        AssertProblem(await ApiClient.GetAsync(site, "/api/v1/abilities/missing", users.Author, cancellationToken: Ct), StatusCodes.Status404NotFound, "not_found");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/missing/run", empty, users.Author, cancellationToken: Ct), StatusCodes.Status404NotFound, "not_found");

        var discovery = await ApiClient.GetAsync(site, "/api/v1/abilities", users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, discovery.StatusCode);
        var definitions = ApiClient.Json(discovery).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "core.site.get", "core.post.create-draft", "core.post.get", "core.post.update-draft", AbilityScenarioPlugin.CheckName, AbilityScenarioPlugin.InvalidOutputName }.Order(StringComparer.Ordinal),
            definitions.Select(static item => item.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        foreach (var definition in definitions)
        {
            Assert.Equal(new[] { "name", "title", "description", "inputSchema", "outputSchema", "requiredCapabilities", "readOnly", "idempotent", "pluginId" }.Order(StringComparer.Ordinal),
                definition.EnumerateObject().Select(static property => property.Name).Order(StringComparer.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(definition.GetProperty("title").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(definition.GetProperty("description").GetString()));
            Assert.Equal("object", definition.GetProperty("inputSchema").GetProperty("type").GetString());
            Assert.Equal("object", definition.GetProperty("outputSchema").GetProperty("type").GetString());
        }

        var pluginDefinition = await ApiClient.GetAsync(site, $"/api/v1/abilities/{AbilityScenarioPlugin.CheckName}", users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, pluginDefinition.StatusCode);
        var pluginMetadata = ApiClient.Json(pluginDefinition);
        Assert.Equal(pluginId, pluginMetadata.GetProperty("pluginId").GetString());
        Assert.StartsWith(pluginId + ".", pluginMetadata.GetProperty("name").GetString(), StringComparison.Ordinal);
        Assert.Equal(new[] { "content:post:create", "content:post:edit" }, pluginMetadata.GetProperty("requiredCapabilities").EnumerateArray().Select(static item => item.GetString()));
        Assert.False(pluginMetadata.TryGetProperty("execute", out _));
        var siteDefinition = definitions.Single(static item => item.GetProperty("name").GetString() == "core.site.get");
        Assert.Equal("netpress", siteDefinition.GetProperty("pluginId").GetString());
        Assert.True(siteDefinition.GetProperty("readOnly").GetBoolean());
        Assert.True(siteDefinition.GetProperty("idempotent").GetBoolean());
        var siteInfo = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.site.get/run", empty, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, siteInfo.StatusCode);
        Assert.Equal(new[] { "name", "description", "url", "locale", "timeZone" }.Order(StringComparer.Ordinal), ApiClient.Json(siteInfo).EnumerateObject().Select(static property => property.Name).Order(StringComparer.Ordinal));

        // 作者创建草稿，正文按纯文本编码，再用 JSON Schema 允许的整数表示读取和更新。
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "Ability draft", text = "<script>alert(1)</script> & text\n第二段", excerpt = "原摘要" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, created.StatusCode);
        var post = ApiClient.Json(created);
        var postId = post.GetProperty("id").GetInt64();
        var version = post.GetProperty("version").GetInt32();
        Assert.Equal(0, version);
        Assert.Equal(users.Author.GetUserId(), post.GetProperty("authorId").GetInt64());
        Assert.Equal(ContentStatus.Draft, post.GetProperty("status").GetString());
        var blocks = post.GetProperty("body").GetProperty("blocks");
        Assert.Equal(2, blocks.GetArrayLength());
        Assert.Equal("core/paragraph", blocks[0].GetProperty("type").GetString());
        Assert.Equal("&lt;script&gt;alert(1)&lt;/script&gt; &amp; text", blocks[0].GetProperty("attrs").GetProperty("text").GetString());
        foreach (var suffix in new[] { ".0", "e0" })
        {
            var read = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", Json(FormattableString.Invariant($$"""{"id":{{postId}}{{suffix}}}""")), users.Author, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, read.StatusCode);
            Assert.True(JsonElement.DeepEquals(post, ApiClient.Json(read)));
        }

        var updateInput = Json(FormattableString.Invariant($$"""{"id":{{postId}}.0,"version":{{version}}e0,"title":"Updated draft","text":"<b>updated</b>","excerpt":"新摘要"}"""));
        var updated = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", updateInput, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        var updatedPost = ApiClient.Json(updated);
        Assert.Equal(version + 1, updatedPost.GetProperty("version").GetInt32());
        Assert.Equal("Updated draft", updatedPost.GetProperty("title").GetString());
        Assert.Equal("新摘要", updatedPost.GetProperty("excerpt").GetString());
        Assert.Equal("&lt;b&gt;updated&lt;/b&gt;", Assert.Single(updatedPost.GetProperty("body").GetProperty("blocks").EnumerateArray()).GetProperty("attrs").GetProperty("text").GetString());
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", updateInput, users.Author, cancellationToken: Ct)).StatusCode);
        var afterConflict = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", new { id = postId }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, afterConflict.StatusCode);
        Assert.True(JsonElement.DeepEquals(updatedPost, ApiClient.Json(afterConflict)));

        var otherDraft = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "他人的草稿" }, users.Contributor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, otherDraft.StatusCode);
        var other = ApiClient.Json(otherDraft);
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", new { id = other.GetProperty("id").GetInt64() }, users.Author, cancellationToken: Ct), StatusCodes.Status403Forbidden, "forbidden");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new { id = other.GetProperty("id").GetInt64(), version = other.GetProperty("version").GetInt32(), title = "偷改" }, users.Author, cancellationToken: Ct), StatusCodes.Status403Forbidden, "forbidden");
        var otherRead = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", new { id = other.GetProperty("id").GetInt64() }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, otherRead.StatusCode);
        Assert.True(JsonElement.DeepEquals(other, ApiClient.Json(otherRead)));

        // 输入边界、保存否决和非草稿更新都必须在写入前拒绝。
        foreach (var invalid in new[] { "[]", "null", "{}", "{\"id\":0}", "{\"id\":1.5}", "{\"id\":9223372036854775808}" })
        {
            AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", Json(invalid), users.Author, cancellationToken: Ct), StatusCodes.Status400BadRequest, "invalid_input");
        }

        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", new { id = long.MaxValue }, users.Author, cancellationToken: Ct), StatusCodes.Status404NotFound, "not_found");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "", unexpected = true }, users.Author, cancellationToken: Ct), StatusCodes.Status400BadRequest, "invalid_input");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new { id = postId, version = 2147483648L }, users.Author, cancellationToken: Ct), StatusCodes.Status400BadRequest, "invalid_input");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = AbilityScenarioPlugin.RejectedTitle }, users.Author, cancellationToken: Ct), StatusCodes.Status422UnprocessableEntity, "rejected");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new { id = postId, version = version + 1, title = AbilityScenarioPlugin.RejectedTitle }, users.Author, cancellationToken: Ct), StatusCodes.Status422UnprocessableEntity, "rejected");
        var persisted = await site.Content.GetAsync(postId, Ct);
        Assert.NotNull(persisted);
        Assert.Equal("Updated draft", persisted.Title);
        Assert.Equal(version + 1, persisted.Version);
        var published = await site.Content.SaveAsync(persisted.ToDraft() with { Status = ContentStatus.Published }, Ct);
        Assert.False(published.Vetoed);
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new { id = postId, version = published.Content!.Version, title = "改已发布" }, users.Author, cancellationToken: Ct), StatusCodes.Status400BadRequest, "invalid_input");

        // 插件的枚举、嵌套对象和 oneOf 使用完整 schema，失败时执行器没有副作用。
        foreach (var invalid in new[]
        {
            """{"mode":"unknown","payload":{"text":"ok"}}""",
            """{"mode":"preview","payload":{"text":4}}""",
            """{"mode":"preview","payload":{"text":"ok","count":1}}""",
            """{"mode":"preview","payload":{}}""",
        })
        {
            AssertProblem(await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{AbilityScenarioPlugin.CheckName}/run", Json(invalid), users.Author, cancellationToken: Ct), StatusCodes.Status400BadRequest, "invalid_input");
        }

        Assert.Empty(factory.Recorder.Events);
        foreach (var payload in new[] { """{"text":"ok"}""", """{"count":1}""" })
        {
            var valid = await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{AbilityScenarioPlugin.CheckName}/run", Json($$"""{"mode":"preview","payload":{{payload}}}"""), users.Author, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, valid.StatusCode);
            Assert.True(ApiClient.Json(valid).GetProperty("ok").GetBoolean());
        }

        Assert.Equal(new[] { "ability-executed", "ability-executed" }, factory.Recorder.Events);
        var invalidOutput = await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{AbilityScenarioPlugin.InvalidOutputName}/run", empty, users.Author, cancellationToken: Ct);
        AssertProblem(invalidOutput, StatusCodes.Status500InternalServerError, "invalid_output");
        Assert.DoesNotContain("private-executor-output", invalidOutput.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(AbilityScenarioPlugin), invalidOutput.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Execute", invalidOutput.Body, StringComparison.Ordinal);

        // 同一作者的 cookie 请求需要 CSRF，限定 PAT 的发现、详情和调用都服从范围。
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var auth = ApiClient.Cookie(login, "np_auth");
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "缺少防伪" }, headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct)).StatusCode);
        var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, csrf.StatusCode);
        var cookieHeaders = ApiClient.Headers(("Cookie", auth + "; " + ApiClient.Cookie(csrf, "np_csrf")), ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!));
        var cookieDraft = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "Cookie draft" }, headers: cookieHeaders, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, cookieDraft.StatusCode);
        Assert.Equal(users.Author.GetUserId(), ApiClient.Json(cookieDraft).GetProperty("authorId").GetInt64());
        var token = await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "Abilities create only", scopes = new[] { "content:post:create" } }, headers: cookieHeaders, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, token.StatusCode);
        var bearer = ApiClient.Headers(("Authorization", "Bearer " + ApiClient.Json(token).GetProperty("secret").GetString()));
        var tokenList = await ApiClient.GetAsync(site, "/api/v1/abilities", headers: bearer, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, tokenList.StatusCode);
        Assert.Equal(new[] { "core.post.create-draft", "core.site.get" }, ApiClient.Json(tokenList).GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        AssertProblem(await ApiClient.GetAsync(site, "/api/v1/abilities/core.post.get", headers: bearer, cancellationToken: Ct), StatusCodes.Status404NotFound, "not_found");
        var tokenDraft = await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.create-draft/run", new { title = "PAT draft" }, headers: bearer, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, tokenDraft.StatusCode);
        Assert.Equal(users.Author.GetUserId(), ApiClient.Json(tokenDraft).GetProperty("authorId").GetInt64());
        var tokenPostId = ApiClient.Json(tokenDraft).GetProperty("id").GetInt64();
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.get/run", new { id = tokenPostId }, headers: bearer, cancellationToken: Ct), StatusCodes.Status403Forbidden, "forbidden");
        AssertProblem(await ApiClient.SendAsync(site, "POST", "/api/v1/abilities/core.post.update-draft/run", new { id = tokenPostId, version = 0 }, headers: bearer, cancellationToken: Ct), StatusCodes.Status403Forbidden, "forbidden");
        AssertProblem(await ApiClient.SendAsync(site, "POST", $"/api/v1/abilities/{AbilityScenarioPlugin.CheckName}/run", Json("""{"mode":"preview","payload":{"text":"ok"}}"""), headers: bearer, cancellationToken: Ct), StatusCodes.Status403Forbidden, "forbidden");

        // 绕过 REST 直接从请求作用域解析服务，身份和令牌范围仍参与检查。
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        var previousContext = accessor.HttpContext;
        var scopedAuthor = new ClaimsPrincipal(new ClaimsIdentity(users.Author.Claims.Append(new Claim(NetPressClaims.TokenScopes, "content:post:create")), "token"));
        try
        {
            foreach (var (principal, code) in new[] { (new ClaimsPrincipal(new ClaimsIdentity()), "unauthenticated"), (users.Subscriber, "forbidden"), (scopedAuthor, "forbidden") })
            {
                await using var scope = site.CreateScope();
                accessor.HttpContext = new DefaultHttpContext { User = principal, RequestServices = scope.ServiceProvider };
                var service = scope.ServiceProvider.GetRequiredService<IAbilityService>();
                var visible = await service.ListAsync(Ct);
                Assert.DoesNotContain(visible, static ability => ability.Name == "core.post.get");
                if (!principal.Identity!.IsAuthenticated)
                {
                    Assert.Empty(visible);
                }

                var error = await Assert.ThrowsAsync<AbilityException>(async () => await service.ExecuteAsync("core.post.get", Json(FormattableString.Invariant($$"""{"id":{{tokenPostId}}}""")), Ct));
                Assert.Equal(code, error.Code);
            }

            await using var authorScope = site.CreateScope();
            accessor.HttpContext = new DefaultHttpContext { User = users.Author, RequestServices = authorScope.ServiceProvider };
            var authorService = authorScope.ServiceProvider.GetRequiredService<IAbilityService>();
            var directRead = await authorService.ExecuteAsync("core.post.get", Json(FormattableString.Invariant($$"""{"id":{{tokenPostId}}}""")), Ct);
            Assert.Equal(tokenPostId, directRead.GetProperty("id").GetInt64());
            var denied = await Assert.ThrowsAsync<AbilityException>(async () => await authorService.ExecuteAsync("core.post.get", Json(FormattableString.Invariant($$"""{"id":{{other.GetProperty("id").GetInt64()}}}""")), Ct));
            Assert.Equal("forbidden", denied.Code);
        }
        finally
        {
            accessor.HttpContext = previousContext;
        }
    }

    [Fact]
    public void 注册表拒绝重复外部引用和冻结后写入且隔离登记快照()
    {
        var registry = new AbilityRegistry();
        var capabilities = new List<string> { "content:post:create" };
        AbilityDefinition definition;
        using (var input = JsonDocument.Parse(AbilityScenarioPlugin.InputSchema))
        using (var output = JsonDocument.Parse(AbilityScenarioPlugin.OutputSchema))
        {
            definition = new AbilityDefinition
            {
                Name = "test.snapshot",
                Title = "快照",
                Description = "验证登记快照与本地引用。",
                InputSchema = input.RootElement,
                OutputSchema = output.RootElement,
                RequiredCapabilities = capabilities,
                PluginId = "forged-owner",
                Execute = static _ => ValueTask.FromResult(Json("""{"ok":true}""")),
            };
            registry.Add(definition);
            Assert.Throws<InvalidOperationException>(() => registry.Add(definition));
        }

        capabilities.Clear();
        capabilities.Add("site:settings");
        var snapshot = registry.Find("test.snapshot");
        Assert.NotNull(snapshot);
        Assert.NotSame(definition, snapshot);
        Assert.Equal("netpress", snapshot.PluginId);
        Assert.Equal(new[] { "content:post:create" }, snapshot.RequiredCapabilities);
        Assert.Equal("#/$defs/payload", snapshot.InputSchema.GetProperty("properties").GetProperty("payload").GetProperty("$ref").GetString());
        Assert.Equal("boolean", snapshot.OutputSchema.GetProperty("properties").GetProperty("ok").GetProperty("type").GetString());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)snapshot.RequiredCapabilities)[0] = "site:settings");
        Assert.Throws<NotSupportedException>(() => ((IList<AbilityDefinition>)registry.All).Clear());

        var external = snapshot with { Name = "test.external", InputSchema = Json("""{"type":"object","properties":{"payload":{"$ref":"https://example.invalid/schema.json"}}}""") };
        Assert.ThrowsAny<Exception>(() => registry.Add(external));
        Assert.Null(registry.Find(external.Name));
        Assert.ThrowsAny<Exception>(() => registry.Add(external with { InputSchema = snapshot.InputSchema, OutputSchema = external.InputSchema }));
        Assert.Throws<ArgumentException>(() => registry.Add(snapshot with { Name = "test.array-input", InputSchema = Json("""{"type":"array"}""") }));
        Assert.Throws<ArgumentException>(() => registry.Add(snapshot with { Name = "test.array-output", OutputSchema = Json("""{"type":"array"}""") }));
        Assert.Single(registry.All);
        registry.Add(snapshot with { Name = "test.removable" });
        Assert.True(registry.Remove("test.removable"));
        Assert.False(registry.Remove("test.removable"));
        registry.Freeze();
        Assert.True(registry.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => registry.Add(snapshot with { Name = "test.frozen" }));
        Assert.Throws<InvalidOperationException>(() => registry.Remove(snapshot.Name));
        Assert.Throws<InvalidOperationException>(() => registry.Remove("test.missing"));
        Assert.Same(snapshot, Assert.Single(registry.All));
        Assert.Same(snapshot, registry.Find(snapshot.Name));
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void AssertProblem(TestResponse response, int status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = ApiClient.Json(response);
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}

/// <summary>提供带本地引用和组合校验的插件操作，并模拟输出错误及保存否决。</summary>
public sealed class AbilityScenarioPlugin : Plugin
{
    public const string CheckName = "netpress.tests.ability-scenario-plugin.check";
    public const string InvalidOutputName = "netpress.tests.ability-scenario-plugin.invalid-output";
    public const string RejectedTitle = "拒绝此操作草稿";
    public const string InputSchema = """
        {"type":"object","properties":{"mode":{"enum":["preview","commit"]},"payload":{"$ref":"#/$defs/payload"}},
         "required":["mode","payload"],"additionalProperties":false,
         "$defs":{"payload":{"type":"object","properties":{"text":{"type":"string"},"count":{"type":"integer","minimum":1}},
           "oneOf":[{"required":["text"]},{"required":["count"]}],"additionalProperties":false}}}
        """;
    public const string OutputSchema = """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""";

    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(AuthHooks.UserCapabilities, static (capabilities, principal) =>
        {
            if (principal.HasClaim(static claim => claim.Type == NetPressClaims.TokenScopes))
            {
                capabilities.Add(Capabilities.Content("post", Capabilities.Edit));
            }

            return capabilities;
        }, id: "token-scope-ceiling");

        using var input = JsonDocument.Parse(InputSchema);
        using var output = JsonDocument.Parse(OutputSchema);
        var definition = new AbilityDefinition
        {
            Name = CheckName,
            Title = "校验插件操作",
            Description = "校验输入后记录执行并返回结果。",
            InputSchema = input.RootElement,
            OutputSchema = output.RootElement,
            RequiredCapabilities = ["content:post:create", "content:post:edit"],
            PluginId = "forged-owner",
            Execute = static context =>
            {
                context.Services.GetRequiredService<Recorder>().Add("ability-executed");
                return ValueTask.FromResult(JsonSerializer.SerializeToElement(new { ok = true }));
            },
        };
        shell.Abilities.Add(definition);
        using var empty = JsonDocument.Parse("""{"type":"object","additionalProperties":false}""");
        shell.Abilities.Add(definition with
        {
            Name = InvalidOutputName,
            InputSchema = empty.RootElement,
            Execute = static _ => ValueTask.FromResult(JsonSerializer.SerializeToElement(new { ok = "private-executor-output" })),
        });
        shell.Hooks.On(ContentHooks.Saving, static (saving, _) =>
        {
            if (saving.Draft.Title == RejectedTitle)
            {
                saving.Veto("测试插件否决保存");
            }

            return ValueTask.CompletedTask;
        }, id: "ability-veto");
    }
}
