using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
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
        shell.Hooks.FilterAsync(ContentHooks.FeaturedImage.For("post"), static (image, ctx, _) =>
        {
            if (ctx.Content.Slug == "hook-watermark" && image is not null)
            {
                ctx.AddCacheTag("plugin:watermark");
                return ValueTask.FromResult<FeaturedImage?>(image with { Url = image.Url + "?wm=1" });
            }

            if (ctx.Content.Slug == "hook-fallback" && image is null)
            {
                ctx.AddCacheTag("plugin:fallback");
                return ValueTask.FromResult<FeaturedImage?>(new FeaturedImage
                {
                    Url = "https://cdn.example.com/fallback.png",
                    Alt = "默认封面",
                });
            }

            if (ctx.Content.Slug == "hook-unsafe")
            {
                return ValueTask.FromResult<FeaturedImage?>(new FeaturedImage
                {
                    Url = "javascript:alert(1)",
                    Alt = "bad",
                });
            }

            return ValueTask.FromResult(image);
        }, id: "featured-image-policy");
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

        // 匿名访客（设一个没有身份的 HTTP 上下文）：待审核；访客要有名字与邮箱；页面默认关闭评论；草稿不能评论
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
            Assert.Equal(["这条内容已关闭评论"], (await comments.SaveAsync(new CommentDraft(page.Id) { AuthorName = "甲", AuthorEmail = "a@example.com", Body = "x" }, Ct)).Messages);
            Assert.Equal(["内容未发布，不能评论"], (await comments.SaveAsync(new CommentDraft(draft.Id) { AuthorName = "甲", AuthorEmail = "a@example.com", Body = "x" }, Ct)).Messages);
            Assert.Equal(["邮箱不合法"], (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "甲", AuthorEmail = "nope", Body = "x" }, Ct)).Messages);
            await Assert.ThrowsAsync<ContentNotFoundException>(() => comments.SaveAsync(new CommentDraft(9999) { AuthorName = "甲", AuthorEmail = "a@example.com", Body = "x" }, Ct));

            var guest = (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = " 甲 ", AuthorEmail = "a@example.com", Body = "好文<script>x()</script><b onclick=\"y()\">赞</b>", IpAddress = "203.0.113.9" }, Ct)).Comment!;
            Assert.Equal(CommentStatus.Pending, guest.Status);
            Assert.Equal("甲", guest.AuthorName);
            Assert.Equal("好文<b>赞</b>", guest.Body);
            // 十六进制摘要可能随机包含 IP 的数字片段，只校验完整摘要格式。
            Assert.Matches("^[0-9a-f]{64}$", guest.IpHash!);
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

            // 后台删除正常评论只移入回收站。另一位作者恢复后，旧作用域不能按过时的回收站状态硬删。
            Assert.Equal(CommentStatus.Approved, (await comments.TrashOrDeleteAsync(approved.Id, Ct))!.Status);
            Assert.Equal(CommentStatus.Trashed, (await comments.GetAsync(approved.Id, Ct))!.Status);
            await using (var moderatorScope = site.CreateScope())
            {
                await moderatorScope.ServiceProvider.GetRequiredService<ICommentStore>().SetStatusAsync(approved.Id, CommentStatus.Approved, Ct);
            }
            await Assert.ThrowsAsync<ContentConflictException>(() => comments.TrashOrDeleteAsync(approved.Id, Ct));
            Assert.Equal(CommentStatus.Approved, (await comments.GetAsync(approved.Id, Ct))!.Status);
            Assert.NotNull(await comments.GetAsync(reply.Id, Ct));

            // 显式永久删除父评论：回复一并删除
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

