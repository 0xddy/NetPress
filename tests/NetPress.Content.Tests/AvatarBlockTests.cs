using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>一个真实站点贯通头像媒体、作者循环、评论上下文、设置缓存和公开迁移。</summary>
public sealed class AvatarBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 头像跟随作者评论和设置且公开迁移不固化运行时资料()
    {
        using var fixtures = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wordpress-avatar-hash.json"), Ct));
        foreach (var fixture in fixtures.RootElement.EnumerateArray())
            Assert.Equal(fixture.GetProperty("hash").GetString(), GravatarUrl.EmailHash(fixture.GetProperty("email").GetString()));

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var principals = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<IUserDirectory>();
        var media = services.GetRequiredService<IMediaLibrary>();
        var contents = services.GetRequiredService<IContentStore>();
        var comments = services.GetRequiredService<ICommentStore>();
        var settings = services.GetRequiredService<ISiteOptions>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var firstId = principals.Author.GetUserId()!.Value;
        var secondId = principals.Editor.GetUserId()!.Value;
        using var bitmap = new SKBitmap(600, 600);
        bitmap.Erase(SKColors.Blue);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var uploaded = await media.UploadAsync(new MediaUpload { FileName = "avatar.png", Content = new MemoryStream(encoded.ToArray()), ContentType = "image/png" }, Ct);
        Assert.False(uploaded.Vetoed, string.Join("；", uploaded.Messages));
        var image = uploaded.Item!;
        var firstUser = (await users.GetAsync(firstId, Ct))!;
        var secondUser = (await users.GetAsync(secondId, Ct))!;
        firstUser = (await users.SaveAsync(firstUser.ToDraft() with { AvatarMediaId = image.Id }, cancellationToken: Ct)).User!;
        secondUser = (await users.SaveAsync(secondUser.ToDraft() with { AvatarMediaId = image.Id }, cancellationToken: Ct)).User!;
        Assert.NotNull(firstUser);
        Assert.NotNull(secondUser);
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:avatar {"size":48,"isLink":true,"linkTarget":"_blank","align":"right","className":"avatar-scene","metadata":{"name":"作者头像","bindings":{"future":{"source":"future/source","args":{"key":"scene"}}}},"future":{"keep":7},"style":{"spacing":{"padding":{"top":"12px"}},"border":{"radius":{"topLeft":"9px","topRight":"4px","bottomLeft":"3px","bottomRight":"2px"},"width":"2px","color":"#123456","style":"solid"},"color":{"duotone":["#123456","#abcdef"],"future":"keep"},"future":{"keep":8}}} /-->
            """);
        var avatar = Assert.Single(tree.Blocks);
        Assert.Equal("core/avatar", avatar.Type);
        Assert.True(avatar.Attrs!.Value.TryGetProperty("wpBindingDeclarations", out _));
        var first = await SaveAsync("AvatarScene A", "avatar-first", firstId, tree);
        var second = await SaveAsync("AvatarScene B", "avatar-second", secondId, new BlockTree { Blocks = [Avatar()] });
        var rendered = await renderer.RenderBlockAsync(avatar, Options(first), Ct);
        using (var document = Parse(rendered.Html.Value))
        {
            var root = document.QuerySelector(".np-block-avatar.avatar-scene.alignright")!;
            Assert.NotNull(root);
            Assert.Contains("padding-top:12px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("border-", root.GetAttribute("style"), StringComparison.Ordinal);
            var img = root.QuerySelector("img")!;
            Assert.Equal(media.UrlFor(image, ImageSizes.Thumbnail), img.GetAttribute("src"));
            Assert.Equal(media.UrlFor(image, ImageSizes.Thumbnail) + " 2x", img.GetAttribute("srcset"));
            Assert.Equal("48", img.GetAttribute("width"));
            Assert.Contains("border-top-left-radius:9px", img.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("filter:url(#", img.GetAttribute("style"), StringComparison.Ordinal);
            Assert.NotNull(root.QuerySelector("svg filter"));
            var link = root.QuerySelector("a")!;
            Assert.Equal("/author/" + firstUser.Slug, link.GetAttribute("href"));
            Assert.Equal("_blank", link.GetAttribute("target"));
            Assert.Equal("noopener", link.GetAttribute("rel"));
            Assert.False(string.IsNullOrEmpty(link.GetAttribute("aria-label")));
            Assert.Null(root.QuerySelector("[data-np-avatar-kind]"));
            Assert.False(root.HasAttribute("data-np-avatar-user"));
        }
        Assert.Contains("user:" + firstId, rendered.CacheTags);
        Assert.Contains("media:" + image.Id, rendered.CacheTags);
        Assert.Contains("settings:" + DiscussionSettings.Key, rendered.CacheTags);
        Assert.Equal("", (await renderer.RenderBlockAsync(Avatar(), cancellationToken: Ct)).Html.Value);
        Assert.Equal("", (await renderer.RenderBlockAsync(Avatar(new { userId = 0 }), Options(first), Ct)).Html.Value);
        Assert.Equal("", (await renderer.RenderBlockAsync(Avatar(), Options(first with { AuthorId = null }), Ct)).Html.Value);
        using (var invalid = Parse((await renderer.RenderBlockAsync(Avatar(new { userId = long.MaxValue }), Options(first), Ct)).Html.Value))
            Assert.Contains("avatar-default", invalid.QuerySelector("img")!.ClassList);
        foreach (var (size, expected) in new[] { (0d, "96"), (-24d, "24"), (24.9d, "24") })
        {
            using var document = Parse((await renderer.RenderBlockAsync(Avatar(new { size }), Options(first), Ct)).Html.Value);
            Assert.Equal(expected, document.QuerySelector("img")!.GetAttribute("width"));
        }
        using (var preview = Parse((await renderer.RenderBlockAsync(Avatar(), new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
        {
            Assert.NotNull(preview.QuerySelector("[data-np-avatar-kind='user']"));
            Assert.Contains("?s=192", preview.QuerySelector("img")!.GetAttribute("src"), StringComparison.Ordinal);
            Assert.False(preview.QuerySelector("img")!.HasAttribute("srcset"));
        }

        // 选择头像用户不等于修改文章作者；真正修改草稿作者仍执行 EditOthers 检查。
        var selected = await PreviewAsync(Avatar(new { userId = secondId }), new { contentId = first.Id, contentType = "post" }, principals.Author);
        using (var preview = Parse(selected))
            Assert.Equal(secondId.ToString(System.Globalization.CultureInfo.InvariantCulture), preview.QuerySelector("[data-np-avatar-user]")!.GetAttribute("data-np-avatar-user"));
        using (var draft = Parse(await PreviewAsync(Avatar(), new { contentId = first.Id, contentType = "post", draft = new { authorId = secondId } }, principals.Admin)))
            Assert.Equal(secondId.ToString(System.Globalization.CultureInfo.InvariantCulture), draft.QuerySelector("[data-np-avatar-user]")!.GetAttribute("data-np-avatar-user"));
        Assert.Equal(403, (await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = Avatar(), context = new { contentId = first.Id, contentType = "post", draft = new { authorId = secondId } } }, principals.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(firstId, (await contents.GetAsync(first.Id, Ct))!.AuthorId);

        var userProxy = DispatchProxy.Create<IUserDirectory, ReadProbe>();
        var userProbe = (ReadProbe)userProxy;
        userProbe.Inner = users;
        var mediaProxy = DispatchProxy.Create<IMediaLibrary, ReadProbe>();
        var mediaProbe = (ReadProbe)mediaProxy;
        mediaProbe.Inner = media;
        var commentProxy = DispatchProxy.Create<ICommentStore, ReadProbe>();
        var commentProbe = (ReadProbe)commentProxy;
        commentProbe.Inner = comments;
        var contentProxy = DispatchProxy.Create<IContentStore, ReadProbe>();
        var contentProbe = (ReadProbe)contentProxy;
        contentProbe.Inner = contents;
        var counted = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new SceneServices(services, new Dictionary<Type, object> { [typeof(IUserDirectory)] = userProxy, [typeof(IMediaLibrary)] = mediaProxy, [typeof(ICommentStore)] = commentProxy, [typeof(IContentStore)] = contentProxy }));
        var query = new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = "AvatarScene", perPage = 10, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = [Avatar(new { isLink = true }), Avatar()] }] };
        using (var loop = Parse((await counted.RenderAsync(new BlockTree { Blocks = [query] }, cancellationToken: Ct)).Value))
        {
            var rows = loop.QuerySelectorAll(".np-post-template > li");
            Assert.Equal(2, rows.Length);
            Assert.Equal("/author/" + firstUser.Slug, rows[0].QuerySelector("a")!.GetAttribute("href"));
            Assert.Equal("/author/" + secondUser.Slug, rows[1].QuerySelector("a")!.GetAttribute("href"));
            Assert.All(rows, row => Assert.Equal(2, row.QuerySelectorAll("img").Length));
        }
        Assert.Equal(1, userProbe.Calls.GetValueOrDefault("ForIdsAsync"));
        Assert.Equal(0, userProbe.Calls.GetValueOrDefault("GetAsync"));
        Assert.Equal(1, mediaProbe.Calls.GetValueOrDefault("ForIdsAsync"));
        Assert.Equal(0, mediaProbe.Calls.GetValueOrDefault("GetAsync"));
        Assert.Equal(0, contentProbe.Calls.GetValueOrDefault("GetAsync"));

        var savedComment = await comments.SaveAsync(new CommentDraft(first.Id) { AuthorName = "评论者 <img>", AuthorEmail = "Alice@Example.COM", AuthorUrl = "https://example.com/commenter", Body = "头像评论", Status = CommentStatus.Approved, Imported = true }, Ct);
        Assert.False(savedComment.Vetoed, string.Join("；", savedComment.Messages));
        var comment = savedComment.Comment!;
        var commentOptions = new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.CommentId] = comment.Id, [BlockContextKeys.Comment] = comment } };
        using (var document = Parse((await counted.RenderAsync(new BlockTree { Blocks = [Avatar(new { userId = firstId, isLink = true }), Avatar()] }, commentOptions, Ct)).Value))
        {
            Assert.Equal(2, document.QuerySelectorAll("img").Length);
            Assert.Contains("ff8d9819fc0e12bf0d24892e45987e249a28dce836a85cad60e28eaaa8c6d976", document.QuerySelector("img")!.GetAttribute("src"), StringComparison.Ordinal);
            Assert.Equal("https://example.com/commenter", document.QuerySelector("a")!.GetAttribute("href"));
            Assert.Contains(comment.AuthorName, document.QuerySelector("img")!.GetAttribute("alt"), StringComparison.Ordinal);
        }
        Assert.Equal(0, commentProbe.Calls.GetValueOrDefault("GetAsync"));
        var badContext = new Dictionary<string, object?> { [BlockContextKeys.CommentId] = comment.Id, [BlockContextKeys.Comment] = comment with { AuthorUrl = "javascript:alert(1)", UserId = secondId } };
        using (var document = Parse((await counted.RenderBlockAsync(Avatar(new { userId = firstId, isLink = true }), new BlockRenderOptions { Context = badContext }, Ct)).Html.Value))
        {
            Assert.Equal(media.UrlFor(image, ImageSizes.Thumbnail), document.QuerySelector("img")!.GetAttribute("src"));
            Assert.Equal(media.UrlFor(image, ImageSizes.Medium) + " 2x", document.QuerySelector("img")!.GetAttribute("srcset"));
            Assert.Null(document.QuerySelector("a"));
        }
        await counted.RenderAsync(new BlockTree { Blocks = [Avatar(), Avatar()] }, new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.CommentId] = comment.Id } }, Ct);
        Assert.Equal(1, commentProbe.Calls.GetValueOrDefault("GetAsync"));

        // 真 HTTP 页面跨请求失效：头像媒体和讨论设置更新后立刻反映。
        using (var page = Parse((await site.SendAsync("/avatar-first", Ct)).Body))
            Assert.Equal(media.UrlFor(image, ImageSizes.Thumbnail), page.QuerySelector(".np-block-avatar img")!.GetAttribute("src"));
        Assert.False((await users.SaveAsync(firstUser.ToDraft() with { AvatarMediaId = null }, cancellationToken: Ct)).Vetoed);
        using (var page = Parse((await site.SendAsync("/avatar-first", Ct)).Body))
            Assert.StartsWith("https://secure.gravatar.com/avatar/", page.QuerySelector(".np-block-avatar img")!.GetAttribute("src"));
        var discussion = await settings.DiscussionAsync(Ct);
        await settings.SaveDiscussionAsync(discussion with { AvatarRating = "PG", AvatarDefault = "retro" }, Ct);
        using (var page = Parse((await site.SendAsync("/avatar-first", Ct)).Body))
            Assert.Contains("d=retro&r=pg", page.QuerySelector(".np-block-avatar img")!.GetAttribute("src"), StringComparison.Ordinal);
        var initials = discussion with { AvatarDefault = "initials" };
        Assert.EndsWith("initials=A", GravatarUrl.Create("", "A", 32, initials), StringComparison.Ordinal);
        Assert.EndsWith("initials=AL", GravatarUrl.Create("", "Ada Lovelace", 32, initials), StringComparison.Ordinal);
        Assert.EndsWith("initials=%E5%BC%A0%E4%B8%89", GravatarUrl.Create("", "张三", 32, initials), StringComparison.Ordinal);
        await settings.SaveDiscussionAsync(discussion with { ShowAvatars = false }, Ct);
        using (var page = Parse((await site.SendAsync("/avatar-first", Ct)).Body))
        {
            Assert.NotNull(page.QuerySelector(".np-block-avatar a"));
            Assert.Null(page.QuerySelector(".np-block-avatar img"));
        }
        using (var preview = Parse((await renderer.RenderBlockAsync(avatar, Options(first, true), Ct)).Html.Value))
        {
            Assert.Contains("/avatar/?s=96", preview.QuerySelector("img")!.GetAttribute("src"), StringComparison.Ordinal);
            Assert.Equal("#avatar-pseudo-link", preview.QuerySelector("a")!.GetAttribute("href"));
        }
        await settings.SaveDiscussionAsync(discussion, Ct);
        var template = "<main>{% blocks '" + new BlockTree { Blocks = [Avatar(new { isLink = true })] }.ToJson() + "' %}</main>";
        Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/author.liquid", template, Ct)).Vetoed);
        using (var archive = Parse((await site.SendAsync("/author/" + secondUser.Slug, Ct)).Body))
            Assert.Equal("/author/" + secondUser.Slug, archive.QuerySelector("main .np-block-avatar a")!.GetAttribute("href"));

        // 编辑器清除已映射设置后，公开导出不能从旧原生 style 或生成类恢复它们。
        var resetBlocks = new List<Block>();
        foreach (var name in new[] { "avatar", "post-navigation-link", "query-title", "loginout" })
        {
            var native = JsonNode.Parse("""
                {"align":"wide","borderColor":"primary","className":"custom-reset has-border-color has-primary-border-color has-primary-background-color has-large-font-size has-padding-top-40 alignwide","style":{"border":{"radius":"9px","width":"2px","style":"solid"},"spacing":{"padding":{"top":"12px"},"future":"spacing-kept"},"color":{"background":"#abcdef","future":"color-kept"},"typography":{"fontSize":"21px"},"future":{"keep":8}}}
                """)!.AsObject();
            if (name == "avatar")
                native["style"]!["color"]!["duotone"] = new JsonArray("#123456", "#abcdef");
            var imported = Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:" + name + " " + native.ToJsonString() + " /-->").Blocks);
            var edited = JsonNode.Parse(imported.Attrs!.Value.GetRawText())!.AsObject();
            Assert.NotNull(edited["border"]);
            Assert.NotNull(edited["borderRadius"]);
            Assert.NotNull(edited["customPaddingTop"]);
            foreach (var key in new[] { "duotone", "duotonePreset", "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "padding", "paddingTop", "paddingRight", "paddingBottom", "paddingLeft", "customPaddingTop", "customPaddingRight", "customPaddingBottom", "customPaddingLeft", "align", "textAlign", "blockWidth", "backgroundColor", "customBackgroundColor", "fontSize", "customFontSize" })
                edited.Remove(key);
            resetBlocks.Add(new Block { Type = imported.Type, Attrs = JsonSerializer.SerializeToElement(edited) });
        }
        var resetPost = await SaveAsync("Avatar Reset", "avatar-reset", firstId, new BlockTree { Blocks = resetBlocks });
        var referenceOnlySave = await users.SaveAsync(new UserDraft { UserName = "avatar-reference-only", Slug = "avatar-reference-only", DisplayName = "仅头像引用用户", Email = "avatar-reference-only@example.com", Roles = [CoreRoles.Subscriber] }, TestUsers.Password, Ct);
        Assert.False(referenceOnlySave.Vetoed, string.Join("；", referenceOnlySave.Messages));
        var referenceOnly = referenceOnlySave.User!;
        var referencePost = await SaveAsync("Avatar Reference", "avatar-reference", firstId, new BlockTree { Blocks = [Avatar(new { userId = referenceOnly.Id })] });
        var unmapped = Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:avatar {\"userId\":900123} /-->", new HtmlConvertOptions { MapAuthorId = static _ => null }).Blocks);
        Assert.Equal(-1, unmapped.Attrs!.Value.GetProperty("userId").GetInt64());

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var referenceExport = new XDocument(exported);
        var referenceAuthor = Assert.Single(referenceExport.Descendants(wp + "author"), element => element.Element(wp + "author_login")?.Value == referenceOnly.UserName);
        Assert.Equal(referenceOnly.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), referenceAuthor.Element(wp + "author_id")!.Value);
        referenceAuthor.Element(wp + "author_id")!.Value = "900123";
        var referenceItem = referenceExport.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == referencePost.Slug);
        referenceExport.Descendants("item").Where(element => element != referenceItem).Remove();
        referenceItem.Element(content + "encoded")!.Value = "<!-- wp:avatar {\"userId\":900123} /-->";
        var privateMeta = referenceItem.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks");
        privateMeta.Element(wp + "meta_value")!.Value = new BlockTree { Blocks = [Avatar(new { userId = 900123L, privatePathProbe = true })] }.ToJson();
        foreach (var privateTree in new[] { true, false })
        {
            var remappedExport = new XDocument(referenceExport);
            var remappedItem = Assert.Single(remappedExport.Descendants("item"));
            var remappedSlug = privateTree ? "avatar-reference-private" : "avatar-reference-public";
            remappedItem.Element(wp + "post_id")!.Value = "0";
            remappedItem.Element(wp + "post_name")!.Value = remappedSlug;
            if (!privateTree)
                remappedItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            using var remappedInput = new MemoryStream(Encoding.UTF8.GetBytes(remappedExport.ToString()));
            var remappedReport = await services.GetRequiredService<IWxrImporter>().ImportAsync(remappedInput, new WxrImportOptions { FallbackAuthorId = firstId, Authors = new Dictionary<string, WxrAuthorAssignment> { [referenceOnly.UserName] = new() { ExistingUserId = secondId } } }, Ct);
            Assert.Empty(remappedReport.Problems);
            Assert.Equal(1, remappedReport.Contents);
            var remappedPost = (await contents.FindAsync("post", remappedSlug, Ct))!;
            var remappedAvatar = Assert.Single(remappedPost.Body.Blocks);
            Assert.Equal(secondId, remappedAvatar.Attrs!.Value.GetProperty("userId").GetInt64());
            Assert.Equal(privateTree, remappedAvatar.GetBoolean("privatePathProbe"));
        }
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == first.Slug);
        var resetItem = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == resetPost.Slug);
        exported.Descendants("item").Where(element => element != item && element != resetItem).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:avatar ", markup, StringComparison.Ordinal);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        foreach (var runtime in new[] { "<img", "<div", "gravatar", firstUser.Email!, "data-np-avatar", "wpBindingDeclarations", "\"duotonePreset\"" })
            Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "avatar-public";
        resetItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        resetItem.Element(wp + "post_id")!.Value = "0";
        resetItem.Element(wp + "post_name")!.Value = "avatar-reset-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = firstId }, Ct);
        Assert.Equal(2, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "avatar-public", Ct))!;
        var restoredAvatar = Assert.Single(restored.Body.Blocks);
        Assert.Equal("core/avatar", restoredAvatar.Type);
        foreach (var key in new[] { "size", "isLink", "linkTarget", "align", "metadata", "future", "duotone", "wpBindingDeclarations" })
            Assert.True(restoredAvatar.Attrs!.Value.TryGetProperty(key, out var restoredValue) && JsonElement.DeepEquals(avatar.Attrs!.Value.GetProperty(key), restoredValue), key + ": " + restoredAvatar.Attrs.Value.GetRawText());
        Assert.Equal("keep", restoredAvatar.Attrs!.Value.GetProperty("style").GetProperty("color").GetProperty("future").GetString());
        var resetRestored = (await contents.FindAsync("post", "avatar-reset-public", Ct))!;
        Assert.Equal(4, resetRestored.Body.Blocks.Count);
        foreach (var block in resetRestored.Body.Blocks)
        {
            var attrs = JsonNode.Parse(block.Attrs!.Value.GetRawText())!.AsObject();
            Assert.Equal("custom-reset", attrs["className"]!.GetValue<string>());
            foreach (var key in new[] { "duotone", "duotonePreset", "border", "borderRadius", "paddingTop", "customPaddingTop", "align", "textAlign", "blockWidth", "backgroundColor", "customBackgroundColor", "fontSize", "customFontSize" })
                Assert.False(attrs.ContainsKey(key), block.Type + ": " + key + " " + attrs.ToJsonString());
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"color":{"future":"color-kept"},"spacing":{"future":"spacing-kept"},"future":{"keep":8}}"""), attrs["style"]), block.Type + ": " + attrs.ToJsonString());
        }

        async Task<Content> SaveAsync(string title, string slug, long authorId, BlockTree body)
        {
            var saved = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, AuthorId = authorId, Body = body, Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }
        async Task<string> PreviewAsync(Block block, object context, System.Security.Claims.ClaimsPrincipal principal)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context }, principal, cancellationToken: Ct);
            Assert.Equal(200, response.StatusCode);
            return ApiClient.Json(response).GetProperty("html").GetString()!;
        }
    }

    private static Block Avatar(object? attrs = null) => new() { Type = "core/avatar", Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs) };
    private static BlockRenderOptions Options(Content content, bool preview = false) => new() { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = content.Id, [BlockContextKeys.ContentType] = content.Type, [BlockContextKeys.Content] = content } };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
    private sealed class SceneServices(IServiceProvider inner, IReadOnlyDictionary<Type, object> replacements) : IServiceProvider
    {
        public object? GetService(Type type) => replacements.GetValueOrDefault(type) ?? (type == typeof(IServiceScopeFactory) || type == typeof(IHttpContextAccessor) ? null : inner.GetService(type));
    }

    /// <summary>保留真实站点数据与实现，仅计数方法入口。</summary>
    public class ReadProbe : DispatchProxy
    {
        /// <summary>真实服务。</summary>
        public object Inner { get; set; } = null!;
        /// <summary>按方法名记录调用次数。</summary>
        public Dictionary<string, int> Calls { get; } = [];
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls[targetMethod.Name] = Calls.GetValueOrDefault(targetMethod.Name) + 1;
            return targetMethod.Invoke(Inner, args);
        }
    }
}
