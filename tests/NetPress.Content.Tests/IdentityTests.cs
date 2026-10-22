using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>活动类型（投稿者也能发布）、产品类型（共用文章的能力组）、一个插件能力（启用时授予编辑）、授权钩子、用户钩子记录。</summary>
public sealed class EventsCapabilityPlugin : Plugin
{
    public const string ExportCapability = "events:export";

    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("event", t => t.Label("活动").Public("/events/{slug}").Capabilities(authors: [CoreRoles.Author, CoreRoles.Contributor], contributors: []));
        shell.ContentTypes.Add("product", t => t.Label("产品").Public("/products/{slug}").Capabilities(shareWith: "post"));
        shell.Capabilities.Add(ExportCapability, "导出活动日历", CoreRoles.Editor);
        shell.Hooks.On(UserHooks.Saved, static (e, ctx) => Record(ctx, $"user-saved:{e.User.UserName}:{(e.IsNew ? "new" : "update")}"), id: "user-saved");
        shell.Hooks.On(UserHooks.RolesChanged, static (e, ctx) => Record(ctx, $"roles:{e.User.UserName}:{string.Join("+", e.User.Roles)}"), id: "roles");
        shell.Hooks.On(UserHooks.Deleted, static (e, ctx) => Record(ctx, $"user-deleted:{e.User.UserName}:{e.ReassignedTo}"), id: "user-deleted");
        shell.Hooks.Filter(AuthHooks.UserCapabilities, static (capabilities, principal) =>
        {
            if (principal.Identity?.Name == "lucky")
            {
                capabilities.Add(ExportCapability);
            }

            return capabilities;
        }, id: "lucky");
        shell.Hooks.Filter(AuthHooks.RequiredCapabilities, static (required, args) =>
            args.ContentType == "event" && args.Operation == ContentOperation.Delete ? [.. required, ExportCapability] : required, id: "delete-event-needs-export");
    }

    public override Task OnActivatedAsync(PluginLifecycleContext context) =>
        context.Services.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Editor, [ExportCapability], context.CancellationToken);

    private static ValueTask Record(HookContext ctx, string entry)
    {
        ctx.Services.GetRequiredService<Recorder>().Add(entry);
        return ValueTask.CompletedTask;
    }
}

public sealed class CapabilityRegistryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 注册表生成内容与分类法能力按类型声明默认授予()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        var registry = site.Shell.Services.GetRequiredService<ICapabilityRegistry>();

        Assert.Equal(
            ["content:post:create", "content:post:edit", "content:post:publish", "content:post:delete", "content:post:edit_others", "content:post:delete_others", "content:post:edit_published", "content:post:read_private"],
            registry.ForContentType("post"));
        Assert.Equal(registry.ForContentType("post"), registry.ForContentType("product"));
        Assert.Null(registry.Find("content:product:edit"));
        Assert.Empty(registry.ForContentType("nope"));

        Assert.Equal(["administrator", "editor", "author", "contributor"], registry.Find("content:post:create")!.DefaultRoles);
        Assert.Equal(["administrator", "editor", "author"], registry.Find("content:post:publish")!.DefaultRoles);
        Assert.Equal(["administrator", "editor"], registry.Find("content:post:edit_others")!.DefaultRoles);
        Assert.Equal(["administrator", "editor"], registry.Find("content:page:create")!.DefaultRoles);
        Assert.Equal(["administrator", "editor", "author", "contributor"], registry.Find("content:event:publish")!.DefaultRoles);
        Assert.Equal(["administrator", "editor", "author", "contributor"], registry.Find("terms:category:assign")!.DefaultRoles);
        Assert.Equal(["administrator", "editor"], registry.Find("terms:tag:manage")!.DefaultRoles);
        Assert.Equal(["administrator"], registry.Find("html:unfiltered")!.DefaultRoles);
        Assert.Equal("netpress.posts", registry.Find("content:post:edit")!.PluginId);   // 自动生成的内容能力记在注册该类型的插件名下
        Assert.Equal("netpress", registry.Find("html:unfiltered")!.PluginId);

        var export = registry.Find(EventsCapabilityPlugin.ExportCapability)!;
        Assert.Equal(["editor"], export.DefaultRoles);
        Assert.Equal("导出活动日历", export.Description);
        Assert.NotEqual("netpress", export.PluginId);
        Assert.False(registry.Contains("nope:x"));
        Assert.Throws<InvalidOperationException>(() => registry.Add("late:cap", "晚了"));
    }
}