/// <summary>
/// 菜单存储，一个站点上走完：校验、保存与解析、位置独占、前台渲染，再把同一个主导航换成带高级属性的项看清洗、往返与前台输出；
/// 接着换一个只放术语项的菜单占主导航位置，看单篇文章所属分类与术语归档的祖先分类在菜单里高亮，最后「管理位置」撞上别人刚存的菜单报冲突。
/// </summary>
public sealed class MenuStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 菜单保存解析位置独占渲染高级属性祖先高亮与位置冲突()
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
        static string Id(Menu menu, Func<MenuItem, bool> match) => menu.Items.Single(match).Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // —— 步骤：校验 ——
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

        // —— 步骤：保存、查找与解析 ——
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

        // —— 步骤：往返修改整体替换，位置被另一个菜单抢走 ——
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

        // —— 步骤：挂回主导航并渲染 ——
        // 页脚菜单抢位置时它的行也改了，版本号已涨；首页与关于页
        var current = (await menus.GetAsync(saved.Id, Ct))!;
        Assert.Equal(2, current.Version);
        var restored = await menus.SaveAsync(saved.ToDraft() with { Version = current.Version, Locations = ["primary"] }, Ct);
        Assert.False(restored.Vetoed, string.Join("；", restored.Messages));
        Assert.Equal(6, restored.Menu!.Items.Count);
        // 前台照 WordPress Walker_Nav_Menu：li 带 id 与 type / object 类，分组标题是没有 href 的 <a>
        var a = Id(restored.Menu, i => i.Kind == MenuItemKinds.Content && i.TargetId == about.Id);
        var more = Id(restored.Menu, static i => i.Label == "更多");
        var t = Id(restored.Menu, static i => i.Kind == MenuItemKinds.Term);
        var s = Id(restored.Menu, static i => i.Label == "搜索");
        var o = Id(restored.Menu, static i => i.Label == "官网");
        var home = await site.SendAsync("/", Ct);
        Assert.Contains(
            "<nav class=\"np-menu np-menu-primary\" aria-label=\"主导航\" data-menu=\"primary\"><ul class=\"menu\">"
            + $"<li id=\"menu-item-{a}\" class=\"menu-item menu-item-type-post_type menu-item-object-page menu-item-{a}\"><a href=\"/about\">关于</a></li>"
            + $"<li id=\"menu-item-{more}\" class=\"menu-item menu-item-type-custom menu-item-object-custom menu-item-has-children menu-item-{more}\"><a>更多</a><ul class=\"sub-menu\">"
            + $"<li id=\"menu-item-{t}\" class=\"menu-item menu-item-type-taxonomy menu-item-object-category menu-item-{t}\"><a href=\"/category/tech\">技术</a></li>"
            + $"<li id=\"menu-item-{s}\" class=\"menu-item menu-item-type-custom menu-item-object-custom menu-item-{s}\"><a href=\"/search\">搜索</a></li>"
            + $"<li id=\"menu-item-{o}\" class=\"menu-item menu-item-type-custom menu-item-object-custom menu-item-{o}\"><a href=\"https://example.com/\">官网</a></li></ul></li></ul></nav>",
            home.Body,
            StringComparison.Ordinal);
        Assert.DoesNotContain("看不见", home.Body, StringComparison.Ordinal);
        var aboutPage = await site.SendAsync("/about", Ct);
        Assert.Contains($"<li id=\"menu-item-{a}\" class=\"menu-item menu-item-type-post_type menu-item-object-page current-menu-item menu-item-{a}\"><a href=\"/about\" aria-current=\"page\">关于</a></li>", aboutPage.Body, StringComparison.Ordinal);
        Assert.Contains("<nav class=\"np-menu np-menu-footer\" aria-label=\"页脚链接\" data-menu=\"footer\"></nav>", home.Body + aboutPage.Body, StringComparison.Ordinal);

        // —— 步骤：高级属性超长按清洗后的长度算 ——
        var privacy = (await contents.SaveAsync(new ContentDraft("page") { Title = "隐私政策", Slug = "privacy", Status = ContentStatus.Published }, Ct)).Content!;
        await scope.ServiceProvider.GetRequiredService<NetPress.Settings.ISiteOptions>().SavePrivacyAsync(new NetPress.Settings.PrivacySettings { PolicyPageId = privacy.Id }, Ct);

        // 各给一句中文原因；不合法的字符剥掉后不超长就放行
        var tooLong = await menus.SaveAsync(new MenuDraft
        {
            Name = "超长",
            Items =
            [
                new MenuItemDraft(MenuItemKinds.Url)
                {
                    Label = "搜索",
                    Url = "/search",
                    TitleAttribute = new string('题', 201),
                    CssClasses = new string('c', 501),
                    Rel = new string('r', 201),
                    Description = new string('述', 1001),
                },

                // 内容项、术语项通常不填标签：报错时用目标 ID 指明是哪一项
                new MenuItemDraft(MenuItemKinds.Content) { TargetId = about.Id, TitleAttribute = new string('题', 201) },
                new MenuItemDraft(MenuItemKinds.Term) { TargetId = tech.Id, Rel = new string('r', 201) },
            ],
        }, Ct);
        Assert.Equal(
            [
                "菜单项「搜索」的 title 属性最长 200 个字符", "菜单项「搜索」的 CSS 类最长 500 个字符", "菜单项「搜索」的链接关系（XFN）最长 200 个字符", "菜单项「搜索」的描述最长 1000 个字符",
                $"菜单项「内容 #{about.Id}」的 title 属性最长 200 个字符", $"菜单项「术语 #{tech.Id}」的链接关系（XFN）最长 200 个字符",
            ],
            tooLong.Messages);
        Assert.False((await menus.SaveAsync(new MenuDraft { Name = "剥掉", Items = [new MenuItemDraft(MenuItemKinds.Url) { Label = "x", Url = "/x", CssClasses = "a" + new string('!', 600) }] }, Ct)).Vetoed);

        // —— 步骤：主导航换成带高级属性的项，清洗与往返 ——
        var advanced = (await menus.SaveAsync(restored.Menu.ToDraft() with
        {
            Items =
            [
                new MenuItemDraft(MenuItemKinds.Url) { Label = "首页", Url = "/" },
                new MenuItemDraft(MenuItemKinds.Custom)
                {
                    Label = "更多",
                    CssClasses = "menu-item more",
                    Children =
                    [
                        new MenuItemDraft(MenuItemKinds.Custom)
                        {
                            Label = "公司",
                            Children = [new MenuItemDraft(MenuItemKinds.Content) { TargetId = about.Id, TitleAttribute = " 关于 " }],
                        },
                        new MenuItemDraft(MenuItemKinds.Term) { TargetId = tech.Id, Description = " 第一行\r\n第二行\u0007 " },
                    ],
                },
                new MenuItemDraft(MenuItemKinds.Url)
                {
                    Label = "搜索",
                    Url = "/search",
                    TitleAttribute = " 站内\n搜索\u0001 ",
                    OpenInNewTab = true,
                    CssClasses = "  nav-a  bad!class nav-a %41ok  ",
                    Rel = "nofollow\tfriend  nofollow",
                },
                new MenuItemDraft(MenuItemKinds.Content) { TargetId = privacy.Id, Rel = "me" },
            ],
        }, Ct)).Menu!;

        // 清洗：类与 XFN 按空白拆、只留 [A-Za-z0-9_-]（%xx 先去掉）、去重；title 一行；描述保留换行、去控制字符
        var search = advanced.Items.Single(static i => i.Label == "搜索");
        Assert.Equal("站内 搜索", search.TitleAttribute);
        Assert.True(search.OpenInNewTab);
        Assert.Equal("nav-a badclass ok", search.CssClasses);
        Assert.Equal("nofollow friend", search.Rel);
        Assert.Equal("第一行\n第二行", advanced.Items.Single(static i => i.Kind == MenuItemKinds.Term).Description);
        Assert.Equal("关于", advanced.Items.Single(i => i.Kind == MenuItemKinds.Content && i.TargetId == about.Id).TitleAttribute);

        // ToDraft 往返不丢（REST 改名、CLI 加项、后台「添加至菜单」都走它）
        var again = (await menus.SaveAsync(advanced.ToDraft(), Ct)).Menu!;
        Assert.Equal(advanced.Items, again.Items);

        // 解析：内容项给内容类型名、术语项给分类法名，其余没有
        var resolvedAdvanced = await menus.ResolveAsync("primary", Ct);
        Assert.Null(resolvedAdvanced[0].ObjectName);
        Assert.Equal("page", resolvedAdvanced[1].Children[0].Children[0].ObjectName);
        Assert.Equal("category", resolvedAdvanced[1].Children[1].ObjectName);

        // —— 步骤：前台输出高级属性 ——
        // 关于页：公司是直接父项（current-menu-ancestor + current-menu-parent），更多只是祖先；title 和标签相同不出；
        // 新标签页只出 target（不自动加 noopener）；指向隐私政策页的加 menu-item-privacy-policy 与 rel privacy-policy；描述不输出
        var homeId = Id(again, static i => i.Label == "首页");
        var moreId = Id(again, static i => i.Label == "更多");
        var companyId = Id(again, static i => i.Label == "公司");
        var aboutId = Id(again, i => i.Kind == MenuItemKinds.Content && i.TargetId == about.Id);
        var techId = Id(again, static i => i.Kind == MenuItemKinds.Term);
        var searchId = Id(again, static i => i.Label == "搜索");
        var privacyId = Id(again, i => i.Kind == MenuItemKinds.Content && i.TargetId == privacy.Id);
        var aboutHtml = (await site.SendAsync("/about", Ct)).Body;
        Assert.Contains(
            "<ul class=\"menu\">"
            + $"<li id=\"menu-item-{homeId}\" class=\"menu-item menu-item-type-custom menu-item-object-custom menu-item-home menu-item-{homeId}\"><a href=\"/\">首页</a></li>"
            + $"<li id=\"menu-item-{moreId}\" class=\"menu-item more menu-item-type-custom menu-item-object-custom current-menu-ancestor menu-item-has-children menu-item-{moreId}\"><a>更多</a><ul class=\"sub-menu\">"
            + $"<li id=\"menu-item-{companyId}\" class=\"menu-item menu-item-type-custom menu-item-object-custom current-menu-ancestor current-menu-parent menu-item-has-children menu-item-{companyId}\"><a>公司</a><ul class=\"sub-menu\">"
            + $"<li id=\"menu-item-{aboutId}\" class=\"menu-item menu-item-type-post_type menu-item-object-page current-menu-item menu-item-{aboutId}\"><a href=\"/about\" aria-current=\"page\">关于</a></li></ul></li>"
            + $"<li id=\"menu-item-{techId}\" class=\"menu-item menu-item-type-taxonomy menu-item-object-category menu-item-{techId}\"><a href=\"/category/tech\">技术</a></li></ul></li>"
            + $"<li id=\"menu-item-{searchId}\" class=\"nav-a badclass ok menu-item menu-item-type-custom menu-item-object-custom menu-item-{searchId}\"><a href=\"/search\" title=\"站内 搜索\" target=\"_blank\" rel=\"nofollow friend\">搜索</a></li>"
            + $"<li id=\"menu-item-{privacyId}\" class=\"menu-item menu-item-type-post_type menu-item-object-page menu-item-privacy-policy menu-item-{privacyId}\"><a href=\"/privacy\" rel=\"me privacy-policy\">隐私政策</a></li>"
            + "</ul>",
            aboutHtml,
            StringComparison.Ordinal);
        Assert.DoesNotContain("第二行", aboutHtml, StringComparison.Ordinal);

        // 首页：站点首页的链接既是 menu-item-home，又是当前页；链接项的 menu-item-home 排在 current-menu-item 之后（同 WordPress）
        var homeHtml = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains($"<li id=\"menu-item-{homeId}\" class=\"menu-item menu-item-type-custom menu-item-object-custom current-menu-item menu-item-home menu-item-{homeId}\"><a href=\"/\" aria-current=\"page\">首页</a></li>", homeHtml, StringComparison.Ordinal);

        // —— 步骤：单篇文章所属分类与术语归档的祖先分类在菜单里高亮 ——
        // 换一个只放术语项的菜单占主导航位置；技术分类与关于页沿用上面建的
        var backend = (await terms.SaveAsync(new TermDraft("category") { Name = "后端", Slug = "backend", ParentId = tech.Id }, Ct)).Term!;
        var life = (await terms.SaveAsync(new TermDraft("category") { Name = "生活", Slug = "life" }, Ct)).Term!;
        var dotnet = (await terms.SaveAsync(new TermDraft("tag") { Name = "dotnet", Slug = "dotnet" }, Ct)).Term!;
        await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "你好",
            Slug = "hello",
            Status = ContentStatus.Published,
            Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [backend.Id], ["tag"] = [dotnet.Id] },
        }, Ct);
        var termMenu = (await menus.SaveAsync(new MenuDraft
        {
            Name = "分类导航",
            Locations = ["primary"],
            Items =
            [
                new MenuItemDraft(MenuItemKinds.Term) { TargetId = tech.Id, Children = [new MenuItemDraft(MenuItemKinds.Term) { TargetId = backend.Id }] },
                new MenuItemDraft(MenuItemKinds.Term) { TargetId = life.Id },
                new MenuItemDraft(MenuItemKinds.Term) { TargetId = dotnet.Id },
            ],
        }, Ct)).Menu!;
        string TermItemId(Term term) => termMenu.Items.Single(i => i.TargetId == term.Id).Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string Li(Term term, string classes) => $"<li id=\"menu-item-{TermItemId(term)}\" class=\"menu-item menu-item-type-taxonomy {classes} menu-item-{TermItemId(term)}\">";

        // 单篇文章（文章不分层）：挂着的分类是 current-menu-parent + current-post-parent，它与它的祖先分类都是 current-post-ancestor；
        // 不相干的分类、不分层的标签都不标（照 _wp_menu_item_classes_by_context）
        var single = (await site.SendAsync("/hello", Ct)).Body;
        Assert.Contains(Li(tech, "menu-item-object-category current-post-ancestor menu-item-has-children"), single, StringComparison.Ordinal);
        Assert.Contains(Li(backend, "menu-item-object-category current-post-ancestor current-menu-parent current-post-parent"), single, StringComparison.Ordinal);
        Assert.Contains(Li(life, "menu-item-object-category"), single, StringComparison.Ordinal);
        Assert.Contains(Li(dotnet, "menu-item-object-tag"), single, StringComparison.Ordinal);

        // 子分类的归档：它自己是当前项，父分类是 current-category-ancestor（又因为直接子项是当前项，也是 current-menu-ancestor / parent）
        var archive = (await site.SendAsync("/category/backend", Ct)).Body;
        Assert.Contains(Li(tech, "menu-item-object-category current-category-ancestor current-menu-ancestor current-menu-parent menu-item-has-children"), archive, StringComparison.Ordinal);
        Assert.Contains(Li(backend, "menu-item-object-category current-menu-item"), archive, StringComparison.Ordinal);
        Assert.Contains(Li(life, "menu-item-object-category"), archive, StringComparison.Ordinal);

        // 页面（分层的内容类型）：分类项都不标
        var page = (await site.SendAsync("/about", Ct)).Body;
        Assert.Contains(Li(tech, "menu-item-object-category menu-item-has-children"), page, StringComparison.Ordinal);
        Assert.Contains(Li(backend, "menu-item-object-category"), page, StringComparison.Ordinal);

        // —— 步骤：管理位置撞上别人刚存的菜单报冲突 ——
        long id;
        await using (var setup = site.CreateScope())
        {
            id = (await setup.ServiceProvider.GetRequiredService<IMenuStore>().SaveAsync(new MenuDraft { Name = "备用" }, Ct)).Menu!.Id;
        }

        // 这个作用域先把菜单行读进上下文（之后的查询沿用已跟踪的实体，版本号停在读出时），别的请求再存一次这个菜单
        await using var stale = site.CreateScope();
        _ = await stale.ServiceProvider.GetRequiredService<NetPress.Data.NetPressDbContext>().Menus.ToListAsync(Ct);
        await using (var other = site.CreateScope())
        {
            var others = other.ServiceProvider.GetRequiredService<IMenuStore>();
            Assert.False((await others.SaveAsync((await others.GetAsync(id, Ct))!.ToDraft() with { Name = "改过" }, Ct)).Vetoed);
        }

        // 版本号对不上：翻成冲突（REST 409、后台闪存「菜单刚被人改过」），而不是漏出 DbUpdateConcurrencyException
        var staleMenus = stale.ServiceProvider.GetRequiredService<IMenuStore>();
        var conflict = await Assert.ThrowsAsync<ContentConflictException>(() => staleMenus.AssignLocationsAsync(new Dictionary<string, long?>(StringComparer.Ordinal) { ["primary"] = id }, Ct));
        Assert.Equal("菜单位置刚被别人改过，请重新读取后再改", conflict.Message);

        // 过时的行已放掉：同一作用域重试就成
        Assert.Equal(id, (await staleMenus.AssignLocationsAsync(new Dictionary<string, long?>(StringComparer.Ordinal) { ["primary"] = id }, Ct))["primary"]);
        Assert.Equal(["primary"], (await staleMenus.GetAsync(id, Ct))!.Locations);
    }
}

