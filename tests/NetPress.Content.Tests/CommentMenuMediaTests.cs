using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Menus;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>记录评论、媒体钩子；正文含「广告」的评论直接标为垃圾。</summary>
public sealed class CommentMediaRecorderPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.On(CommentHooks.Saved, static (e, ctx) => Record(ctx, $"comment-saved:{e.Comment.Id}:{(e.IsNew ? "new" : "update")}"), id: "comment-saved");
        shell.Hooks.On(CommentHooks.StatusChanged, static (e, ctx) => Record(ctx, $"comment-status:{e.Comment.Id}:{e.From ?? "-"}>{e.To}"), id: "comment-status");
        shell.Hooks.On(CommentHooks.Deleted, static (e, ctx) => Record(ctx, $"comment-deleted:{e.Id}"), id: "comment-deleted");
        shell.Hooks.Filter(CommentHooks.InitialStatus, static (status, draft) => draft.Body.Contains("广告", StringComparison.Ordinal) ? CommentStatus.Spam : status, id: "spam");
        shell.Hooks.On(MediaHooks.Uploaded, static (e, ctx) => Record(ctx, $"media-uploaded:{e.Item.Path}"), id: "media-uploaded");
        shell.Hooks.On(MediaHooks.Deleted, static (e, ctx) => Record(ctx, $"media-deleted:{e.Path}"), id: "media-deleted");
        shell.Hooks.On(MediaHooks.Uploading, static (e, _) =>
        {
            if (e.FileName.StartsWith("blocked", StringComparison.Ordinal))
            {
                e.Veto("文件名被拦");
            }

            return ValueTask.CompletedTask;
        }, id: "media-veto");
    }

    private static ValueTask Record(HookContext ctx, string entry)
    {
        ctx.Services.GetRequiredService<Recorder>().Add(entry);
        return ValueTask.CompletedTask;
    }
}

