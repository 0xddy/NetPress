using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Plugins;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>
/// 区块钩子与区域缺省内容（42 第 4 周）。一条场景——插件的三个区块分别钩在正文末尾、标题前面、分组里的第一个；
/// 文章前台按位置插好，记在忽略表里的不插（正文根与区块各一份），页面被 <c>blocks.hooked</c> 去掉了正文末尾那个；
/// 区块定义的 REST 带 blockHooks、正文的 REST 往返带忽略表、block.json 的 blockHooks 能读；
/// 子主题给「页脚区块」声明了缺省样板：没存过时前台出缺省内容，经 REST 存了以后换成存的，删掉又回到缺省；清单里给没声明的区域写缺省会被拒。
/// </summary>
public sealed class BlockHooksRegionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 钩子区块按位置插进正文且区域没存过时用主题缺省()
    {
        var themes = Path.Combine(Path.GetTempPath(), "netpress-tests", $"themes-{Guid.NewGuid():N}");
        CopyDirectory(Path.Combine(SiteFactory.ThemesPath, "aurora"), Path.Combine(themes, "aurora"));
        Directory.CreateDirectory(Path.Combine(themes, "child", "patterns"));
        await File.WriteAllTextAsync(Path.Combine(themes, "child", "theme.json"), """{ "id": "child", "name": "Child", "version": "0.1.0", "parent": "aurora", "regionDefaults": { "footer-widgets": "footer-default" } }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "child", "patterns", "footer-default.json"), """{ "v": 1, "blocks": [ { "type": "core/paragraph", "attrs": { "text": "主题自带的页脚" } } ] }""", Ct);
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(HookedBlocksPlugin)], null, "child", themes, Ct);
            var users = await TestUsers.CreateAsync(site, Ct);

            // —— 步骤：一篇普通文章：标题、分组（里面一段）、一段 ——
            var body = """{"v":1,"blocks":[{"type":"core/heading","attrs":{"text":"开头"}},{"type":"core/group","children":[{"type":"core/paragraph","attrs":{"text":"组里"}}]},{"type":"core/paragraph","attrs":{"text":"正文最后一段"}}]}""";
            var quiet = """{"v":1,"ignoredHookedBlocks":["tests/like"],"blocks":[{"type":"core/heading","attrs":{"text":"安静"},"ignoredHookedBlocks":["tests/badge"]},{"type":"core/paragraph","attrs":{"text":"没有点赞"}}]}""";
            await using (var scope = site.CreateScope())
            {
                var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
                Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "钩子", Slug = "hooks", Status = ContentStatus.Published, Body = BlockTree.Parse(body) }, Ct)).Vetoed);
                Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "安静", Slug = "quiet", Status = ContentStatus.Published, Body = BlockTree.Parse(quiet) }, Ct)).Vetoed);
                Assert.False((await contents.SaveAsync(new ContentDraft("page") { Title = "关于", Slug = "about", Status = ContentStatus.Published, Body = BlockTree.FromText("页面正文") }, Ct)).Vetoed);
            }

            // 标题前面一个徽章、分组里第一个是注记、正文末尾是点赞
            var hooks = (await site.SendAsync("/hooks", Ct)).Body;
            var badge = hooks.IndexOf("<span class=\"hooked badge\"></span>", StringComparison.Ordinal);
            var heading = hooks.IndexOf(">开头</h2>", StringComparison.Ordinal);
            var note = hooks.IndexOf("<span class=\"hooked note\"></span>", StringComparison.Ordinal);
            var inGroup = hooks.IndexOf("组里", StringComparison.Ordinal);
            var last = hooks.IndexOf("正文最后一段", StringComparison.Ordinal);
            var like = hooks.IndexOf("<span class=\"hooked like\"></span>", StringComparison.Ordinal);
            Assert.True(badge >= 0 && badge < heading, "徽章在标题前面");
            Assert.True(note >= 0 && note < inGroup, "注记是分组里的第一个");
            Assert.True(like > last, "点赞在正文末尾");
            Assert.Equal(1, hooks.Split("hooked like").Length - 1);

            // 忽略表：正文根记了点赞、标题记了徽章，就都不插
            var silent = (await site.SendAsync("/quiet", Ct)).Body;
            Assert.Contains("没有点赞", silent, StringComparison.Ordinal);
            Assert.DoesNotContain("hooked like", silent, StringComparison.Ordinal);
            Assert.DoesNotContain("hooked badge", silent, StringComparison.Ordinal);

            // blocks.hooked：页面去掉正文末尾的点赞
            var about = (await site.SendAsync("/about", Ct)).Body;
            Assert.Contains("页面正文", about, StringComparison.Ordinal);
            Assert.DoesNotContain("hooked like", about, StringComparison.Ordinal);

            // —— 步骤：REST：区块定义带 blockHooks；正文往返带忽略表 ——
            var definitions = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks", users.Author, cancellationToken: Ct)).GetProperty("items").EnumerateArray().ToArray();
            var likeDefinition = definitions.Single(static d => d.GetProperty("name").GetString() == "tests/like");
            Assert.Equal("after", likeDefinition.GetProperty("blockHooks").GetProperty(BlockHookAnchors.PostContent).GetString());
            Assert.Equal("firstChild", definitions.Single(static d => d.GetProperty("name").GetString() == "tests/note").GetProperty("blockHooks").GetProperty("core/group").GetString());

            var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "往返", slug = "round-trip", status = "draft", body = System.Text.Json.JsonDocument.Parse(quiet).RootElement }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
            var stored = ApiClient.Json(created).GetProperty("body");
            Assert.Equal("tests/like", stored.GetProperty("ignoredHookedBlocks")[0].GetString());
            Assert.Equal("tests/badge", stored.GetProperty("blocks")[0].GetProperty("ignoredHookedBlocks")[0].GetString());

            // block.json 的 blockHooks（也认 WordPress 的 first_child）
            var manifest = BlockManifestReader.Read("""{ "name": "acme/share", "title": "分享", "blockHooks": { "core/post-content": "after", "core/group": "first_child" } }""", null);
            Assert.Equal(BlockHookPosition.After, manifest.BlockHooks[BlockHookAnchors.PostContent]);
            Assert.Equal(BlockHookPosition.FirstChild, manifest.BlockHooks["core/group"]);
            Assert.Throws<BlockManifestException>(() => BlockManifestReader.Read("""{ "name": "acme/share", "title": "分享", "blockHooks": { "core/group": "inside" } }""", null));

            // —— 步骤：区域缺省：没存过出主题的缺省样板；存了换成存的；删了回到缺省 ——
            static string Footer(string html)
            {
                var start = html.IndexOf("np-region-footer-widgets", StringComparison.Ordinal);
                return html[start..html.IndexOf("site-nav", start, StringComparison.Ordinal)];
            }

            Assert.Contains("主题自带的页脚", Footer((await site.SendAsync("/", Ct)).Body), StringComparison.Ordinal);

            var saved = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/child/regions/footer-widgets", new { text = "后台改过的页脚" }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
            var changed = Footer((await site.SendAsync("/", Ct)).Body);
            Assert.Contains("后台改过的页脚", changed, StringComparison.Ordinal);
            Assert.DoesNotContain("主题自带的页脚", changed, StringComparison.Ordinal);

            Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/admin/themes/child/regions/footer-widgets", null, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Contains("主题自带的页脚", Footer((await site.SendAsync("/", Ct)).Body), StringComparison.Ordinal);

            // 清单校验：给没声明的区域写缺省会被拒
            var refused = Assert.Throws<PluginManifestException>(() => ThemeManifest.Parse("""{ "id": "bad", "name": "Bad", "version": "0.1.0", "regions": { "footer": "页脚" }, "regionDefaults": { "sidebar": "x" } }"""));
            Assert.Contains(refused.Errors, static e => e.Contains("regionDefaults", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(themes, recursive: true);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    /// <summary>三个钩子区块：正文末尾的点赞、标题前面的徽章、分组里第一个的注记；页面上不要点赞。</summary>
    public sealed class HookedBlocksPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Blocks.Add("tests/like", b => b.Title("点赞").Hook(BlockHookAnchors.PostContent, BlockHookPosition.After).RenderWith<HookedBlock>());
            shell.Blocks.Add("tests/badge", b => b.Title("徽章").Hook("core/heading", BlockHookPosition.Before).RenderWith<HookedBlock>());
            shell.Blocks.Add("tests/note", b => b.Title("注记").Hook("core/group", BlockHookPosition.FirstChild).RenderWith<HookedBlock>());
            shell.Hooks.Filter(BlockHooks.Hooked, static (names, args) =>
                args.AnchorType == BlockHookAnchors.PostContent && args.Options.Context.TryGetValue(BlockContextKeys.ContentType, out var type) && type as string == "page"
                    ? [.. names.Where(static n => n != "tests/like")]
                    : names, id: "tests-no-like-on-pages");
        }
    }

    /// <summary>钩子区块：一个带区块短名的 span。</summary>
    public sealed class HookedBlock : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html($"<span class=\"hooked {context.Definition.Name[(context.Definition.Name.IndexOf('/', StringComparison.Ordinal) + 1)..]}\"></span>\n"));
        }
    }
}
