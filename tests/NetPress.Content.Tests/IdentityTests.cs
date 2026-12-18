using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Identity;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>记录锁定状态变更钩子的完整载荷。</summary>
public sealed class LockoutChangeLog
{
    private readonly List<UserLockoutChanged> _events = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<UserLockoutChanged> Events
    {
        get
        {
            lock (_lock)
            {
                return [.. _events];
            }
        }
    }

    public void Add(UserLockoutChanged entry)
    {
        lock (_lock)
        {
            _events.Add(entry);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _events.Clear();
        }
    }
}

/// <summary>活动类型（投稿者也能发布）、产品类型（共用文章的能力组）、一个插件能力（启用时授予编辑）、授权钩子、用户钩子记录。</summary>
public sealed class EventsCapabilityPlugin : Plugin
{
    public const string ExportCapability = "events:export";

    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        services.AddSingleton<LockoutChangeLog>();
    }

    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("event", t => t.Label("活动").Public("/events/{slug}").Capabilities(authors: [CoreRoles.Author, CoreRoles.Contributor], contributors: []));
        shell.ContentTypes.Add("product", t => t.Label("产品").Public("/products/{slug}").Capabilities(shareWith: "post"));
        shell.Capabilities.Add(ExportCapability, "导出活动日历", CoreRoles.Editor);
        shell.Hooks.On(UserHooks.Saved, static (e, ctx) => Record(ctx, $"user-saved:{e.User.UserName}:{(e.IsNew ? "new" : "update")}"), id: "user-saved");
        shell.Hooks.On(UserHooks.RolesChanged, static (e, ctx) => Record(ctx, $"roles:{e.User.UserName}:{string.Join("+", e.User.Roles)}"), id: "roles");
        shell.Hooks.On(UserHooks.Deleted, static (e, ctx) => Record(ctx, $"user-deleted:{e.User.UserName}:{e.ReassignedTo}"), id: "user-deleted");
        shell.Hooks.On(UserHooks.LockoutChanged, static (e, ctx) =>
        {
            ctx.Services.GetRequiredService<LockoutChangeLog>().Add(e);
            return Record(ctx, $"lockout:{e.User.UserName}:{e.PreviousLockoutEnd?.ToString("O", CultureInfo.InvariantCulture) ?? "-"}->{e.LockoutEnd?.ToString("O", CultureInfo.InvariantCulture) ?? "-"}");
        }, id: "lockout-changed");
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