public sealed class CommentStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 评论校验初始状态审核树与计数()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentMediaRecorderPlugin)], cancellationToken: Ct);
        Content post;
        Content other;
        Content page;
        Content draft;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            post = (await contents.SaveAsync(new ContentDraft("post") { Title = "文", Status = ContentStatus.Published }, Ct)).Content!;
            other = (await contents.SaveAsync(new ContentDraft("post") { Title = "另一篇", Status = ContentStatus.Published }, Ct)).Content!;
            page = (await contents.SaveAsync(new ContentDraft("page") { Title = "页", Status = ContentStatus.Published }, Ct)).Content!;
            draft = (await contents.SaveAsync(new ContentDraft("post") { Title = "草" }, Ct)).Content!;
        }

        // 匿名访客（设一个没有身份的 HTTP 上下文）：待审核；访客要有名字与邮箱；页面不开放评论；草稿不能评论
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        long guestId;
        long spamId;
        try
        {
            await using var scope = site.CreateScope();
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var invalid = await comments.SaveAsync(new CommentDraft(post.Id) { Body = " " }, Ct);
            Assert.Equal(["访客评论必须填名字", "访客评论必须填邮箱", "评论不能为空"], invalid.Messages);
            Assert.Equal(["内容类型 page 不开放评论"], (await comments.SaveAsync(new CommentDraft(page.Id) { AuthorName = "甲", AuthorEmail = "a@example.com", Body = "x" }, Ct)).Messages);
            Assert.Equal(["内容未发布，不能评论"], (await comments.SaveAsync(new CommentDraft(draft.Id) { AuthorName = "甲", AuthorEmail = "a@example.com", Body = "x" }, Ct)).Messages);
            Assert.Equal(["邮箱不合法"], (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "甲", AuthorEmail = "nope", Body = "x" }, Ct)).Messages);
            await Assert.ThrowsAsync<ContentNotFoundException>(() => comments.SaveAsync(new CommentDraft(9999) { AuthorName = "甲", AuthorEmail = "a@example.com", Body = "x" }, Ct));

            var guest = (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = " 甲 ", AuthorEmail = "a@example.com", Body = "好文<script>x()</script><b onclick=\"y()\">赞</b>", IpAddress = "203.0.113.9" }, Ct)).Comment!;
            Assert.Equal(CommentStatus.Pending, guest.Status);
            Assert.Equal("甲", guest.AuthorName);
            Assert.Equal("好文<b>赞</b>", guest.Body);
            Assert.Equal(64, guest.IpHash!.Length);
            Assert.DoesNotContain("203", guest.IpHash, StringComparison.Ordinal);
            // 同 WordPress 的 comment_author_IP：原文也存下（后台列表显示、按 IP 搜）
            Assert.Equal("203.0.113.9", guest.AuthorIp);
            Assert.Equal(guest.Id, Assert.Single((await comments.QueryAsync(new CommentQuery { Search = "203.0.113.9" }, Ct)).Items).Id);
            Assert.Null(guest.UserId);
            guestId = guest.Id;
            Assert.Equal([$"comment-saved:{guest.Id}:new", $"comment-status:{guest.Id}:->pending"], factory.Recorder.Events);

            var spam = (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "乙", AuthorEmail = "b@example.com", Body = "广告：买它" }, Ct)).Comment!;
            Assert.Equal(CommentStatus.Spam, spam.Status);
            spamId = spam.Id;
        }
        finally
        {
            accessor.HttpContext = null;
        }

        // 系统身份（能审核评论）：直接通过；登录用户用显示名；回复
        await using (var scope = site.CreateScope())
        {
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var zhang = (await users.SaveAsync(new UserDraft { UserName = "zhang", Email = "zhang@example.com", DisplayName = "张三" }, "secret-pass-1", Ct)).User!;
            var approved = (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "无视", AuthorEmail = "ignored@example.com", UserId = zhang.Id, Body = "顶层" }, Ct)).Comment!;
            Assert.Equal(CommentStatus.Approved, approved.Status);
            Assert.Equal("张三", approved.AuthorName);
            Assert.Equal("zhang@example.com", approved.AuthorEmail);
            var reply = (await comments.SaveAsync(new CommentDraft(post.Id) { UserId = zhang.Id, Body = "回复", ParentId = approved.Id }, Ct)).Comment!;
            Assert.Equal(approved.Id, reply.ParentId);
            Assert.Equal([$"回复的评论 {reply.Id} 不存在或不属于这条内容"], (await comments.SaveAsync(new CommentDraft(other.Id) { UserId = zhang.Id, Body = "x", ParentId = reply.Id }, Ct)).Messages);
            Assert.Equal(["用户 9999 不存在"], (await comments.SaveAsync(new CommentDraft(post.Id) { UserId = 9999, Body = "x" }, Ct)).Messages);

            var tree = await comments.TreeAsync(post.Id, Ct);
            Assert.Equal([approved.Id], tree.Select(static n => n.Comment.Id));
            Assert.Equal([reply.Id], tree[0].Replies.Select(static n => n.Comment.Id));
            Assert.Equal(2, (await comments.CountsAsync([post.Id, page.Id], Ct))[post.Id]);
            Assert.False((await comments.CountsAsync([page.Id], Ct)).ContainsKey(page.Id));

            // 审核访客的评论：进树、计数 +1、钩子
            factory.Recorder.Clear();
            var moderated = await comments.SetStatusAsync(guestId, CommentStatus.Approved, Ct);
            Assert.Equal(CommentStatus.Approved, moderated.Status);
            Assert.Equal([$"comment-status:{guestId}:pending>approved"], factory.Recorder.Events);
            Assert.Equal(moderated, await comments.SetStatusAsync(guestId, CommentStatus.Approved, Ct));
            Assert.Equal(3, (await comments.CountsAsync([post.Id], Ct))[post.Id]);
            Assert.Equal([guestId, approved.Id], (await comments.TreeAsync(post.Id, Ct)).Select(static n => n.Comment.Id));
            await Assert.ThrowsAsync<ContentException>(() => comments.SetStatusAsync(guestId, "bogus", Ct));
            await Assert.ThrowsAsync<ContentNotFoundException>(() => comments.SetStatusAsync(9999, CommentStatus.Spam, Ct));

            // 查询与修改
            Assert.Equal([spamId], (await comments.QueryAsync(CommentQuery.For(post.Id).WithStatus(CommentStatus.Spam), Ct)).Items.Select(static c => c.Id));
            Assert.Equal(4, (await comments.QueryAsync(CommentQuery.For(post.Id), Ct)).Total);
            Assert.Equal([reply.Id], (await comments.QueryAsync(new CommentQuery { Search = "回复" }.WithStatus(CommentStatus.Approved) with { Order = CommentOrder.NewestFirst }, Ct)).Items.Select(static c => c.Id));
            Assert.Equal([reply.Id, approved.Id, guestId], (await comments.QueryAsync(CommentQuery.For(post.Id).WithStatus(CommentStatus.Approved, CommentStatus.Pending) with { Order = CommentOrder.NewestFirst }, Ct)).Items.Select(static c => c.Id));
            Assert.Equal([guestId, approved.Id], (await comments.QueryAsync(CommentQuery.For(post.Id).WithStatus(CommentStatus.Approved) with { TopLevel = true }, Ct)).Items.Select(static c => c.Id));
            var edited = (await comments.SaveAsync(approved.ToDraft() with { Body = "顶层（改）" }, Ct)).Comment!;
            Assert.Equal("顶层（改）", edited.Body);
            Assert.Equal(1, edited.Version);
            await Assert.ThrowsAsync<ContentConflictException>(() => comments.SaveAsync(approved.ToDraft() with { Body = "过时" }, Ct));

            // 删除父评论：回复一并删除
            factory.Recorder.Clear();
            Assert.True(await comments.DeleteAsync(approved.Id, Ct));
            Assert.False(await comments.DeleteAsync(approved.Id, Ct));
            Assert.Null(await comments.GetAsync(reply.Id, Ct));
            Assert.Equal([$"comment-deleted:{approved.Id}"], factory.Recorder.Events);
            Assert.Equal(1, (await comments.CountsAsync([post.Id], Ct))[post.Id]);
        }

        // 前台：单页渲染已通过的评论；页面类型没有评论区
        var single = await site.SendAsync("/" + Uri.EscapeDataString(post.Slug), Ct);
        Assert.Equal(200, single.StatusCode);
        Assert.Contains("<section class=\"comments\" id=\"comments\">", single.Body, StringComparison.Ordinal);
        Assert.Contains("<h2>1 条评论</h2>", single.Body, StringComparison.Ordinal);
        Assert.Contains("<div class=\"comment-body\">好文<b>赞</b></div>", single.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("广告", single.Body, StringComparison.Ordinal);
        var pageHtml = (await site.SendAsync("/" + Uri.EscapeDataString(page.Slug), Ct)).Body;
        Assert.DoesNotContain("class=\"comments\"", pageHtml, StringComparison.Ordinal);
    }
}