public sealed class RoleDirectoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 核心角色按注册表默认授予插件启用时授予自己的能力()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        var registry = site.Shell.Services.GetRequiredService<ICapabilityRegistry>();
        await using var scope = site.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IRoleDirectory>();

        var all = await roles.AllAsync(Ct);
        Assert.Equal(["administrator", "editor", "author", "contributor", "subscriber"], all.Select(static r => r.Name));
        Assert.All(all, static r => Assert.True(r.IsCore));
        Assert.Equal("管理员", all[0].Label);
        Assert.Equal(registry.All.Select(static c => c.Name).Order(StringComparer.Ordinal), all[0].Capabilities);

        var editor = all[1];
        Assert.Contains("content:post:edit_others", editor.Capabilities);
        Assert.Contains("content:page:create", editor.Capabilities);
        Assert.Contains(EventsCapabilityPlugin.ExportCapability, editor.Capabilities);
        Assert.DoesNotContain("html:unfiltered", editor.Capabilities);
        Assert.DoesNotContain("users:create", editor.Capabilities);

        var author = all[2];
        Assert.Contains("content:post:publish", author.Capabilities);
        Assert.Contains("media:upload", author.Capabilities);
        Assert.DoesNotContain("content:page:create", author.Capabilities);
        Assert.DoesNotContain("content:post:edit_others", author.Capabilities);

        var contributor = all[3];
        Assert.Contains("content:post:create", contributor.Capabilities);
        Assert.DoesNotContain("content:post:publish", contributor.Capabilities);
        Assert.Contains("content:event:publish", contributor.Capabilities);
        Assert.Empty(all[4].Capabilities);

        // 自定义角色：建、授予、收回、删
        var reviewer = await roles.CreateAsync("reviewer", "审稿人", ["content:post:edit_others"], Ct);
        Assert.Equal(["content:post:edit_others"], reviewer.Capabilities);
        reviewer = await roles.GrantAsync("reviewer", ["content:post:publish", "content:post:edit_others", "not:registered"], Ct);
        Assert.Equal(["content:post:edit_others", "content:post:publish", "not:registered"], reviewer.Capabilities);
        reviewer = await roles.RevokeAsync("reviewer", ["content:post:publish", "nothing"], Ct);
        Assert.Equal(["content:post:edit_others", "not:registered"], reviewer.Capabilities);
        Assert.Equal(reviewer.Capabilities, (await roles.FindAsync("reviewer", Ct))!.Capabilities);
        await Assert.ThrowsAsync<ArgumentException>(() => roles.CreateAsync("reviewer", "再来", null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => roles.CreateAsync("Bad Name", "x", null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => roles.GrantAsync("reviewer", ["BAD CAP"], Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => roles.GrantAsync("nope", ["content:post:edit"], Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roles.DeleteAsync("editor", Ct));
        Assert.True(await roles.DeleteAsync("reviewer", Ct));
        Assert.False(await roles.DeleteAsync("reviewer", Ct));
        Assert.Null(await roles.FindAsync("reviewer", Ct));
    }
}

public sealed class UserDirectoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 创建用户校验登录名邮箱密码slug唯一角色缺省订阅者()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();

        var alice = (await users.SaveAsync(new UserDraft { UserName = " Alice ", Email = "alice@example.com", DisplayName = "爱丽丝", Bio = " 写代码 " }, "secret-pass-1", Ct)).User!;
        Assert.True(alice.Id > 0);
        Assert.Equal("Alice", alice.UserName);
        Assert.Equal("爱丽丝", alice.DisplayName);
        Assert.Equal("爱丽丝", alice.Slug);
        Assert.Equal("写代码", alice.Bio);
        Assert.Equal(["subscriber"], alice.Roles);
        Assert.False(alice.IsLockedOut);
        Assert.Equal(0, alice.Version);
        Assert.Equal(["user-saved:Alice:new"], factory.Recorder.Events);

        Assert.Equal(alice, await users.GetAsync(alice.Id, Ct));
        Assert.Equal(alice, await users.FindByNameAsync("alice", Ct));
        Assert.Equal(alice, await users.FindByEmailAsync("ALICE@example.com", Ct));
        Assert.Equal(alice, await users.FindBySlugAsync("爱丽丝", Ct));
        Assert.Null(await users.FindByNameAsync("bob", Ct));
        Assert.Null(await users.GetAsync(9999, Ct));

        // 校验
        var duplicateName = await users.SaveAsync(new UserDraft { UserName = "alice", Email = "other@example.com" }, "secret-pass-1", Ct);
        Assert.True(duplicateName.Vetoed);
        Assert.Contains(duplicateName.Messages, static m => m.Contains("alice", StringComparison.OrdinalIgnoreCase));
        var duplicateEmail = await users.SaveAsync(new UserDraft { UserName = "alice2", Email = "alice@example.com" }, "secret-pass-1", Ct);
        Assert.True(duplicateEmail.Vetoed);
        var weak = await users.SaveAsync(new UserDraft { UserName = "bob", Email = "bob@example.com" }, "short", Ct);
        Assert.Contains(weak.Messages, static m => m.Contains('8', StringComparison.Ordinal));
        var invalid = await users.SaveAsync(new UserDraft { UserName = "", Email = "not-an-email", Roles = ["boss"] }, null, Ct);
        Assert.Equal(["登录名不能为空", "邮箱不合法", "新用户必须设置密码", "角色 boss 不存在"], invalid.Messages);
        Assert.Equal(["user-saved:Alice:new"], factory.Recorder.Events);

        // 同显示名的第二个用户 slug 加后缀；指定角色
        var alice2 = (await users.SaveAsync(new UserDraft { UserName = "alice-two", Email = "alice2@example.com", DisplayName = "爱丽丝", Roles = ["author", "editor"] }, "secret-pass-2", Ct)).User!;
        Assert.Equal("爱丽丝-2", alice2.Slug);
        Assert.Equal(["author", "editor"], alice2.Roles);

        // 密码
        Assert.Equal(alice, await users.CheckPasswordAsync("Alice", "secret-pass-1", Ct));
        Assert.Equal(alice, await users.CheckPasswordAsync("alice@example.com", "secret-pass-1", Ct));
        Assert.Null(await users.CheckPasswordAsync("Alice", "wrong-pass-1", Ct));
        Assert.Null(await users.CheckPasswordAsync("nobody", "secret-pass-1", Ct));
        Assert.True((await users.SetPasswordAsync(alice.Id, "tiny", Ct)).Vetoed);
        Assert.False((await users.SetPasswordAsync(alice.Id, "new-secret-9", Ct)).Vetoed);
        Assert.Null(await users.CheckPasswordAsync("Alice", "secret-pass-1", Ct));
        Assert.NotNull(await users.CheckPasswordAsync("Alice", "new-secret-9", Ct));

        // 修改资料与角色；并发
        factory.Recorder.Clear();
        var renamed = (await users.SaveAsync(alice.ToDraft() with { DisplayName = "Alice Liddell", Email = "alice@liddell.example", Roles = ["author"] }, null, Ct)).User!;
        Assert.Equal("Alice Liddell", renamed.DisplayName);
        Assert.Equal("爱丽丝", renamed.Slug);
        Assert.Equal("alice@liddell.example", renamed.Email);
        Assert.Equal(["author"], renamed.Roles);
        Assert.Equal(1, renamed.Version);
        Assert.Equal(["user-saved:Alice:update", "roles:Alice:author"], factory.Recorder.Events);
        await Assert.ThrowsAsync<UserConflictException>(() => users.SaveAsync(alice.ToDraft() with { DisplayName = "过时" }, null, Ct));
        await Assert.ThrowsAsync<UserNotFoundException>(() => users.SaveAsync(new UserDraft { Id = 9999, UserName = "x", Email = "x@example.com" }, null, Ct));

        factory.Recorder.Clear();
        var promoted = (await users.SetRolesAsync(alice.Id, ["editor", "author", "editor"], Ct)).User!;
        Assert.Equal(["author", "editor"], promoted.Roles);
        Assert.Equal(["roles:Alice:author+editor"], factory.Recorder.Events);
        Assert.Equal(["角色 nope 不存在"], (await users.SetRolesAsync(alice.Id, ["nope"], Ct)).Messages);
        Assert.Empty((await users.SetRolesAsync(alice.Id, [], Ct)).User!.Roles);

        // 查询
        Assert.Equal(["Alice Liddell", "爱丽丝"], (await users.QueryAsync(new UserQuery(), Ct)).Items.Select(static u => u.DisplayName));
        Assert.Equal(["alice-two"], (await users.QueryAsync(new UserQuery { Role = "editor" }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(["alice-two"], (await users.QueryAsync(new UserQuery { Search = "alice2@" }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(1, (await users.QueryAsync(new UserQuery { Search = "爱丽丝" }, Ct)).Total);
        Assert.Equal(["alice-two", "Alice"], (await users.QueryAsync(new UserQuery { Order = UserOrder.CreatedDescending }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(2, (await users.ForIdsAsync([alice.Id, alice2.Id, 9999], Ct)).Count);

        // 删除：内容转给别人
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var post = (await contents.SaveAsync(new ContentDraft("post") { Title = "文", AuthorId = alice2.Id }, Ct)).Content!;
        factory.Recorder.Clear();
        await Assert.ThrowsAsync<UserNotFoundException>(() => users.DeleteAsync(alice2.Id, 9999, Ct));
        Assert.True(await users.DeleteAsync(alice2.Id, alice.Id, Ct));
        Assert.False(await users.DeleteAsync(alice2.Id, null, Ct));
        Assert.Null(await users.GetAsync(alice2.Id, Ct));
        Assert.Equal(alice.Id, (await contents.GetAsync(post.Id, Ct))!.AuthorId);
        Assert.Equal([$"user-deleted:alice-two:{alice.Id}"], factory.Recorder.Events);
    }
}

public sealed class AuthorizationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 能力判定与内容资源授权矩阵()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var checker = scope.ServiceProvider.GetRequiredService<ICapabilityChecker>();
        var auth = scope.ServiceProvider.GetRequiredService<IContentAuthorizer>();

        async Task<ClaimsPrincipal> Create(string name, string role)
        {
            var result = await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.com", Roles = [role] }, "secret-pass-1", Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return NetPressClaims.ForUser(result.User!.Id, name);
        }

        var admin = await Create("admin", CoreRoles.Administrator);
        var editor = await Create("editor", CoreRoles.Editor);
        var author = await Create("author", CoreRoles.Author);
        var contributor = await Create("contributor", CoreRoles.Contributor);
        var subscriber = await Create("subscriber", CoreRoles.Subscriber);
        var anonymous = NetPressClaims.Anonymous;
        var system = NetPressClaims.SystemPrincipal;
        var lucky = NetPressClaims.ForUser(subscriber.GetUserId()!.Value, "lucky");

        // 能力集合
        var adminCaps = await checker.CapabilitiesAsync(admin, Ct);
        Assert.Contains("html:unfiltered", adminCaps);
        Assert.Contains(EventsCapabilityPlugin.ExportCapability, adminCaps);
        Assert.Equal(adminCaps.Count, (await checker.CapabilitiesAsync(system, Ct)).Count);
        Assert.Empty(await checker.CapabilitiesAsync(anonymous, Ct));
        Assert.Empty(await checker.CapabilitiesAsync(subscriber, Ct));
        Assert.True(await checker.HasAsync(editor, EventsCapabilityPlugin.ExportCapability, Ct));
        Assert.False(await checker.HasAsync(author, EventsCapabilityPlugin.ExportCapability, Ct));
        Assert.True(await checker.HasAsync(lucky, EventsCapabilityPlugin.ExportCapability, Ct));
        Assert.True(await checker.HasAllAsync(author, ["content:post:create", "content:post:publish"], Ct));
        Assert.False(await checker.HasAllAsync(author, ["content:post:create", "content:post:edit_others"], Ct));
        Assert.True(await checker.HasAllAsync(anonymous, [], Ct));

        // 内容
        async Task<Content> Save(string type, ClaimsPrincipal owner, string status) =>
            (await contents.SaveAsync(new ContentDraft(type) { Title = $"{type}-{owner.Identity!.Name}-{status}", Status = status, AuthorId = owner.GetUserId() }, Ct)).Content!;

        var authorDraft = await Save("post", author, ContentStatus.Draft);
        var authorPublished = await Save("post", author, ContentStatus.Published);
        var editorDraft = await Save("post", editor, ContentStatus.Draft);
        var editorPublished = await Save("post", editor, ContentStatus.Published);
        var editorPrivate = await Save("post", editor, ContentStatus.Private);
        var contributorDraft = await Save("post", contributor, ContentStatus.Draft);
        var contributorPublished = await Save("post", contributor, ContentStatus.Published);
        var adminPage = await Save("page", admin, ContentStatus.Published);
        var authorEvent = await Save("event", author, ContentStatus.Published);
        var authorProduct = await Save("product", author, ContentStatus.Draft);

        // 作者：自己的随便改，别人的不行；已发布的自己的能改（有 edit_published）
        Assert.True(await auth.CanAsync(author, ContentOperation.Edit, authorDraft, Ct));
        Assert.True(await auth.CanAsync(author, ContentOperation.Edit, authorPublished, Ct));
        Assert.True(await auth.CanAsync(author, ContentOperation.Publish, authorDraft, Ct));
        Assert.True(await auth.CanAsync(author, ContentOperation.Delete, authorPublished, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Edit, editorDraft, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Publish, editorDraft, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Delete, editorPublished, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Read, editorDraft, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Read, editorPrivate, Ct));
        Assert.True(await auth.CanAsync(author, ContentOperation.Read, editorPublished, Ct));
        Assert.True(await auth.CanCreateAsync(author, "post", Ct));
        Assert.True(await auth.CanCreateAsync(author, "product", Ct));
        Assert.True(await auth.CanAsync(author, ContentOperation.Edit, authorProduct, Ct));
        Assert.False(await auth.CanCreateAsync(author, "page", Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Edit, adminPage, Ct));
        Assert.Equal(["content:post:edit_others", "content:post:edit_published"], auth.RequiredCapabilities(author, ContentOperation.Edit, "post", editorPublished));
        Assert.Equal(["content:post:read_private"], auth.RequiredCapabilities(author, ContentOperation.Read, "post", editorPrivate));
        Assert.Empty(auth.RequiredCapabilities(anonymous, ContentOperation.Read, "post", editorPublished));

        // 投稿者：能写自己的草稿，不能发布，不能改自己已发布的
        Assert.True(await auth.CanAsync(contributor, ContentOperation.Edit, contributorDraft, Ct));
        Assert.True(await auth.CanCreateAsync(contributor, "post", Ct));
        Assert.False(await auth.CanAsync(contributor, ContentOperation.Publish, contributorDraft, Ct));
        Assert.False(await auth.CanAsync(contributor, ContentOperation.Edit, contributorPublished, Ct));
        Assert.True(await auth.CanAsync(contributor, ContentOperation.Delete, contributorDraft, Ct));
        Assert.False(await auth.CanAsync(contributor, ContentOperation.Delete, contributorPublished, Ct));

        // 编辑：别人的也行，私有的能读，页面能建；活动的删除经钩子多要一个能力（编辑有）
        Assert.True(await auth.CanAsync(editor, ContentOperation.Edit, authorPublished, Ct));
        Assert.True(await auth.CanAsync(editor, ContentOperation.Delete, authorPublished, Ct));
        Assert.True(await auth.CanAsync(editor, ContentOperation.Publish, authorDraft, Ct));
        Assert.True(await auth.CanAsync(editor, ContentOperation.Read, editorPrivate, Ct));
        Assert.True(await auth.CanCreateAsync(editor, "page", Ct));
        Assert.True(await auth.CanAsync(editor, ContentOperation.Delete, authorEvent, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Delete, authorEvent, Ct));
        Assert.Equal(["content:event:delete", "content:event:edit_published", EventsCapabilityPlugin.ExportCapability], auth.RequiredCapabilities(author, ContentOperation.Delete, "event", authorEvent));

        // 订阅者与匿名：只能读已发布的；管理员与系统身份：全部
        Assert.False(await auth.CanAsync(subscriber, ContentOperation.Edit, contributorDraft, Ct));
        Assert.False(await auth.CanCreateAsync(subscriber, "post", Ct));
        Assert.True(await auth.CanAsync(subscriber, ContentOperation.Read, editorPublished, Ct));
        Assert.True(await auth.CanAsync(anonymous, ContentOperation.Read, editorPublished, Ct));
        Assert.False(await auth.CanAsync(anonymous, ContentOperation.Read, editorDraft, Ct));
        Assert.False(await auth.CanCreateAsync(anonymous, "post", Ct));
        Assert.True(await auth.CanAsync(admin, ContentOperation.Delete, editorPublished, Ct));
        Assert.True(await auth.CanAsync(admin, ContentOperation.Read, editorPrivate, Ct));
        Assert.True(await auth.CanCreateAsync(admin, "page", Ct));
        Assert.True(await auth.CanAsync(system, ContentOperation.Delete, editorPublished, Ct));
        Assert.True(await auth.CanCreateAsync(system, "page", Ct));

        // 当前用户：没有 HTTP 上下文时是系统身份
        var current = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        Assert.True(current.IsAuthenticated);
        Assert.True(current.Principal.IsSystem());
        Assert.Null(current.Id);
        Assert.Null(await current.GetUserAsync(Ct));
    }
}

public sealed class AuthorArchiveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 作者归档当前用户与can过滤器()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        User zhang;
        User li;
        await using (var scope = site.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            zhang = (await users.SaveAsync(new UserDraft { UserName = "zhang", Email = "zhang@example.com", DisplayName = "张三", Slug = "zhang", Bio = "写字的", Roles = [CoreRoles.Author] }, "secret-pass-1", Ct)).User!;
            li = (await users.SaveAsync(new UserDraft { UserName = "li", Email = "li@example.com", DisplayName = "李四", Roles = [CoreRoles.Editor] }, "secret-pass-1", Ct)).User!;
            for (var i = 1; i <= 11; i++)
            {
                _ = await contents.SaveAsync(new ContentDraft("post") { Title = $"Z{i}", Status = ContentStatus.Published, AuthorId = zhang.Id }, Ct);
            }

            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "李四的", Status = ContentStatus.Published, AuthorId = li.Id }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "张三的草稿", Status = ContentStatus.Draft, AuthorId = zhang.Id }, Ct);
        }

        var archive = await site.SendAsync("/author/zhang", Ct);
        Assert.Equal(200, archive.StatusCode);
        Assert.Contains("<title>张三 · NetPress</title>", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<body class=\"archive author author-zhang\">", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"page-title\">张三</h1>", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<p class=\"author-bio\">写字的</p>", archive.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/z11\"", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("李四的", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("草稿", archive.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/author/zhang/page/2\"", archive.Body, StringComparison.Ordinal);
        Assert.Contains("resolved:AuthorArchive:ok", factory.Recorder.Events);
        Assert.Equal(200, (await site.SendAsync("/author/zhang/page/2", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/author/nobody", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/author/zhang/page/3", Ct)).StatusCode);
        Assert.Contains("resolved:AuthorArchive:404", factory.Recorder.Events);

        // 单页：作者信息与编辑链接（can 过滤器按当前访客判定）
        var anonymous = await site.SendAsync("/z1", Ct);
        Assert.Equal(200, anonymous.StatusCode);
        Assert.Contains("<a class=\"author-link\" href=\"/author/zhang\">张三</a>", anonymous.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("edit-link", anonymous.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("user-name", anonymous.Body, StringComparison.Ordinal);

        var asZhang = await site.SendAsync("/z1", NetPressClaims.ForUser(zhang.Id, "zhang"), Ct);
        Assert.Contains("<a class=\"edit-link\"", asZhang.Body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"user-name\">张三</span>", asZhang.Body, StringComparison.Ordinal);

        var asLi = await site.SendAsync("/z1", NetPressClaims.ForUser(li.Id, "li"), Ct);
        Assert.Contains("<a class=\"edit-link\"", asLi.Body, StringComparison.Ordinal);   // 编辑能改别人已发布的

        var subscriber = await site.SendAsync("/z1", NetPressClaims.ForUser(9999, "ghost"), Ct);
        Assert.DoesNotContain("edit-link", subscriber.Body, StringComparison.Ordinal);
    }
}