/// <summary>身份与授权：能力注册表按类型声明生成内容与分类法能力并默认授予，角色目录里核心角色照注册表授予、插件启用时授予自己的能力、自定义角色可建可授可收可删；用户目录建号校验、密码、改资料与角色、查询与删除；能力判定与内容资源授权矩阵。</summary>
public sealed class IdentityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 能力注册表角色目录用户目录与授权矩阵()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var registry = site.Shell.Services.GetRequiredService<ICapabilityRegistry>();

        // —— 步骤：注册表生成内容与分类法能力，按类型声明默认授予 ——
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

        // —— 步骤：核心角色按注册表默认授予，插件启用时授予自己的能力 ——
        var roles = scope.ServiceProvider.GetRequiredService<IRoleDirectory>();

        var all = await roles.AllAsync(Ct);
        Assert.Equal(["administrator", "editor", "author", "contributor", "subscriber"], all.Select(static r => r.Name));
        Assert.All(all, static r => Assert.True(r.IsCore));
        Assert.Equal("管理员", all[0].Label);
        Assert.Equal(registry.All.Select(static c => c.Name).Order(StringComparer.Ordinal), all[0].Capabilities);

        var editorRole = all[1];
        Assert.Contains("content:post:edit_others", editorRole.Capabilities);
        Assert.Contains("content:page:create", editorRole.Capabilities);
        Assert.Contains(EventsCapabilityPlugin.ExportCapability, editorRole.Capabilities);
        Assert.DoesNotContain("html:unfiltered", editorRole.Capabilities);
        Assert.DoesNotContain("users:create", editorRole.Capabilities);

        var authorRole = all[2];
        Assert.Contains("content:post:publish", authorRole.Capabilities);
        Assert.Contains("media:upload", authorRole.Capabilities);
        Assert.DoesNotContain("content:page:create", authorRole.Capabilities);
        Assert.DoesNotContain("content:post:edit_others", authorRole.Capabilities);

        var contributorRole = all[3];
        Assert.Contains("content:post:create", contributorRole.Capabilities);
        Assert.DoesNotContain("content:post:publish", contributorRole.Capabilities);
        Assert.Contains("content:event:publish", contributorRole.Capabilities);
        Assert.Empty(all[4].Capabilities);

        // —— 步骤：自定义角色建、授予、收回、删 ——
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

        // —— 步骤：创建用户校验登录名、邮箱、密码，slug 唯一，角色缺省订阅者 ——
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        factory.Recorder.Clear();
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
        var allUsers = await users.QueryAsync(new UserQuery(), Ct);
        Assert.Equal(["Alice Liddell", "爱丽丝"], allUsers.Items.Select(static u => u.DisplayName));
        Assert.Equal(2, allUsers.Total);
        var usersPage1 = await users.QueryAsync(new UserQuery().Paged(1, 1), Ct);
        Assert.Single(usersPage1.Items);
        Assert.Equal(2, usersPage1.Total);
        var usersPage2 = await users.QueryAsync(new UserQuery().Paged(2, 1), Ct);
        Assert.Single(usersPage2.Items);
        Assert.Equal(2, usersPage2.Total);
        var usersBeyond = await users.QueryAsync(new UserQuery().Paged(5, 1), Ct);
        Assert.Empty(usersBeyond.Items);
        Assert.Equal(2, usersBeyond.Total);
        var usersEmpty = await users.QueryAsync(new UserQuery { Search = "no-such-user" }, Ct);
        Assert.Empty(usersEmpty.Items);
        Assert.Equal(0, usersEmpty.Total);
        Assert.Equal(["alice-two"], (await users.QueryAsync(new UserQuery { Role = "editor" }, Ct)).Items.Select(static u => u.UserName));
        var eligible = await users.QueryAsync(new UserQuery { Ids = [alice.Id, alice2.Id], ExcludeIds = [alice.Id], Search = "alice" }.Paged(1, 1), Ct);
        Assert.Equal(1, eligible.Total);
        Assert.Equal(alice2.Id, Assert.Single(eligible.Items).Id);
        Assert.Equal(["alice-two"], (await users.QueryAsync(new UserQuery { Search = "alice2@" }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(1, (await users.QueryAsync(new UserQuery { Search = "爱丽丝" }, Ct)).Total);
        Assert.Equal(["alice-two", "Alice"], (await users.QueryAsync(new UserQuery { Order = UserOrder.CreatedDescending }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(2, (await users.ForIdsAsync([alice.Id, alice2.Id, 9999], Ct)).Count);

        // UID 搜索、扩展排序与角色独立统计
        var aliceUidText = alice.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal([alice.Id], (await users.QueryAsync(new UserQuery { Search = $" {aliceUidText} " }, Ct)).Items.Select(static u => u.Id));
        Assert.Empty((await users.QueryAsync(new UserQuery { Search = aliceUidText, ExcludeIds = [alice.Id] }, Ct)).Items);
        Assert.Empty((await users.QueryAsync(new UserQuery { Search = "0" }, Ct)).Items);
        Assert.Empty((await users.QueryAsync(new UserQuery { Search = "-1" }, Ct)).Items);
        Assert.Empty((await users.QueryAsync(new UserQuery { Search = "+" + aliceUidText }, Ct)).Items);
        Assert.Empty((await users.QueryAsync(new UserQuery { Search = "9999999999999999999999999" }, Ct)).Items);
        Assert.Empty((await users.QueryAsync(new UserQuery { DisplayNameSearch = aliceUidText }, Ct)).Items);
        Assert.Empty((await users.QueryAsync(new UserQuery { PublicNameSearch = aliceUidText }, Ct)).Items);

        var numericUser = (await users.SaveAsync(new UserDraft { UserName = aliceUidText + "9", Email = "num@example.com", DisplayName = "数字号", Roles = [] }, "secret-pass-1", Ct)).User!;
        Assert.Equal([alice.Id, numericUser.Id], (await users.QueryAsync(new UserQuery { Search = aliceUidText, Order = UserOrder.IdAscending }, Ct)).Items.Select(static u => u.Id));
        Assert.Equal([numericUser.Id, alice2.Id, alice.Id], (await users.QueryAsync(new UserQuery { Order = UserOrder.IdDescending }, Ct)).Items.Select(static u => u.Id));
        Assert.Equal([alice.Id, alice2.Id, numericUser.Id], (await users.QueryAsync(new UserQuery { Order = UserOrder.IdAscending }, Ct)).Items.Select(static u => u.Id));
        Assert.Equal(["alice-two", "Alice", numericUser.UserName], (await users.QueryAsync(new UserQuery { Order = UserOrder.UserNameDescending }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(["Alice", "alice-two", numericUser.UserName], (await users.QueryAsync(new UserQuery { Order = UserOrder.CreatedAscending }, Ct)).Items.Select(static u => u.UserName));

        // 最后登录 IP 严格归一与微秒级防倒退写入，及 NULL 固定置尾排序
        Assert.Equal("203.0.113.5", NetPress.Identity.UserSignInService.NormalizeLoginIp("203.0.113.5"));
        Assert.Equal("203.0.113.5", NetPress.Identity.UserSignInService.NormalizeLoginIp("203.0.113.5:54321"));
        Assert.Equal("2001:db8::1", NetPress.Identity.UserSignInService.NormalizeLoginIp("2001:db8::1"));
        Assert.Equal("2001:db8::1", NetPress.Identity.UserSignInService.NormalizeLoginIp("[2001:db8::1]:8443"));
        Assert.Equal("fe80::1", NetPress.Identity.UserSignInService.NormalizeLoginIp("fe80::1%eth0"));
        Assert.Equal("203.0.113.10", NetPress.Identity.UserSignInService.NormalizeLoginIp("::ffff:203.0.113.10"));
        Assert.Null(NetPress.Identity.UserSignInService.NormalizeLoginIp("198.51.100.1, 203.0.113.2"));
        Assert.Null(NetPress.Identity.UserSignInService.NormalizeLoginIp("12345"));
        Assert.Null(NetPress.Identity.UserSignInService.NormalizeLoginIp("not-an-ip"));
        Assert.Null(NetPress.Identity.UserSignInService.NormalizeLoginIp(new string('a', 46)));

        var db = scope.ServiceProvider.GetRequiredService<NetPress.Data.NetPressDbContext>();
        var aliceBeforeLogin = (await users.GetAsync(alice.Id, Ct))!;
        var rawLoginAt = new DateTimeOffset(2026, 11, 17, 14, 21, 8, 123, 456, TimeSpan.Zero).AddTicks(7);
        var truncatedLoginAt = new DateTimeOffset(2026, 11, 17, 14, 21, 8, 123, 456, TimeSpan.Zero);
        Assert.Equal(1, await NetPress.Identity.UserSignInService.RecordLastLoginAsync(db, alice.Id, rawLoginAt, "[2001:db8::5]:44321", Ct));
        Assert.Equal(0, await NetPress.Identity.UserSignInService.RecordLastLoginAsync(db, alice.Id, rawLoginAt.AddMinutes(-5), "198.51.100.9", Ct));
        var aliceAfterLogin = (await users.GetAsync(alice.Id, Ct))!;
        Assert.Equal(aliceBeforeLogin.Version, aliceAfterLogin.Version);
        Assert.Equal(aliceBeforeLogin.UpdatedAt, aliceAfterLogin.UpdatedAt);
        Assert.Equal(truncatedLoginAt, aliceAfterLogin.LastLoginAt);
        Assert.Equal("2001:db8::5", aliceAfterLogin.LastLoginIp);

        var earlierLoginAt = truncatedLoginAt.AddMinutes(-10);
        Assert.Equal(1, await NetPress.Identity.UserSignInService.RecordLastLoginAsync(db, numericUser.Id, earlierLoginAt, "203.0.113.20:9000", Ct));
        Assert.Equal(["Alice", numericUser.UserName, "alice-two"], (await users.QueryAsync(new UserQuery { Order = UserOrder.LastLoginDescending }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal([numericUser.UserName, "Alice", "alice-two"], (await users.QueryAsync(new UserQuery { Order = UserOrder.LastLoginAscending }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(1, await NetPress.Identity.UserSignInService.RecordLastLoginAsync(db, alice2.Id, earlierLoginAt, null, Ct));
        Assert.Equal(["Alice", numericUser.UserName, "alice-two"], (await users.QueryAsync(new UserQuery { Order = UserOrder.LastLoginDescending }, Ct)).Items.Select(static u => u.UserName));
        Assert.Equal(["alice-two", numericUser.UserName, "Alice"], (await users.QueryAsync(new UserQuery { Order = UserOrder.LastLoginAscending }, Ct)).Items.Select(static u => u.UserName));

        // 构造总人数 != 各角色人数之和（3 人，其中 1 人 0 角色、1 人 1 角色、1 人 2 角色 -> 总角色计次 3；再加为 4）
        await users.SetRolesAsync(alice.Id, [CoreRoles.Editor], Ct);
        var totalUsers = await users.CountAsync(new UserQuery(), Ct);
        var roleCounts = await users.CountByRoleAsync(await roles.AllAsync(Ct), Ct);
        Assert.Equal(3, totalUsers);
        Assert.Equal(2, roleCounts[editorRole.Id]);
        Assert.Equal(1, roleCounts[authorRole.Id]);
        Assert.Equal(3, roleCounts.Values.Sum());
        await users.SetRolesAsync(alice.Id, [CoreRoles.Author, CoreRoles.Editor], Ct);
        roleCounts = await users.CountByRoleAsync(await roles.AllAsync(Ct), Ct);
        Assert.Equal(4, roleCounts.Values.Sum());
        Assert.Equal(3, await users.CountAsync(new UserQuery(), Ct));
        Assert.True(await users.DeleteAsync(numericUser.Id, alice.Id, Ct));
        await users.SetRolesAsync(alice.Id, [], Ct);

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

        // —— 步骤：能力判定与内容资源授权矩阵 ——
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
        var editorPublished = await Save("post", editor, ContentStatus.Published);
        var editorPrivate = await Save("post", editor, ContentStatus.Private);
        var authorEvent = await Save("event", author, ContentStatus.Published);
        var authorProduct = await Save("product", author, ContentStatus.Draft);

        // 独立授权表：六列依次为草稿、待审核、排期、已发布、私有、回收站。
        // R/E/P/D 表示允许读/改/发布/删，空串表示全部拒绝；不从生产能力映射推导预期。
        // 私有归属者即使降为订阅者仍能读；私有属于已发布态，需 edit_published 才能编辑或删除（作者可编辑/删除自己的私有内容，投稿者不能）。
        (string Role, ClaimsPrincipal Principal, bool CreatePost, bool CreatePage)[] identities =
        [
            (CoreRoles.Administrator, admin, true, true),
            (CoreRoles.Editor, editor, true, true),
            (CoreRoles.Author, author, true, false),
            (CoreRoles.Contributor, contributor, true, false),
            (CoreRoles.Subscriber, subscriber, false, false),
            ("anonymous", anonymous, false, false),
        ];
        Assert.Equal(all.Select(static r => r.Name), identities.Take(5).Select(static i => i.Role));
        string[] statuses = [ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Scheduled, ContentStatus.Published, ContentStatus.Private, ContentStatus.Trashed];
        Assert.Equal(ContentStatus.All, statuses);
        (ContentOperation Operation, char Code)[] operations =
        [
            (ContentOperation.Read, 'R'), (ContentOperation.Edit, 'E'),
            (ContentOperation.Publish, 'P'), (ContentOperation.Delete, 'D'),
        ];
        Assert.Equal(Enum.GetValues<ContentOperation>().Where(static op => op != ContentOperation.Create).Order(), operations.Select(static op => op.Operation).Order());
        (string Role, string Type, bool Own, string[] Allowed)[] matrix =
        [
            (CoreRoles.Administrator, "post", true,  ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Administrator, "post", false, ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Administrator, "page", true,  ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Administrator, "page", false, ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Editor, "post", true,  ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Editor, "post", false, ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Editor, "page", true,  ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Editor, "page", false, ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Author, "post", true,  ["REPD", "REPD", "REPD", "REPD", "REPD", "REPD"]),
            (CoreRoles.Author, "post", false, ["", "", "", "R", "", ""]),
            (CoreRoles.Author, "page", true,  ["", "", "", "R", "R", ""]),
            (CoreRoles.Author, "page", false, ["", "", "", "R", "", ""]),
            (CoreRoles.Contributor, "post", true,  ["RED", "RED", "R", "R", "R", "RED"]),
            (CoreRoles.Contributor, "post", false, ["", "", "", "R", "", ""]),
            (CoreRoles.Contributor, "page", true,  ["", "", "", "R", "R", ""]),
            (CoreRoles.Contributor, "page", false, ["", "", "", "R", "", ""]),
            (CoreRoles.Subscriber, "post", true,  ["", "", "", "R", "R", ""]),
            (CoreRoles.Subscriber, "post", false, ["", "", "", "R", "", ""]),
            (CoreRoles.Subscriber, "page", true,  ["", "", "", "R", "R", ""]),
            (CoreRoles.Subscriber, "page", false, ["", "", "", "R", "", ""]),
            ("anonymous", "post", false, ["", "", "", "R", "", ""]),
            ("anonymous", "page", false, ["", "", "", "R", "", ""]),
        ];

        foreach (var identity in identities)
        {
            foreach (var type in new[] { "post", "page" })
            {
                var expectedCreate = type == "post" ? identity.CreatePost : identity.CreatePage;
                var actualCreate = await auth.CanCreateAsync(identity.Principal, type, Ct);
                Assert.True(actualCreate == expectedCreate, $"角色={identity.Role} 类型={type} 操作=Create 预期={expectedCreate} 实际={actualCreate}");

                // 五个核心角色都检查自己/他人，匿名只检查他人，防止表格缺行或重复。
                Assert.Equal(identity.Principal.GetUserId() is null ? [false] : new[] { false, true },
                    matrix.Where(row => row.Role == identity.Role && row.Type == type).Select(static row => row.Own).Order());
            }
        }

        foreach (var row in matrix)
        {
            var principal = identities.Single(identity => identity.Role == row.Role).Principal;
            Assert.Equal(statuses.Length, row.Allowed.Length);
            for (var index = 0; index < statuses.Length; index++)
            {
                // 用真实内容的副本模拟角色降级后仍归属自己的资源，避免越权创建测试数据。
                var resource = authorDraft with { Type = row.Type, Status = statuses[index], AuthorId = row.Own ? principal.GetUserId() : alice.Id };
                foreach (var (operation, code) in operations)
                {
                    var expected = row.Allowed[index].Contains(code, StringComparison.Ordinal);
                    var actual = await auth.CanAsync(principal, operation, resource, Ct);
                    Assert.True(actual == expected, $"角色={row.Role} 类型={row.Type} 归属={(row.Own ? "自己" : "他人")} 状态={resource.Status} 操作={operation} 预期={expected} 实际={actual}");
                }
            }
        }

        // 自定义类型共用文章能力组；生产映射的独立断言不用于生成上表的期望。
        Assert.True(await auth.CanCreateAsync(author, "product", Ct));
        Assert.True(await auth.CanAsync(author, ContentOperation.Edit, authorProduct, Ct));
        Assert.Equal(["content:post:edit_others", "content:post:edit_published"], auth.RequiredCapabilities(author, ContentOperation.Edit, "post", editorPublished));
        Assert.Equal(["content:post:read_private"], auth.RequiredCapabilities(author, ContentOperation.Read, "post", editorPrivate));
        Assert.Empty(auth.RequiredCapabilities(anonymous, ContentOperation.Read, "post", editorPublished));

        // 活动的删除经钩子多要一个能力（编辑有）。
        Assert.True(await auth.CanAsync(editor, ContentOperation.Delete, authorEvent, Ct));
        Assert.False(await auth.CanAsync(author, ContentOperation.Delete, authorEvent, Ct));
        Assert.Equal(["content:event:delete", "content:event:edit_published", EventsCapabilityPlugin.ExportCapability], auth.RequiredCapabilities(author, ContentOperation.Delete, "event", authorEvent));

        // 系统身份独立于注册角色。
        Assert.True(await auth.CanAsync(system, ContentOperation.Delete, editorPublished, Ct));
        Assert.True(await auth.CanCreateAsync(system, "page", Ct));

        // 当前用户：没有 HTTP 上下文时是系统身份
        var current = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        Assert.True(current.IsAuthenticated);
        Assert.True(current.Principal.IsSystem());
        Assert.Null(current.Id);
        Assert.Null(await current.GetUserAsync(Ct));

        // —— 步骤：账号锁定、到期恢复、自动失败锁定、历史账号兼容、事务与并发 ——
        await 验证用户锁定完整生命周期Async(factory, site, Ct);
    }

    private static async Task 验证用户锁定完整生命周期Async(SiteFactory factory, TestSite site, CancellationToken cancellationToken)
    {
        var clock = factory.Fixture.Clock;
        var lockoutLog = site.Shell.Services.GetRequiredService<LockoutChangeLog>();
        lockoutLog.Clear();
        factory.Recorder.Clear();

        User target;
        await using (var seedScope = site.CreateScope())
        {
            var seedUsers = seedScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var saved = await seedUsers.SaveAsync(new UserDraft
            {
                UserName = "LockProbe",
                Email = "lockprobe@example.com",
                DisplayName = "锁定探针",
                Roles = [CoreRoles.Subscriber],
            }, "new-secret-9", cancellationToken);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            target = saved.User!;
        }

        Assert.False(target.IsLockedOut);
        Assert.Null(target.LockoutEnd);
        lockoutLog.Clear();
        factory.Recorder.Clear();

        await using (var scope = site.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();

            // A. 边界校验（参数校验优先于用户存在性）
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => users.LockAsync(9999, clock.GetUtcNow(), cancellationToken));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => users.LockAsync(target.Id, clock.GetUtcNow(), cancellationToken));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => users.LockAsync(target.Id, clock.GetUtcNow().AddTicks(-1), cancellationToken));
            Assert.False(await users.LockAsync(9999, clock.GetUtcNow().AddMinutes(5), cancellationToken));
            Assert.False(await users.UnlockAsync(9999, cancellationToken));
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => users.LockAsync(target.Id, null, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => users.UnlockAsync(target.Id, cancelled.Token));
            Assert.Empty(lockoutLog.Events);

            // B. 限时锁定（含非零偏移与亚秒向上整秒对齐）
            var stampBefore = await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.SecurityStamp).SingleAsync(cancellationToken);
            var rawUntil = clock.GetUtcNow().AddMinutes(10).AddMilliseconds(250).ToOffset(TimeSpan.FromHours(8));
            var expectedUntil = clock.GetUtcNow().AddMinutes(10).AddSeconds(1);
            Assert.True(await users.LockAsync(target.Id, rawUntil, cancellationToken));

            var locked = (await users.GetAsync(target.Id, cancellationToken))!;
            Assert.True(locked.IsLockedOut);
            Assert.Equal(expectedUntil, locked.LockoutEnd);
            Assert.Equal(TimeSpan.Zero, locked.LockoutEnd!.Value.Offset);
            Assert.Equal(target.Version, locked.Version);
            Assert.Equal(target.UpdatedAt, locked.UpdatedAt);
            Assert.Equal(locked, await users.FindByNameAsync("lockprobe", cancellationToken));
            Assert.Equal(locked, await users.FindByEmailAsync("lockprobe@example.com", cancellationToken));
            Assert.Equal(locked, (await users.ForIdsAsync([target.Id], cancellationToken))[target.Id]);
            Assert.Equal(locked, Assert.Single((await users.QueryAsync(new UserQuery { Ids = [target.Id] }, cancellationToken)).Items));

            var dbAccount = await db.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id, cancellationToken);
            Assert.True(dbAccount.LockoutEnabled);
            Assert.Equal(expectedUntil, dbAccount.LockoutEnd);
            Assert.Equal(stampBefore, dbAccount.SecurityStamp);
            Assert.Equal(0, dbAccount.AccessFailedCount);

            // 锁定期间密码核验走用户名与邮箱均返回 null 且不累计失败次数
            Assert.Null(await users.CheckPasswordAsync("LockProbe", "new-secret-9", cancellationToken));
            Assert.Null(await users.CheckPasswordAsync("lockprobe@example.com", "new-secret-9", cancellationToken));
            Assert.Equal(0, await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.AccessFailedCount).SingleAsync(cancellationToken));

            var firstEvt = Assert.Single(lockoutLog.Events);
            Assert.Null(firstEvt.PreviousLockoutEnd);
            Assert.Equal(expectedUntil, firstEvt.LockoutEnd);
            Assert.Equal(locked, firstEvt.User);

            // C. 幂等、延长与缩短锁定及 User.Equals
            var concurrencyBefore = dbAccount.ConcurrencyStamp;
            Assert.True(await users.LockAsync(target.Id, expectedUntil.AddMilliseconds(-200), cancellationToken));
            Assert.Single(lockoutLog.Events);
            Assert.Equal(concurrencyBefore, await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.ConcurrencyStamp).SingleAsync(cancellationToken));

            var shortenedUntil = clock.GetUtcNow().AddMinutes(5);
            Assert.True(await users.LockAsync(target.Id, shortenedUntil, cancellationToken));
            var lockedShort = (await users.GetAsync(target.Id, cancellationToken))!;
            Assert.NotEqual(locked, lockedShort);
            Assert.Equal(2, lockoutLog.Events.Count);
            Assert.Equal(expectedUntil, lockoutLog.Events[1].PreviousLockoutEnd);
            Assert.Equal(shortenedUntil, lockoutLog.Events[1].LockoutEnd);

            Assert.True(await users.LockAsync(target.Id, expectedUntil, cancellationToken));
            Assert.Equal(3, lockoutLog.Events.Count);
            Assert.Equal(shortenedUntil, lockoutLog.Events[2].PreviousLockoutEnd);
            Assert.Equal(expectedUntil, lockoutLog.Events[2].LockoutEnd);

            // D. FakeTimeProvider 精准到期自动恢复 + 过期残留解锁清理
            clock.Advance(expectedUntil - clock.GetUtcNow() - TimeSpan.FromTicks(1));
            Assert.True((await users.GetAsync(target.Id, cancellationToken))!.IsLockedOut);
            Assert.Null(await users.CheckPasswordAsync("LockProbe", "new-secret-9", cancellationToken));

            clock.Advance(TimeSpan.FromTicks(1));
            var expiredUser = (await users.GetAsync(target.Id, cancellationToken))!;
            Assert.False(expiredUser.IsLockedOut);
            Assert.Null(expiredUser.LockoutEnd);
            Assert.NotNull(await users.CheckPasswordAsync("LockProbe", "new-secret-9", cancellationToken));
            Assert.Equal(3, lockoutLog.Events.Count);

            // 数据库仍残留过期时间戳时，显式 UnlockAsync 必须清空列并同步通知插件
            Assert.NotNull(await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.LockoutEnd).SingleAsync(cancellationToken));
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Null(await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.LockoutEnd).SingleAsync(cancellationToken));
            Assert.Equal(4, lockoutLog.Events.Count);
            Assert.Null(lockoutLog.Events[3].PreviousLockoutEnd);
            Assert.Null(lockoutLog.Events[3].LockoutEnd);
            Assert.False(lockoutLog.Events[3].User.IsLockedOut);

            // 已彻底解锁的账号再次解锁保持幂等，不重复触发钩子
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Equal(4, lockoutLog.Events.Count);

            // E. 连续 10 次密码错误触发自动锁定（遵循 FakeTimeProvider，不触发人工锁定管理钩子）
            for (var attempt = 1; attempt <= 9; attempt++)
            {
                Assert.Null(await users.CheckPasswordAsync("LockProbe", "wrong-attempt", cancellationToken));
                Assert.False((await users.GetAsync(target.Id, cancellationToken))!.IsLockedOut);
            }

            var autoLockExpected = clock.GetUtcNow().AddMinutes(15);
            Assert.Null(await users.CheckPasswordAsync("LockProbe", "wrong-attempt", cancellationToken));
            var autoLocked = (await users.GetAsync(target.Id, cancellationToken))!;
            Assert.True(autoLocked.IsLockedOut);
            Assert.Equal(autoLockExpected, autoLocked.LockoutEnd);
            Assert.Equal(0, await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.AccessFailedCount).SingleAsync(cancellationToken));
            Assert.Equal(4, lockoutLog.Events.Count);

            clock.Advance(autoLockExpected - clock.GetUtcNow() - TimeSpan.FromTicks(1));
            Assert.Null(await users.CheckPasswordAsync("LockProbe", "new-secret-9", cancellationToken));
            clock.Advance(TimeSpan.FromTicks(1));
            Assert.NotNull(await users.CheckPasswordAsync("LockProbe", "new-secret-9", cancellationToken));
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Equal(5, lockoutLog.Events.Count);
        }

        // F. 历史 LockoutEnabled == false 账号行为矩阵
        await using (var legacyScope = site.CreateScope())
        {
            var users = legacyScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = legacyScope.ServiceProvider.GetRequiredService<NetPressDbContext>();

            // F1: 未锁定但有失败计数 -> UnlockAsync 不因 LockoutEnabled=false 报错
            await db.Users.Where(u => u.Id == target.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(static u => u.LockoutEnabled, false).SetProperty(static u => u.AccessFailedCount, 3).SetProperty(static u => u.LockoutEnd, (DateTimeOffset?)null), cancellationToken);
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Equal(0, await db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(static u => u.AccessFailedCount).SingleAsync(cancellationToken));
            Assert.Equal(5, lockoutLog.Events.Count);

            // F2: LockoutEnabled=false 且数据库已有未来 LockoutEnd -> 登录仍被拒绝，UnlockAsync 也能清理
            await db.Users.Where(u => u.Id == target.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(static u => u.LockoutEnabled, false).SetProperty(static u => u.AccessFailedCount, 2).SetProperty(static u => u.LockoutEnd, clock.GetUtcNow().AddMinutes(5)), cancellationToken);
            Assert.Null(await users.CheckPasswordAsync("LockProbe", "new-secret-9", cancellationToken));
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Equal(6, lockoutLog.Events.Count);

            // F3: LockoutEnabled=false 时不会因连续错误密码自动锁定；随后显式 LockAsync 会开启 LockoutEnabled=true 并生效
            await db.Users.Where(u => u.Id == target.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(static u => u.LockoutEnabled, false).SetProperty(static u => u.AccessFailedCount, 0).SetProperty(static u => u.LockoutEnd, (DateTimeOffset?)null), cancellationToken);
            for (var attempt = 1; attempt <= 11; attempt++)
            {
                Assert.Null(await users.CheckPasswordAsync("LockProbe", "wrong-attempt", cancellationToken));
            }
            Assert.False((await users.GetAsync(target.Id, cancellationToken))!.IsLockedOut);
            Assert.True(await users.LockAsync(target.Id, clock.GetUtcNow().AddMinutes(5), cancellationToken));
            var enabledRow = await db.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id, cancellationToken);
            Assert.True(enabledRow.LockoutEnabled);
            Assert.NotNull(enabledRow.LockoutEnd);
            Assert.Equal(7, lockoutLog.Events.Count);
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Equal(8, lockoutLog.Events.Count);
        }

        // G. SaveBatchAsync 提交/回滚、未托管事务拒绝与并发冲突异常映射
        await using (var txScope = site.CreateScope())
        {
            var users = txScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = txScope.ServiceProvider.GetRequiredService<NetPressDbContext>();

            // G1: SaveBatchAsync 回滚 -> 数据库与钩子均无变化
            await db.SaveBatchAsync(async ct =>
            {
                Assert.True(await users.LockAsync(target.Id, clock.GetUtcNow().AddMinutes(10), ct));
                Assert.Equal(8, lockoutLog.Events.Count);
                return (false, true);
            }, cancellationToken);
            Assert.Equal(8, lockoutLog.Events.Count);
            Assert.False((await users.GetAsync(target.Id, cancellationToken))!.IsLockedOut);

            // G2: SaveBatchAsync 提交 -> 提交前无事件，提交后恰好 1 次
            await db.SaveBatchAsync(async ct =>
            {
                Assert.True(await users.LockAsync(target.Id, clock.GetUtcNow().AddMinutes(10), ct));
                Assert.Equal(8, lockoutLog.Events.Count);
                return (true, true);
            }, cancellationToken);
            Assert.Equal(9, lockoutLog.Events.Count);
            Assert.True((await users.GetAsync(target.Id, cancellationToken))!.IsLockedOut);
            Assert.True(await users.UnlockAsync(target.Id, cancellationToken));
            Assert.Equal(10, lockoutLog.Events.Count);

            // G3: 裸外部 BeginTransactionAsync 明确拒绝
            await using (var rawTx = await db.Database.BeginTransactionAsync(cancellationToken))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => users.LockAsync(target.Id, null, cancellationToken));
                await rawTx.RollbackAsync(cancellationToken);
            }

            // G4: Store 并发冲突与一般错误映射
            var roles = txScope.ServiceProvider.GetRequiredService<IRoleDirectory>();
            var slugs = txScope.ServiceProvider.GetRequiredService<ISlugGenerator>();
            var hooks = txScope.ServiceProvider.GetRequiredService<IHooks>();
            var conflictDirectory = new UserDirectory(
                db,
                new StubLockoutResultUserManager(new StubLockoutResultStore(new IdentityErrorDescriber().ConcurrencyFailure()), txScope.ServiceProvider),
                roles,
                slugs,
                hooks,
                clock,
                NullLogger<UserDirectory>.Instance);
            await Assert.ThrowsAsync<UserConflictException>(() => conflictDirectory.LockAsync(target.Id, null, cancellationToken));

            var errorDirectory = new UserDirectory(
                db,
                new StubLockoutResultUserManager(new StubLockoutResultStore(new IdentityError { Code = "LockError", Description = "simulated store error" }), txScope.ServiceProvider),
                roles,
                slugs,
                hooks,
                clock,
                NullLogger<UserDirectory>.Instance);
            await Assert.ThrowsAsync<UserException>(() => errorDirectory.LockAsync(target.Id, null, cancellationToken));
            Assert.Equal(10, lockoutLog.Events.Count);
            Assert.False((await users.GetAsync(target.Id, cancellationToken))!.IsLockedOut);
        }

        lockoutLog.Clear();
        factory.Recorder.Clear();
    }

    private sealed class StubLockoutResultStore(IdentityError error) : IUserStore<UserRecord>, IUserLockoutStore<UserRecord>
    {
        public Task<string> GetUserIdAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.Id.ToString(CultureInfo.InvariantCulture));
        public Task<string?> GetUserNameAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.UserName);
        public Task SetUserNameAsync(UserRecord user, string? userName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string?> GetNormalizedUserNameAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.NormalizedUserName);
        public Task SetNormalizedUserNameAsync(UserRecord user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IdentityResult> CreateAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<IdentityResult> UpdateAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Failed(error));
        public Task<IdentityResult> DeleteAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<UserRecord?> FindByIdAsync(string userId, CancellationToken cancellationToken) => Task.FromResult<UserRecord?>(null);
        public Task<UserRecord?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult<UserRecord?>(null);
        public Task<DateTimeOffset?> GetLockoutEndDateAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.LockoutEnd);
        public Task SetLockoutEndDateAsync(UserRecord user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<int> GetAccessFailedCountAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.AccessFailedCount);
        public Task<int> IncrementAccessFailedCountAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.AccessFailedCount);
        public Task ResetAccessFailedCountAsync(UserRecord user, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> GetLockoutEnabledAsync(UserRecord user, CancellationToken cancellationToken) => Task.FromResult(user.LockoutEnabled);
        public Task SetLockoutEnabledAsync(UserRecord user, bool enabled, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class StubLockoutResultUserManager(IUserStore<UserRecord> store, IServiceProvider services)
        : UserManager<UserRecord>(
            store,
            Microsoft.Extensions.Options.Options.Create(new IdentityOptions()),
            new PasswordHasher<UserRecord>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services,
            NullLogger<UserManager<UserRecord>>.Instance)
    {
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