public sealed class MenuStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 菜单保存解析位置独占与渲染()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
        var about = (await contents.SaveAsync(new ContentDraft("page") { Title = "关于", Slug = "about", Status = ContentStatus.Published }, Ct)).Content!;
        var hidden = (await contents.SaveAsync(new ContentDraft("page") { Title = "隐藏", Slug = "hidden" }, Ct)).Content!;
        var tech = (await terms.SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech" }, Ct)).Term!;

        var invalid = await menus.SaveAsync(new MenuDraft
        {
            Name = " ",
            Locations = ["Bad Loc"],
            Items =
            [
                new MenuItemDraft("nope"),
                new MenuItemDraft(MenuItemKinds.Url) { Url = "javascript:alert(1)" },
                new MenuItemDraft(MenuItemKinds.Content),
                new MenuItemDraft(MenuItemKinds.Custom),
            ],
        }, Ct);
        Assert.Equal(
            ["菜单名字不能为空", "位置名「Bad Loc」不合法：小写字母开头，只能含小写字母、数字、连字符", "菜单项种类「nope」未知", "链接菜单项要有标签", "链接菜单项「」的地址不合法：要是站内路径或 http(s) / mailto / tel 地址", "内容菜单项要给目标 ID", "自定义菜单项要有标签"],
            invalid.Messages);

        var saved = (await menus.SaveAsync(new MenuDraft
        {
            Name = "主导航",
            Locations = ["primary"],
            Items =
            [
                new MenuItemDraft(MenuItemKinds.Content) { TargetId = about.Id },
                new MenuItemDraft(MenuItemKinds.Content) { TargetId = hidden.Id, Label = "看不见" },
                new MenuItemDraft(MenuItemKinds.Custom)
                {
                    Label = "更多",
                    Children =
                    [
                        new MenuItemDraft(MenuItemKinds.Term) { TargetId = tech.Id },
                        new MenuItemDraft(MenuItemKinds.Url) { Label = "搜索", Url = "/search" },
                        new MenuItemDraft(MenuItemKinds.Url) { Label = "官网", Url = "https://example.com/" },
                    ],
                },
            ],
        }, Ct)).Menu!;
        Assert.Equal("主导航", saved.Slug);
        Assert.Equal(["primary"], saved.Locations);
        Assert.Equal(6, saved.Items.Count);
        Assert.Equal(saved, await menus.FindAsync("主导航", Ct));
        Assert.Equal(saved, await menus.ForLocationAsync("primary", Ct));
        Assert.Null(await menus.ForLocationAsync("footer", Ct));

        var resolved = await menus.ResolveAsync("primary", Ct);
        Assert.Equal(["关于", "更多"], resolved.Select(static i => i.Label));
        Assert.Equal("/about", resolved[0].Url);
        Assert.Null(resolved[1].Url);
        Assert.Equal(["技术", "搜索", "官网"], resolved[1].Children.Select(static i => i.Label));
        Assert.Equal(["/category/tech", "/search", "https://example.com/"], resolved[1].Children.Select(static i => i.Url));
        Assert.Empty(await menus.ResolveAsync("footer", Ct));

        // 往返修改：整体替换；位置被另一个菜单抢走
        var edited = (await menus.SaveAsync(saved.ToDraft() with { Items = [.. saved.ToDraft().Items.Take(1)] }, Ct)).Menu!;
        Assert.Single(edited.Items);
        Assert.Equal(1, edited.Version);
        await Assert.ThrowsAsync<ContentConflictException>(() => menus.SaveAsync(saved.ToDraft() with { Name = "过时" }, Ct));
        var footer = (await menus.SaveAsync(new MenuDraft { Name = "页脚", Locations = ["primary", "footer"], Items = [new MenuItemDraft(MenuItemKinds.Url) { Label = "首页", Url = "/" }] }, Ct)).Menu!;
        Assert.Empty((await menus.GetAsync(edited.Id, Ct))!.Locations);
        Assert.Equal(footer.Id, (await menus.ForLocationAsync("primary", Ct))!.Id);
        Assert.Equal(["主导航", "页脚"], (await menus.AllAsync(Ct)).Select(static m => m.Name));   // 按名字（码点）排序
        Assert.True(await menus.DeleteAsync(footer.Id, Ct));
        Assert.Null(await menus.ForLocationAsync("primary", Ct));

        // 渲染：挂回主导航（页脚菜单抢位置时它的行也改了，版本号已涨），首页与关于页
        var current = (await menus.GetAsync(saved.Id, Ct))!;
        Assert.Equal(2, current.Version);
        var restored = await menus.SaveAsync(saved.ToDraft() with { Version = current.Version, Locations = ["primary"] }, Ct);
        Assert.False(restored.Vetoed, string.Join("；", restored.Messages));
        Assert.Equal(6, restored.Menu!.Items.Count);
        var home = await site.SendAsync("/", Ct);
        Assert.Contains("<nav class=\"np-menu np-menu-primary\" aria-label=\"主导航\" data-menu=\"primary\"><ul class=\"menu\"><li class=\"menu-item\"><a href=\"/about\">关于</a></li><li class=\"menu-item has-children\"><span>更多</span><ul class=\"sub-menu\"><li class=\"menu-item\"><a href=\"/category/tech\">技术</a></li><li class=\"menu-item\"><a href=\"/search\">搜索</a></li><li class=\"menu-item\"><a href=\"https://example.com/\">官网</a></li></ul></li></ul></nav>", home.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("看不见", home.Body, StringComparison.Ordinal);
        var aboutPage = await site.SendAsync("/about", Ct);
        Assert.Contains("<li class=\"menu-item current\"><a href=\"/about\" aria-current=\"page\">关于</a></li>", aboutPage.Body, StringComparison.Ordinal);
        Assert.Contains("<nav class=\"np-menu np-menu-footer\" aria-label=\"页脚链接\" data-menu=\"footer\"></nav>", home.Body + aboutPage.Body, StringComparison.Ordinal);
    }
}

