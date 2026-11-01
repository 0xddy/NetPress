using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>一个站点串联区块名称的旧文档兼容、清洗、保存、REST、修订、迁移、钩子复制与渲染缓存。</summary>
public sealed class BlockRenameTests
{
    private const string HtmlName = "  <script>editor-name-only()</script><b>编辑器名称</b>  ";
    private const string WhitespaceName = " \t\r\n ";
    private const string DisabledName = "  禁用重命名后仍保留  ";
    private const string CachedType = "tests/rename-cached";
    private const string DisabledType = "tests/rename-disabled";

    private static readonly BlockDefinition[] ManifestDefinitions =
    [
        BlockManifestReader.Read("""{"name":"tests/rename-default","title":"缺省名称能力"}""", null),
        BlockManifestReader.Read("""{"name":"tests/rename-empty","title":"空能力声明","supports":{}}""", null),
        BlockManifestReader.Read("""{"name":"tests/rename-enabled","title":"显式开启","supports":{"renaming":true}}""", null),
        BlockManifestReader.Read("""{"name":"tests/rename-disabled","title":"显式关闭","supports":{"renaming":false}}""", null),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 编辑器名称在服务端完整往返并按插件渲染需要区分缓存()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RenamePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();
        var registry = site.Services.GetRequiredService<IBlockRegistry>();

        // SDK 缺省、清单省略与显式开关都进入同一个注册表和 REST 响应。
        Assert.True(new BlockSupports().Renaming);
        Assert.True(BlockSupports.None.Renaming);
        Assert.False(new BlockSupports { Renaming = false }.Renaming);
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Author)).GetProperty("items");
        foreach (var definition in ManifestDefinitions)
        {
            var expected = definition.Name != DisabledType;
            Assert.Equal(expected, definition.Supports.Renaming);
            Assert.Equal(expected, registry.Find(definition.Name)!.Supports.Renaming);
            var exported = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == definition.Name);
            Assert.Equal(expected, exported.GetProperty("supports").GetProperty("renaming").GetBoolean());
        }

        var paragraphDefinition = Assert.Single(definitions.EnumerateArray(), static item => item.GetProperty("name").GetString() == "core/paragraph");
        Assert.True(paragraphDefinition.GetProperty("supports").GetProperty("renaming").GetBoolean());

        // 旧正文没有 name，解析、保存和读取后继续省略该字段。
        var legacy = BlockTree.Parse("""{"v":1,"blocks":[{"id":"legacy","type":"core/paragraph","attrs":{"text":"旧文档正文"}}]}""");
        Assert.Null(Assert.Single(legacy.Blocks).Name);
        using (var json = JsonDocument.Parse(legacy.ToJson()))
        {
            Assert.False(json.RootElement.GetProperty("blocks")[0].TryGetProperty("name", out _));
        }

        Assert.Equal("<p>旧文档正文</p>\n", (await renderer.RenderAsync(legacy, cancellationToken: Ct)).Value);
        long id;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
            {
                Title = "区块名称往返",
                Slug = "block-rename",
                Status = ContentStatus.Published,
                Body = legacy,
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            id = saved.Content!.Id;
            Assert.Null(Assert.Single(saved.Content.Body.Blocks).Name);
        }

        var path = $"/api/v1/content/post/{id}";
        var oldContent = await RequestAsync(site, "GET", path, users.Admin);
        Assert.False(oldContent.GetProperty("body").GetProperty("blocks")[0].TryGetProperty("name", out _));

        // 子段落的清洗会复制父分组，旧列表升级会复制列表，名称与空白均逐字保留。
        var dirty = new BlockTree
        {
            Blocks =
            [
                legacy.Blocks[0],
                new Block
                {
                    Id = "group", Type = "core/group", Name = HtmlName,
                    Children = [new Block
                    {
                        Id = "paragraph", Type = "core/paragraph", Name = WhitespaceName,
                        Attrs = JsonSerializer.SerializeToElement(new { text = "<strong>干净正文</strong><script>dirty()</script>" }),
                    }],
                },
                new Block
                {
                    Id = "list", Type = "core/list", Name = "",
                    Attrs = JsonSerializer.SerializeToElement(new { items = new[] { "<em>列表正文</em><script>dirty()</script>" } }),
                },
                new Block { Id = "disabled", Type = DisabledType, Name = DisabledName },
            ],
        };
        var sanitizer = site.Services.GetRequiredService<IBlockSanitizer>();
        var clean = sanitizer.Sanitize(dirty, new SanitizeContext(AllowUnfilteredHtml: false));
        Assert.NotSame(dirty, clean);
        Assert.NotSame(dirty.Blocks[1], clean.Blocks[1]);
        Assert.NotSame(dirty.Blocks[1].Children[0], clean.Blocks[1].Children[0]);
        Assert.NotSame(dirty.Blocks[2], clean.Blocks[2]);
        Assert.Equal(HtmlName, clean.Blocks[1].Name);
        Assert.Equal(WhitespaceName, clean.Blocks[1].Children[0].Name);
        Assert.Equal("", clean.Blocks[2].Name);
        Assert.Equal(DisabledName, clean.Blocks[3].Name);
        Assert.Equal("<strong>干净正文</strong>", clean.Blocks[1].Children[0].GetString("text"));
        Assert.False(clean.Blocks[2].Attrs!.Value.TryGetProperty("items", out _));
        Assert.Equal("<em>列表正文</em>", Assert.Single(clean.Blocks[2].Children).GetString("text"));
        Assert.Contains("dirty()", dirty.Blocks[1].Children[0].GetString("text"), StringComparison.Ordinal);
        Assert.Equal(clean.ToJson(), BlockTree.Parse(clean.ToJson()).ToJson());

        // REST 接收原始正文执行清洗，SDK 再保存，随后从新作用域复查存储和修订。
        var updated = await RequestAsync(site, "PUT", path, users.Admin, new { body = dirty });
        AssertBody(clean, updated);
        long revisionId;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var content = await store.GetAsync(id, Ct);
            Assert.NotNull(content);
            Assert.Equal(clean.ToJson(), content.Body.ToJson());
            var saved = await store.SaveAsync(content.ToDraft() with { Title = "再次保存名称", Body = dirty }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            Assert.Equal(clean.ToJson(), saved.Content!.Body.ToJson());
            var revision = (await store.RevisionsAsync(id, cancellationToken: Ct))[0];
            revisionId = revision.Id;
            Assert.Equal(clean.ToJson(), revision.Body.ToJson());
        }

        AssertBody(clean, await RequestAsync(site, "GET", path, users.Admin));
        var revisions = (await RequestAsync(site, "GET", path + "/revisions", users.Admin)).GetProperty("items");
        Assert.Contains(revisions.EnumerateArray(), revision => revision.GetProperty("id").GetInt64() == revisionId);
        AssertBody(clean, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));

        // 名称换成另一组值后，再恢复历史修订，防止只验证了始终未变的内容。
        var renamed = BlockTree.Parse(clean.ToJson());
        renamed.Blocks[1].Name = "新分组名称";
        renamed.Blocks[1].Children[0].Name = "新段落名称";
        renamed.Blocks[2].Name = "新列表名称";
        renamed.Blocks[3].Name = "关闭控件仍接收名称";
        AssertBody(renamed, await RequestAsync(site, "PUT", path, users.Admin, new { body = renamed }));
        AssertBody(renamed, await RequestAsync(site, "GET", path, users.Admin));
        AssertBody(clean, await RequestAsync(site, "POST", $"{path}/revisions/{revisionId}/restore", users.Admin));
        AssertBody(clean, await RequestAsync(site, "GET", path, users.Admin));
        await using (var scope = site.CreateScope())
        {
            var content = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct);
            Assert.NotNull(content);
            Assert.Equal(clean.ToJson(), content.Body.ToJson());
        }

        // 默认核心渲染器与实际前台只输出正文，HTML 样名称也不能泄漏到标记或属性中。
        var html = (await renderer.RenderAsync(clean, cancellationToken: Ct)).Value;
        Assert.Contains("<strong>干净正文</strong>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("editor-name-only", html, StringComparison.Ordinal);
        Assert.DoesNotContain("编辑器名称", html, StringComparison.Ordinal);
        Assert.DoesNotContain(DisabledName.Trim(), html, StringComparison.Ordinal);
        var page = await site.SendAsync("/block-rename", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<strong>干净正文</strong>", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("editor-name-only", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("编辑器名称", page.Body, StringComparison.Ordinal);

        // 显式迁移确实复制区块；常规渲染还要经过钩子插入子块和属性准备的复制路径。
        var versioned = new Block
        {
            Id = "cached",
            Type = CachedType,
            Name = "  迁移前名称  ",
            Attrs = JsonSerializer.SerializeToElement(new { oldText = "迁移正文" }),
            Children = [new Block { Type = "core/paragraph", Name = "子区块名称", Attrs = JsonSerializer.SerializeToElement(new { text = "原有子块" }) }],
        };
        var migrated = BlockSchema.Migrate(registry.Find(CachedType)!, versioned);
        Assert.NotSame(versioned, migrated);
        Assert.Equal(versioned.Name, migrated.Name);
        Assert.Equal(2, migrated.Version);
        Assert.Equal("迁移正文", migrated.GetString("text"));
        Assert.Same(versioned.Children, migrated.Children);
        Assert.Null(versioned.Version);
        Assert.Equal("迁移正文", versioned.GetString("oldText"));
        Assert.Same(migrated, BlockSchema.Migrate(registry.Find(CachedType)!, migrated));
        var stamped = BlockSchema.Migrate(new BlockDefinition { Name = CachedType, Title = "只升级版本", Version = 3 }, versioned);
        Assert.NotSame(versioned, stamped);
        Assert.Equal(versioned.Name, stamped.Name);
        Assert.Equal(3, stamped.Version);

        var renders = NameRenderer.Renders;
        foreach (var name in new string?[] { versioned.Name, "第二个名称", "  第二个名称\t", null, "" })
        {
            versioned.Name = name;
            var expected = $"<section>{Html.Escape(name ?? "（未设置名称）")}|迁移正文<i>钩子子块</i>\n<p>原有子块</p>\n</section>\n";
            Assert.Equal(expected, (await renderer.RenderBlockAsync(versioned, cancellationToken: Ct)).Html.Value);
            Assert.Equal(++renders, NameRenderer.Renders);
            Assert.Equal(expected, (await renderer.RenderAsync(new BlockTree { Blocks = [versioned] }, cancellationToken: Ct)).Value);
            Assert.Equal(renders, NameRenderer.Renders);
            Assert.Single(versioned.Children);
        }

        // 通过预览 REST 走清洗、迁移和插件渲染，也保留传入名称。
        versioned.Name = HtmlName;
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block = versioned });
        Assert.Contains(Html.Escape(HtmlName), preview.GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Contains("迁移正文", preview.GetProperty("html").GetString(), StringComparison.Ordinal);
    }

    private static void AssertBody(BlockTree expected, JsonElement response) =>
        Assert.Equal(expected.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == StatusCodes.Status200OK, $"{method} {path} 应为 200，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>只通过 SDK 注册已解析的清单定义、可迁移的缓存区块和子块钩子。</summary>
    public sealed class RenamePlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var definition in ManifestDefinitions)
            {
                shell.Blocks.Add(definition);
            }

            shell.Blocks.Add(CachedType, block => block.Title("名称缓存").Version(2)
                .Attribute(BlockAttributeDefinition.Text("text", "正文"))
                .Content(BlockContent.Blocks())
                .Cache(new BlockCache())
                .Migrate(static (attrs, _) =>
                {
                    attrs["text"] = attrs["oldText"]?.GetValue<string>();
                    attrs.Remove("oldText");
                    return attrs;
                })
                .RenderWith<NameRenderer>());
            shell.Blocks.Add("tests/rename-hook", block => block.Title("名称测试钩子")
                .Hook(CachedType, BlockHookPosition.FirstChild).RenderWith<HookRenderer>());
        }
    }

    /// <summary>读取完整名称并记录调用次数，用于断言命中缓存和名称变化后的重新渲染。</summary>
    public sealed class NameRenderer : BlockRenderer
    {
        private static int _renders;

        /// <summary>实际渲染次数。</summary>
        public static int Renders => Volatile.Read(ref _renders);

        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            Interlocked.Increment(ref _renders);
            return ValueTask.FromResult(new Html($"<section>{Html.Escape(context.Block.Name ?? "（未设置名称）")}|{Html.Escape(context.Block.GetString("text") ?? "")}{context.ChildrenHtml.Value}</section>\n"));
        }
    }

    /// <summary>提供可观察的钩子子块，确保父区块经过子树复制。</summary>
    public sealed class HookRenderer : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html("<i>钩子子块</i>\n"));
        }
    }
}
