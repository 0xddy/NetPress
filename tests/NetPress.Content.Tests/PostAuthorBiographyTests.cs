using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证作者简介的动态读取、草稿权限、查询隔离、作者归档与公开迁移。</summary>
public sealed class PostAuthorBiographyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 作者简介跟随当前文章与未保存作者且公开迁移仅保留区块配置()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var principals = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<IUserDirectory>();
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var firstId = principals.Author.GetUserId()!.Value;
        var secondId = principals.Editor.GetUserId()!.Value;
        const string firstBio = "<p><strong>第一作者简介</strong> <a href=\"https://example.com/about\">安全链接</a></p><script>danger()</script><img src=x onerror=\"danger()\"><a href=\"javascript:danger()\">危险链接</a>";
        var firstUser = (await users.GetAsync(firstId, Ct))!;
        var firstSave = await users.SaveAsync(firstUser.ToDraft() with { Bio = firstBio }, cancellationToken: Ct);
        Assert.False(firstSave.Vetoed, string.Join("；", firstSave.Messages));
        firstUser = firstSave.User!;
        var secondUser = (await users.GetAsync(secondId, Ct))!;
        var secondSave = await users.SaveAsync(secondUser.ToDraft() with { Bio = "<p><em>第二作者简介</em></p>" }, cancellationToken: Ct);
        Assert.False(secondSave.Vetoed, string.Join("；", secondSave.Messages));
        secondUser = secondSave.User!;
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:post-author-biography {"textAlign":"right","className":"is-style-custom biography-extra","textColor":"primary","fontSize":"large","metadata":{"name":"动态作者简介"},"style":{"spacing":{"padding":{"top":"12px"}},"color":{"background":"#abcdef"}}} /-->
            """);
        var biography = Assert.Single(tree.Blocks);
        var first = await SaveAsync("BiographyScene A", "biography-first", firstId, tree);
        var second = await SaveAsync("BiographyScene B", "biography-second", secondId, new BlockTree { Blocks = [Biography()] });

        var rendered = await renderer.RenderBlockAsync(biography, Options(first), Ct);
        using (var document = Parse(rendered.Html.Value))
        {
            var root = document.QuerySelector(".np-post-author-biography.has-text-align-right.biography-extra");
            Assert.True(root is not null, rendered.Html.Value);
            Assert.Equal("第一作者简介", root.QuerySelector("strong")!.TextContent);
            Assert.Equal("https://example.com/about", root.QuerySelector("a")!.GetAttribute("href"));
            Assert.Null(root.QuerySelector("script, [onerror], a[href^='javascript:']"));
            Assert.Contains("padding-top:12px", root.GetAttribute("style"), StringComparison.Ordinal);
        }
        Assert.Contains("user:" + firstId, rendered.CacheTags);
        using (var document = Parse((await renderer.RenderBlockAsync(biography, Options(second), Ct)).Html.Value))
            Assert.Equal("第二作者简介", document.QuerySelector("em")!.TextContent);

        var placeholder = services.GetRequiredService<IStringLocalizer>()["PostAuthorBiography.Placeholder"].Value;
        // 空资料、PHP 假值字符串、失效作者与访客均不泄露其它作者资料；预览仍有完整包装。
        foreach (var missingBio in new string?[] { null, "0" })
        {
            var current = (await users.GetAsync(secondId, Ct))!;
            Assert.False((await users.SaveAsync(current.ToDraft() with { Bio = missingBio }, cancellationToken: Ct)).Vetoed);
            Assert.Equal("", (await renderer.RenderBlockAsync(biography, Options(second), Ct)).Html.Value);
            using var document = Parse((await renderer.RenderBlockAsync(biography, Options(second, preview: true), Ct)).Html.Value);
            Assert.Equal(placeholder, document.QuerySelector(".np-post-author-biography.has-text-align-right")!.TextContent);
        }
        secondUser = (await users.SaveAsync((await users.GetAsync(secondId, Ct))!.ToDraft() with { Bio = secondUser.Bio }, cancellationToken: Ct)).User!;
        foreach (var id in new long?[] { null, long.MaxValue })
        {
            Assert.Equal("", (await renderer.RenderBlockAsync(biography, Options(first with { AuthorId = id }), Ct)).Html.Value);
            using var document = Parse((await renderer.RenderBlockAsync(biography, Options(first with { AuthorId = id }, preview: true), Ct)).Html.Value);
            Assert.Equal(placeholder, document.QuerySelector(".np-post-author-biography")!.TextContent);
        }
        Assert.Equal("", (await renderer.RenderBlockAsync(biography, cancellationToken: Ct)).Html.Value);
        using (var document = Parse((await renderer.RenderBlockAsync(biography, new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
            Assert.Equal(placeholder, document.QuerySelector(".np-post-author-biography")!.TextContent);

        // 与保存契约一致：空值和省略均沿用作者，明确选择仅影响本次预览。
        Assert.Contains("第二作者简介", await PreviewAsync(biography, new { contentId = first.Id, contentType = "post", draft = new { authorId = secondId } }, principals.Admin), StringComparison.Ordinal);
        Assert.Contains("第一作者简介", await PreviewAsync(biography, new { contentId = first.Id, contentType = "post", draft = new { authorId = (long?)null } }, principals.Author), StringComparison.Ordinal);
        using (var document = Parse(await PreviewAsync(biography, new { contentId = first.Id, contentType = "post", draft = new { authorId = principals.Subscriber.GetUserId()!.Value } }, principals.Admin)))
            Assert.Equal(placeholder, document.QuerySelector(".np-post-author-biography")!.TextContent);
        Assert.Contains("第一作者简介", await PreviewAsync(biography, new { contentId = first.Id, contentType = "post", draft = new { title = "未保存标题" } }, principals.Admin), StringComparison.Ordinal);
        Assert.Contains("第二作者简介", await PreviewAsync(biography, new { contentType = "post", draft = new { authorId = secondId } }, principals.Admin), StringComparison.Ordinal);
        Assert.Contains("第一作者简介", await PreviewAsync(biography, new { contentType = "post", draft = new { title = "新文章" } }, principals.Author), StringComparison.Ordinal);
        Assert.Contains("第一作者简介", await PreviewAsync(biography, new { contentType = "post", draft = new { authorId = (long?)null } }, principals.Author), StringComparison.Ordinal);
        var forbiddenPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = biography, context = new { contentId = first.Id, contentType = "post", draft = new { authorId = secondId } } }, principals.Author, cancellationToken: Ct);
        Assert.Equal(403, forbiddenPreview.StatusCode);
        var forbiddenSave = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{first.Id}", new { authorId = secondId }, principals.Author, cancellationToken: Ct);
        Assert.Equal(403, forbiddenSave.StatusCode);
        Assert.Equal(200, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{first.Id}", new { authorId = (long?)null }, principals.Author, cancellationToken: Ct)).StatusCode);
        Assert.Contains("第一作者简介", await PreviewAsync(biography, new { contentId = first.Id, contentType = "post", draft = new { authorId = firstId } }, principals.Author), StringComparison.Ordinal);
        Assert.Equal(200, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{first.Id}", new { authorId = firstId }, principals.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(firstId, (await contents.GetAsync(first.Id, Ct))!.AuthorId);
        Assert.Equal(firstBio, (await users.GetAsync(firstId, Ct))!.Bio);
        Assert.Equal(secondUser.Bio, (await users.GetAsync(secondId, Ct))!.Bio);

        var query = Query(new Block { Type = "core/post-author" }, Biography());
        var previewGroup = new Block { Type = "core/group", Children = [Biography(), query] };
        using (var document = Parse(await PreviewAsync(previewGroup, new { contentId = first.Id, contentType = "post", draft = new { authorId = secondId } }, principals.Admin)))
        {
            Assert.Equal("第二作者简介", document.QuerySelector(".np-post-author-biography")!.TextContent);
            AssertRows(document);
        }

        // 真实目录代理记录共享读取范围：同篇兼容作者块与简介只读一次，整页循环批量读一次。
        var countedUsers = DispatchProxy.Create<IUserDirectory, AuthorDirectoryProbe>();
        var probe = (AuthorDirectoryProbe)countedUsers;
        probe.Inner = users;
        var countedRenderer = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new AuthorServices(services, countedUsers));
        var pair = new BlockTree { Blocks = [new Block { Type = "core/post-author" }, Biography()] };
        await countedRenderer.RenderAsync(pair, Options(first), Ct);
        Assert.Equal(1, probe.SingleReads);
        Assert.Equal(0, probe.BatchReads);
        await countedRenderer.RenderAsync(pair, Options(first), Ct);
        Assert.Equal(2, probe.SingleReads);
        var queryTree = new BlockTree { Blocks = [query] };
        using (var document = Parse((await countedRenderer.RenderAsync(queryTree, cancellationToken: Ct)).Value))
            AssertRows(document);
        Assert.Equal(2, probe.SingleReads);
        Assert.Equal(1, probe.BatchReads);
        await countedRenderer.RenderAsync(queryTree, cancellationToken: Ct);
        Assert.Equal(2, probe.SingleReads);
        Assert.Equal(2, probe.BatchReads);

        // 真正的无文章作者归档从请求用户读取简介；独立查询仍按每篇文章的作者取数。
        var template = "<main>{% blocks '" + new BlockTree { Blocks = [Biography(), query] }.ToJson() + "' %}</main>";
        var templateSave = await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/author.liquid", template, Ct);
        Assert.False(templateSave.Vetoed, string.Join("；", templateSave.Messages));
        var archive = await site.SendAsync("/author/" + firstUser.Slug, Ct);
        Assert.Equal(200, archive.StatusCode);
        using (var document = Parse(archive.Body))
        {
            Assert.Contains("第一作者简介", document.QuerySelector("main > .np-post-author-biography")!.TextContent, StringComparison.Ordinal);
            AssertRows(document);
        }
        var visitor = await site.SendAsync("/biography-first", Ct);
        Assert.Equal(200, visitor.StatusCode);
        using (var document = Parse(visitor.Body))
        {
            Assert.Equal("第一作者简介", document.QuerySelector(".np-post-author-biography strong")!.TextContent);
            Assert.Null(document.QuerySelector(".np-post-author-biography script, .np-post-author-biography [onerror]"));
        }

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == first.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:post-author-biography ", markup, StringComparison.Ordinal);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("第一作者简介", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<div", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "biography-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = firstId }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "biography-public", Ct))!;
        var restoredBlock = Assert.Single(restored.Body.Blocks);
        Assert.Equal("core/post-author-biography", restoredBlock.Type);
        foreach (var attribute in biography.Attrs!.Value.EnumerateObject())
            Assert.Equal(attribute.Value.GetRawText(), restoredBlock.Attrs!.Value.GetProperty(attribute.Name).GetRawText());
        Assert.Equal("动态作者简介", restoredBlock.Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        Assert.DoesNotContain("第一作者简介", restored.Body.ToJson(), StringComparison.Ordinal);
        using (var document = Parse((await renderer.RenderAsync(restored.Body, Options(restored), Ct)).Value))
        {
            var root = document.QuerySelector(".np-post-author-biography.has-text-align-right.biography-extra");
            Assert.NotNull(root);
            Assert.Contains("padding-top:12px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal("第一作者简介", root.QuerySelector("strong")!.TextContent);
        }

        async Task<Content> SaveAsync(string title, string slug, long authorId, BlockTree body)
        {
            var saved = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, AuthorId = authorId, Body = body, Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }

        async Task<string> PreviewAsync(Block block, object context, ClaimsPrincipal principal)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context }, principal, cancellationToken: Ct);
            Assert.Equal(200, response.StatusCode);
            return ApiClient.Json(response).GetProperty("html").GetString()!;
        }

        void AssertRows(AngleSharp.Html.Dom.IHtmlDocument document)
        {
            var rows = document.QuerySelectorAll(".np-post-template > li");
            Assert.Equal(2, rows.Length);
            Assert.Contains("第一作者简介", rows[0].QuerySelector(".np-post-author-biography")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("第二作者简介", rows[0].TextContent, StringComparison.Ordinal);
            Assert.Equal("第二作者简介", rows[1].QuerySelector(".np-post-author-biography")!.TextContent);
            Assert.Equal(firstUser.DisplayName, rows[0].QuerySelector(".np-post-author__name")!.TextContent);
            Assert.Equal(secondUser.DisplayName, rows[1].QuerySelector(".np-post-author__name")!.TextContent);
        }
    }

    private static Block Biography() => new() { Type = "core/post-author-biography" };
    private static Block Query(params Block[] children) => new()
    {
        Type = "core/query",
        Attrs = JsonSerializer.SerializeToElement(new { search = "BiographyScene", perPage = 10, sticky = "ignore", orderBy = "title", order = "asc" }),
        Children = [new Block { Type = "core/post-template", Children = [.. children] }],
    };
    private static BlockRenderOptions Options(Content content, bool preview = false) => new()
    {
        Preview = preview,
        Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = content.Id, [BlockContextKeys.ContentType] = content.Type, [BlockContextKeys.Content] = content },
    };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private sealed class AuthorServices(IServiceProvider services, IUserDirectory users) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IUserDirectory) ? users
            : serviceType == typeof(IServiceScopeFactory) || serviceType == typeof(IHttpContextAccessor) ? null
            : services.GetService(serviceType);
    }

    /// <summary>委托真实用户目录并记录单篇与查询页的资料读取次数。</summary>
    public class AuthorDirectoryProbe : DispatchProxy
    {
        /// <summary>当前站点的真实用户目录。</summary>
        public IUserDirectory Inner { get; set; } = null!;
        /// <summary>按单个作者读取的次数。</summary>
        public int SingleReads { get; private set; }
        /// <summary>按本页作者批量读取的次数。</summary>
        public int BatchReads { get; private set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IUserDirectory.GetAsync))
                SingleReads++;
            if (targetMethod.Name == nameof(IUserDirectory.ForIdsAsync))
                BatchReads++;
            return targetMethod.Invoke(Inner, args);
        }
    }
}