public sealed class MediaSnifferTests
{
    [Theory]
    [InlineData("/9j/4AAQSkZJRg==", "image/jpeg", "jpg")]
    [InlineData("iVBORw0KGgoAAAANSUhEUg==", "image/png", "png")]
    [InlineData("R0lGODlhAQABAA==", "image/gif", "gif")]
    [InlineData("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==", "image/webp", "webp")]
    [InlineData("JVBERi0xLjQK", "application/pdf", "pdf")]
    [InlineData("UEsDBBQAAAAIAA==", "application/zip", "zip")]
    [InlineData("AAAAGGZ0eXBhdmlmAAAAAG1pZjE=", "image/avif", "avif")]
    [InlineData("AAAAGGZ0eXBpc29tAAAAAGlzb20=", "video/mp4", "mp4")]
    public void 按魔数识别类型(string base64, string mime, string extension)
    {
        var detected = MediaSniffer.Detect(Convert.FromBase64String(base64));

        Assert.Equal((mime, extension), detected);
    }

    [Fact]
    public void 认不出的文本与默认禁止的SVG()
    {
        Assert.Null(MediaSniffer.Detect(Encoding.UTF8.GetBytes("hello, world")));
        Assert.Null(MediaSniffer.Detect([]));
        Assert.Equal(("image/svg+xml", "svg"), MediaSniffer.Detect(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\"/>")));
        Assert.Equal(("image/svg+xml", "svg"), MediaSniffer.Detect(Encoding.UTF8.GetBytes("  <svg/>")));
    }

    [Fact]
    public void 从图片头读宽高()
    {
        Assert.Equal((1, 1), MediaSniffer.ReadDimensions(Convert.FromBase64String(OnePixelPng), "image/png"));
        Assert.Equal((1, 1), MediaSniffer.ReadDimensions(Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"), "image/gif"));
        Assert.Equal((320, 240), MediaSniffer.ReadDimensions(Jpeg(320, 240), "image/jpeg"));
        Assert.Null(MediaSniffer.ReadDimensions(Convert.FromBase64String("/9j/4AAQSkZJRg=="), "image/jpeg"));
        Assert.Null(MediaSniffer.ReadDimensions(Convert.FromBase64String("JVBERi0xLjQK"), "application/pdf"));
    }

    /// <summary>1×1 的 PNG。</summary>
    public const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    /// <summary>只有 SOI、APP0 与 SOF0 帧头的 JPEG 片段。</summary>
    public static byte[] Jpeg(int width, int height) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00,
        0xFF, 0xDA, 0x00, 0x02,
    ];
}