/// <summary>媒体嗅探：按魔数识别类型；认不出的文本、默认禁止的 SVG 与从图片头读宽高。</summary>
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
    public void 认不出的文本默认禁止的SVG与从图片头读宽高()
    {
        // —— 步骤：认不出的文本与默认禁止的 SVG ——
        Assert.Null(MediaSniffer.Detect(Encoding.UTF8.GetBytes("hello, world")));
        Assert.Null(MediaSniffer.Detect([]));
        Assert.Equal(("text/vtt", "vtt"), MediaSniffer.Detect("WEBVTT\n\n"u8));
        Assert.Equal(("text/vtt", "vtt"), MediaSniffer.Detect("\uFEFFWEBVTT\r\n"u8));
        Assert.Null(MediaSniffer.Detect("WEBVTTX"u8));
        Assert.Equal(("image/svg+xml", "svg"), MediaSniffer.Detect(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\"/>")));
        Assert.Equal(("image/svg+xml", "svg"), MediaSniffer.Detect(Encoding.UTF8.GetBytes("  <svg/>")));

        // 真实 WebM 的 EBML 头。DocType 之外出现 webm，或长度被截断，都不能按视频放行。
        var webm = Convert.FromHexString("1A45DFA39F4286810142F7810142F2810442F381084282847765626D4287810242858102");
        Assert.Equal(("video/webm", "webm"), MediaSniffer.Detect(webm));
        Assert.Null(MediaSniffer.Detect(webm.AsSpan(0, 24)));
        Assert.Null(MediaSniffer.Detect(Convert.FromHexString("1A45DFA38B4282886D6174726F736B61")));
        Assert.Null(MediaSniffer.Detect(Convert.FromHexString("1A45DFA386EC847765626D")));
        Assert.Null(MediaSniffer.Detect(Convert.FromHexString("1A45DFA38A428201FFFFFFFFFFFFFF")));
        Assert.Null(MediaSniffer.Detect(Convert.FromHexString("1A45DFA3004282847765626D")));
        Assert.Null(MediaSniffer.Detect(Convert.FromHexString("1A45DFA38E4282847765626D4282847765626D")));
        Assert.Null(MediaSniffer.Detect(Convert.FromHexString("1A45DFA3894282847765626DECFF")));

        // —— 步骤：从图片头读宽高 ——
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
        var extension = JsonSerializer.SerializeToElement("插件数据");
        var previous = new ContentDraft(MediaContentType.Name) { Version = 7, Fields = new Dictionary<string, JsonElement> { ["plugin_key"] = extension } };
        var described = MediaContentType.WithDescription(previous, "描述");
        var cleared = MediaContentType.WithDescription(described, "");
        Assert.Equal(7, cleared.Version);
        Assert.Equal("插件数据", Assert.Single(cleared.Fields).Value.GetString());
        Assert.Same(described, MediaContentType.WithDescription(described, "描述"));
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

        Assert.Equal(["无法识别的文件类型"], (await library.UploadAsync(new MediaUpload { FileName = "notes.unsupported", Content = new MemoryStream(Encoding.UTF8.GetBytes("hello")) }, Ct)).Messages);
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

        // 删除：文件没了、特色图清空、引用文章版本递增且查询缓存失效、钩子触发
        var cachedBeforeDelete = await contents.QueryAsync(ContentQuery.For("post"), Ct);
        Assert.Equal(cover.Id, Assert.Single(cachedBeforeDelete.Items).FeaturedMediaId);
        var versionBeforeDelete = post.Version;
        factory.Recorder.Clear();
        Assert.True(await library.DeleteAsync(cover.Id, Ct));
        Assert.False(await library.DeleteAsync(cover.Id, Ct));
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "cover-photo.png")));
        Assert.Null(await contents.GetAsync(cover.Id, Ct));
        var postAfterDelete = (await contents.GetAsync(post.Id, Ct))!;
        Assert.Null(postAfterDelete.FeaturedMediaId);
        Assert.Equal(versionBeforeDelete + 1, postAfterDelete.Version);
        Assert.Null(Assert.Single((await contents.QueryAsync(ContentQuery.For("post"), Ct)).Items).FeaturedMediaId);
        Assert.Contains("media-deleted:2026/01/cover-photo.png", factory.Recorder.Events);
        Assert.DoesNotContain("<img", (await site.SendAsync("/with-image", Ct)).Body, StringComparison.Ordinal);

        // 直接经内容存储删 media（同 DELETE /api/v1/content/media/{id}）：版本冲突时回滚且不动文件，正常删除后文件与特色图一并清理
        var viaContent = (await library.UploadAsync(new MediaUpload { FileName = "via-content.png", Content = new MemoryStream(png) }, Ct)).Item!;
        var viaContentDisk = Path.Combine(factory.Uploads, viaContent.Path.Replace('/', Path.DirectorySeparatorChar));
        post = (await contents.SaveAsync(postAfterDelete.ToDraft() with { FeaturedMediaId = viaContent.Id }, Ct)).Content!;
        var mediaContent = (await contents.GetAsync(viaContent.Id, Ct))!;
        factory.Recorder.Clear();
        await Assert.ThrowsAsync<ContentConflictException>(() =>
            Assert.IsAssignableFrom<IVersionedContentDeletion>(contents).DeleteVersionAsync(viaContent.Id, mediaContent.Version + 99, Ct));
        Assert.True(File.Exists(viaContentDisk));
        Assert.Equal(viaContent.Id, (await contents.GetAsync(post.Id, Ct))!.FeaturedMediaId);
        Assert.DoesNotContain($"media-deleted:{viaContent.Path}", factory.Recorder.Events);

        Assert.True(await Assert.IsAssignableFrom<IVersionedContentDeletion>(contents).DeleteVersionAsync(viaContent.Id, mediaContent.Version, Ct));
        Assert.False(File.Exists(viaContentDisk));
        var afterContentDelete = (await contents.GetAsync(post.Id, Ct))!;
        Assert.Null(afterContentDelete.FeaturedMediaId);
        Assert.Equal(post.Version + 1, afterContentDelete.Version);
        Assert.Contains($"media-deleted:{viaContent.Path}", factory.Recorder.Events);

        // 外部特色图：校验互斥、非法 URL、超长 Alt、内部 media 例外，并验证模板与 4 个核心区块渲染及公共特色图钩子
        Assert.Contains("特色图不能同时指定媒体和外部图片地址", (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "互斥测试",
            FeaturedMediaId = second.Id,
            FeaturedImageUrl = "https://cdn.example.com/conflict.webp",
        }, Ct)).Messages);
        foreach (var badUrl in new[] { "javascript:alert(1)", "//evil.example.com/x.png", "data:image/png;base64,AAAA" })
        {
            Assert.Contains("外部特色图地址不合法，仅允许站内路径或 http(s) 图片地址", (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "坏地址",
                FeaturedImageUrl = badUrl,
            }, Ct)).Messages);
        }
        Assert.Contains($"特色图替代文本不能超过 {FeaturedImageLimits.MaxAltLength} 个字符", (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "超长描述",
            FeaturedImageUrl = "https://cdn.example.com/ok.webp",
            FeaturedImageAlt = new string('a', FeaturedImageLimits.MaxAltLength + 1),
        }, Ct)).Messages);
        var mediaRecord = (await contents.GetAsync(second.Id, Ct))!;
        Assert.Contains("媒体类型不支持外部特色图地址", (await contents.SaveAsync(mediaRecord.ToDraft() with
        {
            FeaturedImageUrl = "https://cdn.example.com/audio-cover.jpg",
        }, Ct)).Messages);

        var externalPost = (await contents.SaveAsync(afterContentDelete.ToDraft() with
        {
            FeaturedImageUrl = "https://cdn.example.com/hero.webp",
            FeaturedImageAlt = "外链封面",
        }, Ct)).Content!;
        Assert.Null(externalPost.FeaturedMediaId);
        Assert.Equal(("https://cdn.example.com/hero.webp", "外链封面"), (externalPost.FeaturedImageUrl, externalPost.FeaturedImageAlt));
        var externalHtml = (await site.SendAsync("/with-image", Ct)).Body;
        Assert.Contains("<img src=\"https://cdn.example.com/hero.webp\" alt=\"外链封面\" loading=\"lazy\">", externalHtml, StringComparison.Ordinal);

        // 4 个核心区块均原生解析外部特色图
        var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
        var blockOptions = new BlockRenderOptions
        {
            Context = new Dictionary<string, object?>
            {
                [BlockContextKeys.ContentId] = externalPost.Id,
                [BlockContextKeys.ContentType] = externalPost.Type,
                [BlockContextKeys.Content] = externalPost,
            },
        };
        var featuredBlockHtml = (await renderer.RenderBlockAsync(new Block { Type = "core/post-featured-image" }, blockOptions, Ct)).Html.Value;
        Assert.Contains("src=\"https://cdn.example.com/hero.webp\"", featuredBlockHtml, StringComparison.Ordinal);
        Assert.Contains("alt=\"外链封面\"", featuredBlockHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("srcset=", featuredBlockHtml, StringComparison.Ordinal);

        var coverBlockHtml = (await renderer.RenderBlockAsync(new Block
        {
            Type = "core/cover",
            Attrs = JsonSerializer.SerializeToElement(new { useFeaturedImage = true }),
        }, blockOptions, Ct)).Html.Value;
        Assert.Contains("src=\"https://cdn.example.com/hero.webp\"", coverBlockHtml, StringComparison.Ordinal);
        Assert.Contains("alt=\"外链封面\"", coverBlockHtml, StringComparison.Ordinal);

        var mediaTextHtml = (await renderer.RenderBlockAsync(new Block
        {
            Type = "core/media-text",
            Attrs = JsonSerializer.SerializeToElement(new { useFeaturedImage = true }),
        }, blockOptions, Ct)).Html.Value;
        Assert.Contains("src=\"https://cdn.example.com/hero.webp\"", mediaTextHtml, StringComparison.Ordinal);
        Assert.Contains("alt=\"外链封面\"", mediaTextHtml, StringComparison.Ordinal);

        var latestPostsHtml = (await renderer.RenderBlockAsync(new Block
        {
            Type = "core/latest-posts",
            Attrs = JsonSerializer.SerializeToElement(new { displayFeaturedImage = true, postsToShow = 5 }),
        }, new BlockRenderOptions(), Ct)).Html.Value;
        Assert.Contains("src=\"https://cdn.example.com/hero.webp\"", latestPostsHtml, StringComparison.Ordinal);

        // 公共钩子 ContentHooks.FeaturedImage：水印改图防 srcset 绕过、默认封面兜底与缓存标签透传、非法 URL 拦截
        var watermarkPost = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "水印文章",
            Slug = "hook-watermark",
            Status = ContentStatus.Published,
            FeaturedMediaId = second.Id,
        }, Ct)).Content!;
        var fallbackPost = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "兜底文章",
            Slug = "hook-fallback",
            Status = ContentStatus.Published,
        }, Ct)).Content!;
        var unsafeHookPost = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "危险钩子文章",
            Slug = "hook-unsafe",
            Status = ContentStatus.Published,
            FeaturedImageUrl = "https://cdn.example.com/original.webp",
        }, Ct)).Content!;
        var featuredResolver = scope.ServiceProvider.GetRequiredService<IFeaturedImageResolver>();
        var collectedTags = new List<string>();
        var batchResolved = await featuredResolver.ResolveManyAsync([watermarkPost, fallbackPost, unsafeHookPost], new FeaturedImageResolveOptions
        {
            AddCacheTag = collectedTags.Add,
        }, Ct);
        Assert.NotNull(batchResolved[0]);
        Assert.EndsWith("?wm=1", batchResolved[0]!.Url, StringComparison.Ordinal);
        Assert.True(batchResolved[0]!.IsUrlRewritten);
        Assert.Null(batchResolved[0]!.Sizes);
        Assert.Contains("plugin:watermark", collectedTags);
        Assert.Contains($"media:{second.Id}", collectedTags);

        Assert.NotNull(batchResolved[1]);
        Assert.Equal(("https://cdn.example.com/fallback.png", "默认封面"), (batchResolved[1]!.Url, batchResolved[1]!.Alt));
        Assert.Contains("plugin:fallback", collectedTags);
        Assert.Null(batchResolved[2]);

        var watermarkBlockHtml = (await renderer.RenderBlockAsync(new Block { Type = "core/post-featured-image" }, new BlockRenderOptions
        {
            Context = new Dictionary<string, object?>
            {
                [BlockContextKeys.ContentId] = watermarkPost.Id,
                [BlockContextKeys.ContentType] = watermarkPost.Type,
                [BlockContextKeys.Content] = watermarkPost,
            },
        }, Ct)).Html.Value;
        Assert.Contains("?wm=1\"", watermarkBlockHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("srcset=", watermarkBlockHtml, StringComparison.Ordinal);
        // 原始存储不受显示钩子污染
        Assert.Equal(second.Id, (await contents.GetAsync(watermarkPost.Id, Ct))!.FeaturedMediaId);
        Assert.Null((await contents.GetAsync(fallbackPost.Id, Ct))!.FeaturedImageUrl);

        // 重生成遇到损坏原图时抛错并保留既有派生文件与清单（不静默清空旧尺寸）
        var intact = (await library.UploadAsync(new MediaUpload { FileName = "regen-guard.png", Content = new MemoryStream(png) }, Ct)).Item!;
        var intactDisk = Path.Combine(factory.Uploads, intact.Path.Replace('/', Path.DirectorySeparatorChar));
        var fakeVariantRel = "2026/01/regen-guard-150x150.png";
        var fakeVariantDisk = Path.Combine(factory.Uploads, fakeVariantRel.Replace('/', Path.DirectorySeparatorChar));
        await File.WriteAllBytesAsync(fakeVariantDisk, png, Ct);
        await using (var dbScope = site.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<NetPress.Data.NetPressDbContext>();
            var mediaRow = await db.MediaFiles.SingleAsync(f => f.ContentId == intact.Id, Ct);
            mediaRow.Variants = $$$"""{"thumbnail":{"path":"{{{fakeVariantRel}}}","width":150,"height":150,"mimeType":"image/png"}}""";
            await db.SaveChangesAsync(Ct);
        }
        await File.WriteAllBytesAsync(intactDisk, "corrupt-image-bytes"u8.ToArray(), Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => library.RegenerateAsync(intact.Id, Ct));
        Assert.True(File.Exists(fakeVariantDisk), "重生成失败不得删除原有派生文件");
        Assert.True((await library.GetAsync(intact.Id, Ct))!.Variants.ContainsKey("thumbnail"));

        // 同站显式开启 SVG：常用图形、渐变、样式和本地引用仍可用，落盘内容与元数据只代表清洗后的字节。
        site.Shell.Services.GetRequiredService<MediaOptions>().AllowSvg = true;
        const string unsafeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 100 60" width="100" height="60" onload="alert('svg-load')">
              <title>静态图形</title><desc>保留说明</desc>
              <style>.safe{fill:url(#paint);stroke:#123456}.external{fill:url(https://svg.invalid/paint);stroke:red}</style>
              <defs><linearGradient id="paint"><stop offset="0%" stop-color="#123456"/><stop offset="100%" style="stop-color:rgb(20,40,60);stop-opacity:0.7"/></linearGradient><symbol id="shape"><circle cx="5" cy="5" r="4"/></symbol></defs>
              <g class="safe" transform="translate(2,3)"><rect width="30" height="20" fill="url(#paint)" style="opacity:0.8;filter:url(https://svg.invalid/filter)"/><path d="M 0 0 L 20 20" stroke="#abcdef"/><text x="3" y="40">图形文字</text></g>
              <use xlink:href="#shape" x="40"/><use href="https://svg.invalid/remote.svg#shape"/>
              <a href="javascript:alert('svg-link')"><text>链接文字</text></a><image href="https://svg.invalid/pixel.png"/>
              <script>alert('svg-script')</script><foreignObject><div xmlns="http://www.w3.org/1999/xhtml">危险HTML</div></foreignObject>
              <animate attributeName="href" values="javascript:alert(1)"/><rect width="2" height="2" onclick="alert('svg-click')"/>
            </svg>
            """;
        var vector = (await library.UploadAsync(new MediaUpload { FileName = "static.svg", Content = new MemoryStream(Encoding.UTF8.GetBytes(unsafeSvg)) }, Ct)).Item;
        Assert.NotNull(vector);
        Assert.Equal("image/svg+xml", vector.MimeType);
        var safeBytes = await File.ReadAllBytesAsync(Path.Combine(factory.Uploads, vector.Path.Replace('/', Path.DirectorySeparatorChar)), Ct);
        var safeSvg = Encoding.UTF8.GetString(safeBytes);
        var document = XDocument.Parse(safeSvg);
        XNamespace svg = "http://www.w3.org/2000/svg";
        Assert.Equal(svg + "svg", document.Root!.Name);
        Assert.Equal("0 0 100 60", document.Root.Attribute("viewBox")!.Value);
        Assert.Equal("静态图形", document.Root.Element(svg + "title")!.Value);
        Assert.Single(document.Descendants(svg + "linearGradient"));
        Assert.Equal(2, document.Descendants(svg + "stop").Count());
        Assert.Contains(document.Descendants(svg + "rect"), element => element.Attribute("fill")?.Value == "url(#paint)" && element.Attribute("style")?.Value == "opacity:0.8;");
        Assert.Contains(".safe{fill:url(#paint);stroke:#123456;}", document.Root.Element(svg + "style")!.Value, StringComparison.Ordinal);
        Assert.Contains(document.Descendants(svg + "use"), element => element.Attribute("href")?.Value == "#shape");
        Assert.Single(document.Descendants(svg + "path"));
        Assert.Contains("图形文字", document.Root.Value, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Descendants(), element => element.Name.LocalName is "script" or "foreignObject" or "animate");
        Assert.DoesNotContain(document.Root.DescendantsAndSelf().Attributes(), attribute => attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase));
        Assert.All(document.Descendants().Attributes("href"), attribute => Assert.StartsWith("#", attribute.Value, StringComparison.Ordinal));
        Assert.DoesNotContain("svg.invalid", safeSvg, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", safeSvg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("危险HTML", safeSvg, StringComparison.Ordinal);
        Assert.Equal(safeBytes.LongLength, vector.Size);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(safeBytes)), vector.Sha256);
        Assert.NotEqual(unsafeSvg, safeSvg);
        Assert.Equal(vector, await library.GetAsync(vector.Id, Ct));

        // 畸形 XML、DTD 和外部实体均拒绝，不创建原件或媒体记录。
        var beforeInvalid = (await library.QueryAsync(new MediaQuery(), Ct)).Total;
        string[] invalidSvgs =
        [
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><g></svg>",
            "<!DOCTYPE svg [<!ENTITY local 'not-allowed'>]><svg xmlns=\"http://www.w3.org/2000/svg\"><text>&local;</text></svg>",
            "<!DOCTYPE svg [<!ENTITY remote SYSTEM 'https://svg.invalid/entity'>]><svg xmlns=\"http://www.w3.org/2000/svg\"><text>&remote;</text></svg>",
        ];
        for (var index = 0; index < invalidSvgs.Length; index++)
        {
            var rejected = await library.UploadAsync(new MediaUpload { FileName = $"invalid-{index}.svg", Content = new MemoryStream(Encoding.UTF8.GetBytes(invalidSvgs[index])) }, Ct);
            Assert.Null(rejected.Item);
            Assert.NotEmpty(rejected.Messages);
            Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", $"invalid-{index}.svg")));
        }
        Assert.Equal(beforeInvalid, (await library.QueryAsync(new MediaQuery(), Ct)).Total);
    }
}
