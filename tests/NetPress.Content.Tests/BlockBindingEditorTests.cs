using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>独立站点串联动态绑定的定义、授权、字段选择、未保存预览与存储复查。</summary>
public sealed class BlockBindingEditorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 文章形式名称仅在只读样板预览缺少值时显示占位()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var block = Bound("core/paragraph", "text", "", BlockBindingSources.Content, JsonSerializer.SerializeToElement(new { key = "format" }));
        var tree = new BlockTree { Blocks = [block] };
        var standard = await PostAsync(site, "/api/v1/content/post", new { title = "标准", slug = "binding-standard" }, users.Author, StatusCodes.Status201Created);
        var audio = await PostAsync(site, "/api/v1/content/post", new { title = "音频", slug = "binding-audio", format = "audio" }, users.Author, StatusCodes.Status201Created);
        var standardContext = new { contentId = standard.GetProperty("id").GetInt64(), contentType = "post" };
        var audioContext = new { contentId = audio.GetProperty("id").GetInt64(), contentType = "post" };

        Assert.Equal("<p>文章形式名称</p>\n", await RenderAsync(site, new { tree, patternThumbnail = true }, users.Author));
        Assert.Equal("<p></p>\n", await RenderAsync(site, new { tree }, users.Author));
        Assert.Equal("<p></p>\n", await RenderAsync(site, new { block, context = standardContext }, users.Author));
        Assert.Equal("<p>音频</p>\n", await RenderAsync(site, new { tree, context = audioContext, patternThumbnail = true }, users.Author));

        await using var scope = site.CreateScope();
        var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
        Assert.Equal("<p></p>\n", (await renderer.RenderDocumentAsync(tree, cancellationToken: Ct)).Html.Value);
    }

    [Fact]
    public async Task 编辑器选择绑定并预览未保存内容且不能越权读取或写入存储()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EditorBindingsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await VerifyDefinitionsAsync(site, users.Subscriber);

        var savedBody = BlockTree.FromText("已保存正文");
        var created = await PostAsync(site, "/api/v1/content/bindingnote", new
        {
            title = "已保存标题",
            slug = "binding-note",
            excerpt = "已保存摘要",
            body = savedBody,
            fields = new { venue = "已保存地点", capacity = 8, price = 1.25, enabled = true },
        }, users.Author, StatusCodes.Status201Created);
        var id = created.GetProperty("id").GetInt64();
        long[] revisionIds;
        await using (var initialScope = site.CreateScope())
        {
            var revisions = await initialScope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(id, includeAutosaves: true, cancellationToken: Ct);
            revisionIds = [.. revisions.Select(static revision => revision.Id)];
        }

        var selected = new { type = "core/paragraph", attrs = new { text = "占位", marker = "selected" } };
        var savedContext = new { contentId = id, contentType = "bindingnote" };
        var request = new { block = selected, context = savedContext };

        // 授权发生在源回调之前，未知区块不能进入字段选择。
        factory.Recorder.Clear();
        await PostAsync(site, "/api/v1/blocks/bindings", request, null, StatusCodes.Status401Unauthorized);
        await PostAsync(site, "/api/v1/blocks/render", request, null, StatusCodes.Status401Unauthorized);
        await PostAsync(site, "/api/v1/blocks/bindings", new { block = new { type = "missing/block" } }, users.Author, StatusCodes.Status400BadRequest);
        await PostAsync(site, "/api/v1/blocks/bindings", new { }, users.Author, StatusCodes.Status400BadRequest);
        foreach (var endpoint in new[] { "/api/v1/blocks/bindings", "/api/v1/blocks/render" })
        {
            await PostAsync(site, endpoint, request, users.Subscriber, StatusCodes.Status403Forbidden);
            await PostAsync(site, endpoint, new { block = selected, context = new { contentId = id, contentType = "post" } }, users.Author, StatusCodes.Status404NotFound);
            await PostAsync(site, endpoint, new { block = selected, context = new { contentId = long.MaxValue } }, users.Admin, StatusCodes.Status404NotFound);
            await PostAsync(site, endpoint, new { block = selected, context = new { contentType = "missing" } }, users.Admin, StatusCodes.Status404NotFound);
            await PostAsync(site, endpoint, new { block = selected, context = new { contentType = "bindingnote" } }, users.Subscriber, StatusCodes.Status403Forbidden);
            await PostAsync(site, endpoint, new { block = selected, context = new { draft = new { title = "缺少类型" } } }, users.Author, StatusCodes.Status400BadRequest);
        }

        Assert.Empty(factory.Recorder.Events);

        // 选择菜单含核心源与插件源，无 GetFields 的旧源保持空字段且不调用取值回调。
        var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/bindings", request, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal("private, no-store", response.Headers.CacheControl.ToString());
        var items = ApiClient.Json(response).GetProperty("items");
        Assert.Equal([BlockBindingSources.Field, BlockBindingSources.Content, BlockBindingSources.Site, "tests/editor", "tests/legacy"], items.EnumerateArray().Select(static source => source.GetProperty("name").GetString()));
        Assert.Equal("文章元数据", Source(items, BlockBindingSources.Field).GetProperty("label").GetString());
        Assert.All(items.EnumerateArray(), static source =>
        {
            Assert.Equal(["name", "label", "fields"], source.EnumerateObject().Select(static property => property.Name));
            Assert.False(string.IsNullOrWhiteSpace(source.GetProperty("label").GetString()));
        });
        Assert.Empty(Source(items, "tests/legacy").GetProperty("fields").EnumerateArray());
        Assert.Equal(["editor:fields"], factory.Recorder.Events);
        var fields = Source(items, BlockBindingSources.Field).GetProperty("fields");
        Assert.Equal(["venue", "markup", "target", "capacity", "price", "enabled", "photo", "color", "empty"], fields.EnumerateArray().Select(static field => field.GetProperty("name").GetString()));
        Assert.Equal(["string", "richtext", "url", "integer", "number", "boolean", "media", "color", "string"], fields.EnumerateArray().Select(static field => field.GetProperty("type").GetString()));
        Assert.Equal("地点", Option(items, BlockBindingSources.Field, "venue").GetProperty("label").GetString());
        Assert.Equal("已保存地点", Option(items, BlockBindingSources.Field, "venue").GetProperty("value").GetString());
        Assert.Equal(8, Option(items, BlockBindingSources.Field, "capacity").GetProperty("value").GetInt32());
        Assert.Equal(1.25m, Option(items, BlockBindingSources.Field, "price").GetProperty("value").GetDecimal());
        Assert.True(Option(items, BlockBindingSources.Field, "enabled").GetProperty("value").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Option(items, BlockBindingSources.Field, "empty").GetProperty("value").ValueKind);
        Assert.Equal(["title", "excerpt", "url", "date", "modified", "id"], Source(items, BlockBindingSources.Content).GetProperty("fields").EnumerateArray().Select(static field => field.GetProperty("name").GetString()));
        Assert.Equal("已保存标题", Option(items, BlockBindingSources.Content, "title").GetProperty("value").GetString());
        Assert.Equal("已保存摘要", Option(items, BlockBindingSources.Content, "excerpt").GetProperty("value").GetString());
        Assert.Equal("/notes/binding-note", Option(items, BlockBindingSources.Content, "url").GetProperty("value").GetString());
        Assert.Equal(id.ToString(CultureInfo.InvariantCulture), Option(items, BlockBindingSources.Content, "id").GetProperty("value").GetString());
        Assert.Equal("2026年1月1日", Option(items, BlockBindingSources.Content, "date").GetProperty("value").GetString());
        Assert.Equal("2026年1月1日", Option(items, BlockBindingSources.Content, "modified").GetProperty("value").GetString());
        var siteInfo = site.Shell.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal(["title", "tagline", "url"], Source(items, BlockBindingSources.Site).GetProperty("fields").EnumerateArray().Select(static field => field.GetProperty("name").GetString()));
        Assert.Equal(siteInfo.Name, Option(items, BlockBindingSources.Site, "title").GetProperty("value").GetString());
        Assert.Equal(siteInfo.Description ?? "", Option(items, BlockBindingSources.Site, "tagline").GetProperty("value").GetString());
        Assert.Equal(siteInfo.Url, Option(items, BlockBindingSources.Site, "url").GetProperty("value").GetString());

        foreach (var source in items.EnumerateArray().Take(3))
        {
            foreach (var field in source.GetProperty("fields").EnumerateArray())
            {
                Assert.Equal(["name", "label", "type", "args", "value"], field.EnumerateObject().Select(static property => property.Name));
                Assert.Equal(field.GetProperty("name").GetString(), field.GetProperty("args").GetProperty("key").GetString());
            }
        }

        // 直接用响应里的 args 建立绑定，单块、tree、旧 body 三个入口共享未保存快照。
        var venue = Bound("core/paragraph", "text", "地点占位", BlockBindingSources.Field, Option(items, BlockBindingSources.Field, "venue").GetProperty("args"));
        var title = Bound("core/heading", "text", "标题占位", BlockBindingSources.Content, Option(items, BlockBindingSources.Content, "title").GetProperty("args"));
        var excerpt = Bound("core/paragraph", "text", "摘要占位", BlockBindingSources.Content, Option(items, BlockBindingSources.Content, "excerpt").GetProperty("args"));
        var pluginOption = Option(items, "tests/editor", "snapshot");
        Assert.Equal("当前快照", pluginOption.GetProperty("label").GetString());
        Assert.Equal("string", pluginOption.GetProperty("type").GetString());
        Assert.Equal("snapshot", pluginOption.GetProperty("args").GetProperty("path").GetString());
        Assert.Equal("插件", pluginOption.GetProperty("args").GetProperty("format").GetProperty("prefix").GetString());
        Assert.Equal($"插件|{id}|已保存标题|已保存摘要|已保存正文", pluginOption.GetProperty("value").GetString());
        var pluginBlock = Bound("core/paragraph", "text", "插件占位", "tests/editor", pluginOption.GetProperty("args"));
        var draft = new
        {
            title = "未保存标题",
            excerpt = "未保存摘要",
            fields = new { venue = "<b>未保存地点</b>", markup = "<strong>保留粗体</strong><script>attack()</script><a href=\"javascript:attack()\" onclick=\"attack()\">链接</a>", target = "javascript:attack()" },
            body = BlockTree.FromText("未保存正文"),
        };
        var editing = new { contentId = id, contentType = "bindingnote", draft };
        var editingItems = (await PostAsync(site, "/api/v1/blocks/bindings", new { block = selected, context = editing }, users.Author)).GetProperty("items");
        Assert.Equal(draft.fields.venue, Option(editingItems, BlockBindingSources.Field, "venue").GetProperty("value").GetString());
        Assert.Equal(draft.title, Option(editingItems, BlockBindingSources.Content, "title").GetProperty("value").GetString());
        Assert.Equal(draft.excerpt, Option(editingItems, BlockBindingSources.Content, "excerpt").GetProperty("value").GetString());
        Assert.Equal(JsonValueKind.Null, Option(editingItems, BlockBindingSources.Field, "capacity").GetProperty("value").ValueKind);
        Assert.Equal($"插件|{id}|未保存标题|未保存摘要|未保存正文", Option(editingItems, "tests/editor", "snapshot").GetProperty("value").GetString());

        var previewTree = new BlockTree { Blocks = [title, venue, excerpt, pluginBlock] };
        var expected = $"<h2>未保存标题</h2>\n<p>&lt;b&gt;未保存地点&lt;/b&gt;</p>\n<p>未保存摘要</p>\n<p>插件|{id}|未保存标题|未保存摘要|未保存正文</p>\n";
        Assert.Equal(expected, await RenderAsync(site, new { tree = previewTree, context = editing }, users.Author));
        Assert.Equal(expected, await RenderAsync(site, new { body = previewTree, context = editing }, users.Author));
        Assert.Equal("<p>&lt;b&gt;未保存地点&lt;/b&gt;</p>\n", await RenderAsync(site, new { block = venue, context = editing }, users.Author));
        var richButton = Bound("core/button", "text", "按钮回退", BlockBindingSources.Field, JsonSerializer.SerializeToElement(new { key = "markup" }));
        richButton.Attrs = JsonSerializer.SerializeToElement(new { text = "按钮回退", url = "#destination" });
        var richSnapshot = new { contentId = id, draft = new { title = "临时标题", fields = new { markup = "<a href=\"/inline\"><strong>加粗</strong></a>" } } };
        var richButtonHtml = await RenderAsync(site, new { block = richButton, context = richSnapshot }, users.Author);
        Assert.Contains("href=\"#destination\"", richButtonHtml, StringComparison.Ordinal);
        Assert.Contains("<strong>加粗</strong></a>", richButtonHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("/inline", richButtonHtml, StringComparison.Ordinal);
        Assert.Equal($"<p>插件|{id}|未保存标题|未保存摘要|未保存正文</p>\n", await RenderAsync(site, new { block = pluginBlock, context = editing }, users.Author));
        Assert.Contains("未保存标题", await RenderAsync(site, new { block = new { type = "core/post-title" }, context = editing }, users.Author), StringComparison.Ordinal);

        // 未给 draft.body 时保留已保存正文，明确给空树时清空本次预览正文。
        var noBody = new { title = "临时标题", excerpt = "", fields = new { } };
        var retained = new { contentId = id, draft = noBody };
        Assert.Equal("<p>已保存正文</p>\n", await RenderAsync(site, new { block = excerpt, context = retained }, users.Author));
        var cleared = new { contentId = id, draft = new { title = "临时标题", excerpt = "", fields = new { }, body = BlockTree.Empty } };
        Assert.Equal("<p></p>\n", await RenderAsync(site, new { block = excerpt, context = cleared }, users.Author));

        // 新建只需要类型的 Create 权限，内容上下文中的 ID 为零，所有源仍使用内存值。
        var newContext = new { contentType = "bindingnote", draft };
        Assert.Equal(expected.Replace($"插件|{id}|", "插件|0|", StringComparison.Ordinal), await RenderAsync(site, new { tree = previewTree, context = newContext }, users.Author));
        Assert.Equal("<h2>未保存标题</h2>\n", await RenderAsync(site, new { block = title, context = newContext }, users.Author));

        // 没有内容上下文时仍可列站点选项，内容字段与插件快照为空。
        var withoutContent = (await PostAsync(site, "/api/v1/blocks/bindings", new { block = selected }, users.Subscriber)).GetProperty("items");
        Assert.Empty(Source(withoutContent, BlockBindingSources.Field).GetProperty("fields").EnumerateArray());
        Assert.Empty(Source(withoutContent, BlockBindingSources.Content).GetProperty("fields").EnumerateArray());
        Assert.Empty(Source(withoutContent, "tests/editor").GetProperty("fields").EnumerateArray());
        var siteTitle = Bound("core/paragraph", "text", "站点占位", BlockBindingSources.Site, Option(withoutContent, BlockBindingSources.Site, "title").GetProperty("args"));
        Assert.Equal($"<p>{Html.Escape(siteInfo.Name)}</p>\n", await RenderAsync(site, new { block = siteTitle }, users.Subscriber));

        // 绑定值始终按属性类型清洗，缺值、未知源、类型不匹配与危险 URL 保留原属性。
        var markup = Bound("core/paragraph", "text", "富文本占位", BlockBindingSources.Field, JsonSerializer.SerializeToElement(new { key = "markup" }));
        var cleanHtml = await RenderAsync(site, new { block = markup, context = editing }, users.Admin);
        Assert.Contains("<strong>保留粗体</strong>", cleanHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("script", cleanHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", cleanHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("attack()", cleanHtml, StringComparison.Ordinal);
        var unsafeUrl = Bound("core/button", "url", "/safe-fallback", BlockBindingSources.Field, JsonSerializer.SerializeToElement(new { key = "target" }));
        var safeButton = await RenderAsync(site, new { block = unsafeUrl, context = editing }, users.Admin);
        Assert.Contains("href=\"/safe-fallback\"", safeButton, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", safeButton, StringComparison.OrdinalIgnoreCase);

        // 列表项只绑定自己的文字；动态父项为空或缺值时都保留内层列表与相邻项目。
        var parentItem = Bound("core/list-item", "text", "作者 <em>原文</em>", BlockBindingSources.Field, JsonSerializer.SerializeToElement(new { key = "venue" }));
        parentItem.Children =
        [
            new Block
            {
                Type = "core/list",
                Children = [new Block { Type = "core/list-item", Attrs = JsonSerializer.SerializeToElement(new { text = "内层子项" }) }],
            },
        ];
        var boundList = new BlockTree
        {
            Blocks =
            [
                new Block
                {
                    Type = "core/list",
                    Children = [parentItem, new Block { Type = "core/list-item", Attrs = JsonSerializer.SerializeToElement(new { text = "邻项 <strong>原文</strong>" }) }],
                },
            ],
        };
        var authorList = boundList.ToJson();
        foreach (var value in new string?[] { "动态父项", "", null })
        {
            var snapshot = new { contentId = id, draft = new { fields = new { venue = value } } };
            var listHtml = await RenderAsync(site, new { tree = boundList, context = snapshot }, users.Author);
            Assert.Equal($"<ul>\n<li>{value ?? "作者 <em>原文</em>"}\n<ul>\n<li>内层子项</li>\n</ul>\n</li>\n<li>邻项 <strong>原文</strong></li>\n</ul>\n", listHtml);
            Assert.Equal(authorList, boundList.ToJson());
        }
        parentItem.Bindings = null;
        Assert.Contains("<li>作者 <em>原文</em>\n<ul>", await RenderAsync(site, new { tree = boundList, context = editing }, users.Author), StringComparison.Ordinal);

        // WP 图片标识和标题只替换绑定槽，原地址、尺寸与内存中的备用值始终保留。
        var image = new Block
        {
            Type = "core/image",
            Attrs = JsonSerializer.SerializeToElement(new { media = 123, src = "/old.png", alt = "原替代", title = "原标题", width = 41, height = 43 }),
            Bindings = new Dictionary<string, BlockBinding>(StringComparer.Ordinal)
            {
                ["media"] = new() { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(new { key = "capacity" }) },
                ["title"] = new() { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(new { key = "venue" }) },
            },
        };
        var button = new Block
        {
            Type = "core/button",
            Attrs = JsonSerializer.SerializeToElement(new { text = "原按钮", url = "/old", target = "_self", rel = "nofollow" }),
            Bindings = new Dictionary<string, BlockBinding>(StringComparer.Ordinal)
            {
                ["target"] = new() { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(new { key = "venue" }) },
                ["rel"] = new() { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(new { key = "empty" }) },
            },
        };
        foreach (var (value, relation) in new (string? Value, string? Relation)[]
        {
            ("named-frame", "opener external"), ("_blank", "opener external NOOPENER"),
            ("", ""), (null, null), ("命名\"<&框", "external\"<&"),
        })
        {
            var snapshot = new { contentId = id, draft = new { fields = new { venue = value, empty = relation, capacity = 42 } } };
            var imageHtml = await RenderAsync(site, new { block = image, context = snapshot }, users.Author);
            Assert.Contains("class=\"wp-image-42\"", imageHtml, StringComparison.Ordinal);
            Assert.Contains("src=\"/old.png\"", imageHtml, StringComparison.Ordinal);
            Assert.Contains("width=\"41\" height=\"43\"", imageHtml, StringComparison.Ordinal);
            Assert.Contains($"title=\"{Html.Escape(value ?? "原标题")}\"", imageHtml, StringComparison.Ordinal);
            var buttonHtml = await RenderAsync(site, new { block = button, context = snapshot }, users.Author);
            Assert.Contains("href=\"/old\"", buttonHtml, StringComparison.Ordinal);
            Assert.Contains($"target=\"{Html.Escape(value ?? "_self")}\"", buttonHtml, StringComparison.Ordinal);
            var expectedRelation = value == "_blank" ? "external NOOPENER noreferrer" : relation ?? "nofollow";
            Assert.Contains($"rel=\"{Html.Escape(expectedRelation)}\"", buttonHtml, StringComparison.Ordinal);
        }
        Assert.Equal("原标题", image.GetString("title"));
        Assert.Equal(123, image.GetInt32("media"));
        Assert.Equal("_self", button.GetString("target"));
        Assert.Equal("nofollow", button.GetString("rel"));
        image.Bindings = null;
        button.Bindings = null;
        Assert.Contains("title=\"原标题\"", await RenderAsync(site, new { block = image }, users.Author), StringComparison.Ordinal);
        var originalButton = await RenderAsync(site, new { block = button }, users.Author);
        Assert.Contains("rel=\"nofollow\"", originalButton, StringComparison.Ordinal);
        Assert.Contains("target=\"_self\"", originalButton, StringComparison.Ordinal);
        button.Attrs = JsonSerializer.SerializeToElement(new { text = "原按钮", url = "/old" });
        Assert.DoesNotContain("target=", await RenderAsync(site, new { block = button }, users.Author), StringComparison.Ordinal);

        // 不在区块契约中的属性不能触发源回调，声明仍留在调用方对象中。
        factory.Recorder.Clear();
        var unsupported = Bound("core/image", "unsupported", "保留原值", "tests/legacy", null);
        await RenderAsync(site, new { block = unsupported }, users.Author);
        Assert.Empty(factory.Recorder.Events);
        Assert.Equal("保留原值", unsupported.GetString("unsupported"));
        Assert.Equal("tests/legacy", unsupported.Bindings!["unsupported"].Source);
        foreach (var (source, key) in new[] { ("missing/source", "venue"), (BlockBindingSources.Field, "missing"), ("tests/legacy", "null") })
        {
            var fallback = Bound("core/paragraph", "text", "原始备用文本", source, JsonSerializer.SerializeToElement(new { key }));
            Assert.Equal("<p>原始备用文本</p>\n", await RenderAsync(site, new { block = fallback, context = editing }, users.Author));
        }

        // Bindable 仅控制编辑入口，旧源没有 GetFields、旧属性没有 Bindable 仍能渲染。
        var legacy = Bound("core/code", "text", "旧占位", "tests/legacy", null);
        Assert.Contains("旧源值", await RenderAsync(site, new { block = legacy }, users.Subscriber), StringComparison.Ordinal);
        Assert.Contains("legacy:value", factory.Recorder.Events, StringComparer.Ordinal);

        // 草稿和密码文章均由管理员拥有，订阅者及他人作者无法通过任何预览入口读取。
        foreach (var protectedPost in new[]
        {
            new { title = "他人草稿机密", status = "draft", password = (string?)null },
            new { title = "密码文章机密", status = "published", password = (string?)"password-secret" },
        })
        {
            var secret = await PostAsync(site, "/api/v1/content/post", new { protectedPost.title, protectedPost.status, protectedPost.password, excerpt = "机密摘要", body = BlockTree.FromText("机密正文") }, users.Admin, StatusCodes.Status201Created);
            var secretId = secret.GetProperty("id").GetInt64();
            factory.Recorder.Clear();
            foreach (var caller in new[] { users.Subscriber, users.Author })
            {
                foreach (var context in new object[] { new { contentId = secretId }, new { contentId = secretId, contentType = "post", draft } })
                {
                    await PostAsync(site, "/api/v1/blocks/bindings", new { block = selected, context }, caller, StatusCodes.Status403Forbidden);
                    foreach (var payload in new object[] { new { block = title, context }, new { tree = previewTree, context }, new { body = previewTree, context }, new { block = new { type = "core/post-title" }, context } })
                    {
                        var denied = await PostAsync(site, "/api/v1/blocks/render", payload, caller, StatusCodes.Status403Forbidden);
                        Assert.DoesNotContain(protectedPost.title, denied.GetRawText(), StringComparison.Ordinal);
                        Assert.DoesNotContain("机密摘要", denied.GetRawText(), StringComparison.Ordinal);
                    }
                }
            }

            Assert.Empty(factory.Recorder.Events);
            Assert.Equal($"<h2>{protectedPost.title}</h2>\n", await RenderAsync(site, new { block = title, context = new { contentId = secretId } }, users.Admin));
        }

        // 新请求重新读取存储，版本、修订、正文及字段完整保留，预览没有创建新内容。
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var persisted = await store.GetAsync(id, Ct);
        Assert.NotNull(persisted);
        Assert.Equal("已保存标题", persisted.Title);
        Assert.Equal("已保存摘要", persisted.Excerpt);
        Assert.Equal(savedBody.ToJson(), persisted.Body.ToJson());
        Assert.Equal(created.GetProperty("version").GetInt32(), persisted.Version);
        Assert.Equal("已保存地点", persisted.Fields["venue"].GetString());
        Assert.Equal(8, persisted.Fields["capacity"].GetInt32());
        Assert.Equal(1.25m, persisted.Fields["price"].GetDecimal());
        Assert.True(persisted.Fields["enabled"].GetBoolean());
        Assert.Equal(created.GetProperty("updatedAt").GetDateTimeOffset(), persisted.UpdatedAt);
        Assert.Equal(revisionIds, (await store.RevisionsAsync(id, includeAutosaves: true, cancellationToken: Ct)).Select(static revision => revision.Id));
        Assert.Equal("<p>已保存地点</p>\n", await RenderAsync(site, new { block = venue, context = savedContext }, users.Author));

        // 汇总独立边界，菜单或回退失败时仍检查新建预览没有落库。
        await Assert.MultipleAsync(
            async () =>
            {
                var newItems = (await PostAsync(site, "/api/v1/blocks/bindings", new { block = selected, context = newContext }, users.Author)).GetProperty("items");
                Assert.Equal("0", Option(newItems, BlockBindingSources.Content, "id").GetProperty("value").GetString());
                Assert.Equal("插件|0|未保存标题|未保存摘要|未保存正文", Option(newItems, "tests/editor", "snapshot").GetProperty("value").GetString());
                Assert.Equal(draft.fields.venue, Option(newItems, BlockBindingSources.Field, "venue").GetProperty("value").GetString());
            },
            async () =>
            {
                var wrongType = Bound("core/paragraph", "text", "原始备用文本", "tests/legacy", JsonSerializer.SerializeToElement(new { key = "wrong-type" }));
                Assert.Equal("<p>原始备用文本</p>\n", await RenderAsync(site, new { block = wrongType, context = editing }, users.Author));
            },
            async () =>
            {
                Assert.Equal(1, (await store.CountByStatusAsync(ContentQuery.For("bindingnote"), Ct)).Values.Sum());
                Assert.Null(await store.GetAsync(0, Ct));
            });
    }

    private static async Task VerifyDefinitionsAsync(TestSite site, ClaimsPrincipal user)
    {
        var response = await ApiClient.GetAsync(site, "/api/v1/blocks", user, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var items = ApiClient.Json(response).GetProperty("items");
        var registry = site.Shell.Services.GetRequiredService<IBlockRegistry>();
        var bindable = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["core/paragraph"] = ["text"],
            ["core/heading"] = ["text"],
            ["core/list-item"] = ["text"],
            ["core/post-date"] = ["datetime"],
            ["core/media-text"] = ["mediaId", "mediaUrl", "mediaAlt", "href"],
            ["core/post-terms"] = ["prefix", "suffix"],
            ["core/navigation-link"] = ["url"],
            ["core/navigation-submenu"] = ["url"],
            ["core/image"] = ["media", "src", "title", "alt", "caption", "link"],
            ["core/button"] = ["text", "url", "target", "rel"],
            ["tests/manifest"] = ["text"],
        };
        Assert.False(BlockAttributeDefinition.Text("default").Bindable);
        foreach (var item in items.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var definition = registry.Find(name)!;
            var expected = bindable.GetValueOrDefault(name, []);
            Assert.Equal(expected.Order(StringComparer.Ordinal), definition.Attributes.Where(static attribute => attribute.Bindable).Select(static attribute => attribute.Name).Order(StringComparer.Ordinal));
            foreach (var attribute in item.GetProperty("attributes").EnumerateObject())
            {
                Assert.Equal(definition.Attribute(attribute.Name)!.Bindable, attribute.Value.TryGetProperty("bindable", out var value) && value.GetBoolean());
            }
        }

        Assert.False(registry.Find("tests/manifest")!.Attribute("implicit")!.Bindable);
        Assert.False(registry.Find("tests/manifest")!.Attribute("disabled")!.Bindable);
    }

    private static JsonElement Source(JsonElement items, string name) =>
        Assert.Single(items.EnumerateArray(), source => source.GetProperty("name").GetString() == name);

    private static JsonElement Option(JsonElement items, string source, string name) =>
        Assert.Single(Source(items, source).GetProperty("fields").EnumerateArray(), field => field.GetProperty("name").GetString() == name);

    private static Block Bound(string type, string attribute, string fallback, string source, JsonElement? args) => new()
    {
        Type = type,
        Attrs = JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { [attribute] = fallback }),
        Bindings = new Dictionary<string, BlockBinding>(StringComparer.Ordinal) { [attribute] = new() { Source = source, Args = args } },
    };

    private static async Task<JsonElement> PostAsync(TestSite site, string path, object body, ClaimsPrincipal? user, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, "POST", path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    private static async Task<string> RenderAsync(TestSite site, object body, ClaimsPrincipal user) =>
        (await PostAsync(site, "/api/v1/blocks/render", body, user)).GetProperty("html").GetString()!;

    /// <summary>通过 SDK 登记字段源与旧源，清单读取结果进入同一个站点的区块注册表。</summary>
    public sealed class EditorBindingsPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.ContentTypes.Add("bindingnote", type => type.Label("绑定笔记")
                .Supports(ContentFeature.Title | ContentFeature.Excerpt | ContentFeature.Body | ContentFeature.Author | ContentFeature.Revisions)
                .Public("/notes/{slug}")
                .Fields(fields => fields.Text("venue", "地点").RichText("markup", "富文本").Url("target", "地址")
                    .Integer("capacity", "名额").Decimal("price", "价格").Boolean("enabled", "启用")
                    .Media("photo", "图片").Color("color", "颜色").Text("empty", "空字段").Relation("related", "关联内容")));
            shell.Blocks.Add(BlockManifestReader.Read("""
                {
                  "name": "tests/manifest", "title": "清单绑定",
                  "attributes": {
                    "text": { "type": "richtext", "bindable": true },
                    "implicit": { "type": "string" },
                    "disabled": { "type": "string", "bindable": false }
                  }
                }
                """, null));
            shell.Bindings.Add(new BlockBindingSource
            {
                Name = "tests/editor",
                Label = "插件选项",
                UsesContext = [BlockContextKeys.Content],
                GetFields = static input =>
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    Assert.Equal("core/paragraph", input.Block.Type);
                    Assert.Equal("selected", input.Block.GetString("marker"));
                    input.Services.GetRequiredService<Recorder>().Add("editor:fields");
                    if (!input.Context.ContainsKey(BlockContextKeys.Content))
                    {
                        return ValueTask.FromResult<IReadOnlyList<BlockBindingField>>([]);
                    }

                    return ValueTask.FromResult<IReadOnlyList<BlockBindingField>>([new()
                    {
                        Name = "snapshot", Label = "当前快照", Type = BlockAttributeType.Text,
                        Args = JsonSerializer.SerializeToElement(new { path = "snapshot", format = new { prefix = "插件" } }),
                        Value = JsonSerializer.SerializeToElement(Snapshot(input.Context, input.Services)),
                    }]);
                },
                GetValue = static input =>
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    Assert.Equal("snapshot", input.Arg("path"));
                    Assert.Equal("插件", input.Binding.Args!.Value.GetProperty("format").GetProperty("prefix").GetString());
                    return ValueTask.FromResult<BlockBindingValue?>(BlockBindingValue.Text(Snapshot(input.Context, input.Services)));
                },
            });
            shell.Bindings.Add(new BlockBindingSource
            {
                Name = "tests/legacy",
                Label = "旧插件源",
                GetValue = static input =>
                {
                    input.Services.GetRequiredService<Recorder>().Add("legacy:value");
                    return ValueTask.FromResult(input.Arg("key") switch
                    {
                        "null" => null,
                        "wrong-type" => new BlockBindingValue(JsonSerializer.SerializeToElement(true)),
                        _ => BlockBindingValue.Text("旧源值"),
                    });
                },
            });
        }

        private static string Snapshot(IReadOnlyDictionary<string, object?> context, IServiceProvider services)
        {
            var content = Assert.IsType<Content>(context[BlockContextKeys.Content]);
            Assert.Equal(content.Id, Assert.IsType<long>(context[BlockContextKeys.ContentId]));
            Assert.Equal(content.Type, context[BlockContextKeys.ContentType]);
            Assert.Equal(content.Ref, context[BlockContextKeys.ContentRef]);
            Assert.NotNull(services.GetRequiredService<IContentStore>());
            Assert.True(content.CreatedAt <= services.GetRequiredService<TimeProvider>().GetUtcNow());
            return $"插件|{content.Id}|{content.Title}|{content.Excerpt}|{string.Join(' ', content.Body.Blocks.Select(static block => block.GetString("text")))}";
        }
    }
}