public sealed class MediaLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 上传识别类型落盘入库特色图渲染与删除()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentMediaRecorderPlugin)], cancellationToken: Ct);
        var registry = site.Shell.Services.GetRequiredService<ICapabilityRegistry>();
        Assert.Equal(8, registry.ForContentType(MediaContentType.Name).Count);
        Assert.Equal(["administrator", "editor", "author"], registry.Find("content:media:create")!.DefaultRoles);
        Assert.Equal(["thumbnail", "medium", "large"], site.Shell.Services.GetRequiredService<IImageSizeRegistry>().All.Select(static s => s.Name));

        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var png = Convert.FromBase64String(MediaSnifferTests.OnePixelPng);

        var cover = (await library.UploadAsync(new MediaUpload { FileName = @"C:\Photos\Cover Photo.JPG", Content = new MemoryStream(png), ContentType = "image/jpeg", Alt = "封面", Title = "封面图" }, Ct)).Item!;
        Assert.Equal("image/png", cover.MimeType);   // 按魔数，不信扩展名
        Assert.Equal("cover-photo.png", cover.FileName);
        Assert.Equal("2026/01/cover-photo.png", cover.Path);
        Assert.Equal("/media/2026/01/cover-photo.png", cover.Url);
        Assert.Equal("封面图", cover.Title);
        Assert.Equal("封面", cover.Alt);
        Assert.Equal((1, 1), (cover.Width, cover.Height));
        Assert.Equal(png.Length, cover.Size);
        Assert.Equal(64, cover.Sha256.Length);
        Assert.Equal("local", cover.Storage);
        Assert.True(cover.IsImage);
        Assert.True(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "cover-photo.png")));
        Assert.Equal(["media-uploaded:2026/01/cover-photo.png"], factory.Recorder.Events);
        Assert.Equal(MediaContentType.Name, (await contents.GetAsync(cover.Id, Ct))!.Type);

        var second = (await library.UploadAsync(new MediaUpload { FileName = "cover photo.png", Content = new MemoryStream(png) }, Ct)).Item!;
        Assert.Equal("2026/01/cover-photo-2.png", second.Path);
        Assert.Equal("cover photo", second.Title);

        Assert.Equal(["无法识别的文件类型"], (await library.UploadAsync(new MediaUpload { FileName = "notes.txt", Content = new MemoryStream(Encoding.UTF8.GetBytes("hello")) }, Ct)).Messages);
        Assert.Equal(["文件是空的"], (await library.UploadAsync(new MediaUpload { FileName = "empty.png", Content = new MemoryStream() }, Ct)).Messages);
        Assert.Equal(["默认不允许上传 SVG（Media:AllowSvg）"], (await library.UploadAsync(new MediaUpload { FileName = "logo.svg", Content = new MemoryStream(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")) }, Ct)).Messages);
        Assert.Equal(["文件名被拦"], (await library.UploadAsync(new MediaUpload { FileName = "blocked.png", Content = new MemoryStream(png) }, Ct)).Messages);
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "blocked.png")));

        // 读取、查询、修改
        Assert.Equal(cover, await library.GetAsync(cover.Id, Ct));
        Assert.Equal(2, (await library.ForIdsAsync([cover.Id, second.Id, 9999], Ct)).Count);
        Assert.Equal([second.Id, cover.Id], (await library.QueryAsync(new MediaQuery(), Ct)).Items.Select(static m => m.Id));
        Assert.Equal([cover.Id], (await library.QueryAsync(new MediaQuery { Search = "封面" }, Ct)).Items.Select(static m => m.Id));
        Assert.Equal(2, (await library.QueryAsync(new MediaQuery { MimePrefix = "image/" }, Ct)).Total);
        Assert.Equal(0, (await library.QueryAsync(new MediaQuery { MimePrefix = "video/" }, Ct)).Total);
        var updated = await library.UpdateAsync(cover.Id, title: "新标题", alt: "新替代", caption: "说明", cancellationToken: Ct);
        Assert.Equal(("新标题", "新替代", "说明"), (updated.Title, updated.Alt, updated.Caption));
        Assert.Equal("/media/2026/01/cover-photo.png", library.UrlFor(updated, "thumbnail"));   // 派生尺寸还没生成：回退原图

        // 特色图：校验、渲染
        Assert.Equal(["特色图 9999 不是一条媒体"], (await contents.SaveAsync(new ContentDraft("post") { Title = "x", FeaturedMediaId = 9999 }, Ct)).Messages);
        var post = (await contents.SaveAsync(new ContentDraft("post") { Title = "带图", Slug = "with-image", Status = ContentStatus.Published, FeaturedMediaId = cover.Id }, Ct)).Content!;
        Assert.Equal(cover.Id, post.FeaturedMediaId);
        Assert.Equal(post, await contents.GetAsync(post.Id, Ct));
        var html = (await site.SendAsync("/with-image", Ct)).Body;
        Assert.Contains("<img src=\"/media/2026/01/cover-photo.png\" alt=\"新替代\" width=\"1\" height=\"1\" loading=\"lazy\">", html, StringComparison.Ordinal);

        // 删除：文件没了、特色图清空、钩子
        factory.Recorder.Clear();
        Assert.True(await library.DeleteAsync(cover.Id, Ct));
        Assert.False(await library.DeleteAsync(cover.Id, Ct));
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "cover-photo.png")));
        Assert.Null(await contents.GetAsync(cover.Id, Ct));
        Assert.Null((await contents.GetAsync(post.Id, Ct))!.FeaturedMediaId);
        Assert.Contains("media-deleted:2026/01/cover-photo.png", factory.Recorder.Events);
        Assert.DoesNotContain("<img", (await site.SendAsync("/with-image", Ct)).Body, StringComparison.Ordinal);
    }
}
