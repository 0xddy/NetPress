using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Kernel.Plugins;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Plugins;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>用户列表页（照 WordPress users.php），一条场景：列与按角色的视图链接 → 搜索与角色筛选 → 删除确认页 → 缺接收者 / 没勾确认 / 防伪令牌不对 / 删自己都不删
/// → 没有能力 403、动作端点自己判能力、匿名 401 → 删除动作端点把内容转给别人 → 批量「将角色变更为…」跳过自己与批量删除先到确认页
/// → 本站头像与失效回退、大量候选分页搜索、排除待删集合并把文章转给第 101 位以后的账号。</summary>
public sealed partial class UsersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 列表筛选删除确认能力与批量操作()
    {
        await using var site = await AdminSite.CreateAsync(
            [
                typeof(PostsPlugin),
                new TypePluginSource.Entry(typeof(MembersListProbePlugin), new PluginManifest
                {
                    Id = "test.members",
                    Name = "Members Probe",
                    Version = "1.0.0",
                    Assembly = typeof(MembersListProbePlugin).Assembly.GetName().Name + ".dll",
                }),
                new TypePluginSource.Entry(typeof(CommunityListProbePlugin), new PluginManifest
                {
                    Id = "test.community",
                    Name = "Community Probe",
                    Version = "1.0.0",
                    Assembly = typeof(CommunityListProbePlugin).Assembly.GetName().Name + ".dll",
                }),
            ],
            Ct);
        var self = await site.Site.Users.FindByNameAsync("admin", Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        var subscriber = await site.Site.Users.FindByNameAsync("subscriber", Ct);
        var contributor = await site.Site.Users.FindByNameAsync("contributor", Ct);
        Assert.NotNull(self);
        Assert.NotNull(editor);
        Assert.NotNull(author);
        Assert.NotNull(subscriber);
        Assert.NotNull(contributor);
        static string Id(NetPress.Users.User user) => user.Id.ToString(CultureInfo.InvariantCulture);

        // —— 步骤：管理员看到全部用户与角色徽标 ——
        var response = await site.GetAsync("/admin/users", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">用户</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>用户 · ", html, StringComparison.Ordinal);
        foreach (var name in new[] { "admin", "editor", "author", "subscriber" })
        {
            Assert.Contains(name + "显示名", html, StringComparison.Ordinal);
            Assert.Contains($">{name}</a>", html, StringComparison.Ordinal);
            Assert.Contains(name + "@example.com", html, StringComparison.Ordinal);
        }

        // 视图链接按角色（用角色的显示名，带人数）
        Assert.Contains("全部<span class=\"np-views__count\">（5）</span>", html, StringComparison.Ordinal);
        Assert.Contains("管理员<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("编辑<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("订阅者<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);

        // 当前用户没有删除自己的入口
        Assert.DoesNotContain($"?delete={self.Id}", html, StringComparison.Ordinal);

        // 行操作：编辑进 P13；其他人可删（链接打开对话框）
        Assert.Contains($"href=\"/admin/users/{editor.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/users?delete={editor.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/users/new\"", html, StringComparison.Ordinal);

        // 筛选是 GET 表单：搜索框与角色下拉
        Assert.Contains("<form method=\"get\" action=\"/admin/users\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"q\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/users?role=administrator\"", html, StringComparison.Ordinal);
        // 勾选列 + 批量操作（删除）+「将角色变更为…」+「更改」（上下两组，下面的同步到上面）；行操作多一个「查看」（作者归档）
        Assert.Contains("data-np-check-all=\"np-users-actions\"", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{editor.Id}\" form=\"np-users-actions\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\">删除</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value>将角色变更为", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"none\">—这个站点没有任何用户角色—</option>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"changeit\" value=\"1\" data-np-bulk-apply=\"np-new-role\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-bulk-mirror=\"np-new-role\"", html, StringComparison.Ordinal);
        Assert.Contains(">查看</a>", html, StringComparison.Ordinal);

        // 头像来自本站媒体；未设置或媒体已不存在时仍用方形剪影。
        string avatarUrl;
        await using (var scope = site.Site.CreateScope())
        {
            var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            using var image = new MemoryStream(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
            var uploaded = await media.UploadAsync(new MediaUpload { FileName = "user-avatar.png", Content = image, ContentType = "image/png", AuthorId = self.Id }, Ct);
            Assert.False(uploaded.Vetoed, string.Join("；", uploaded.Messages));
            avatarUrl = media.UrlFor(uploaded.Item!, ImageSizes.Thumbnail);
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            (await db.UserProfiles.SingleAsync(p => p.UserId == editor.Id, Ct)).AvatarMediaId = uploaded.Item!.Id;
            (await db.UserProfiles.SingleAsync(p => p.UserId == contributor.Id, Ct)).AvatarMediaId = long.MaxValue;
            await db.SaveChangesAsync(Ct);
        }

        var avatars = (await site.GetAsync("/admin/users", site.Admin, Ct)).Body;
        var editorRow = UserRow(avatars, "editor");
        Assert.Contains("np-avatar--square", editorRow, StringComparison.Ordinal);
        var avatar = ImagePattern().Match(editorRow).Value;
        Assert.Contains($"src=\"{WebUtility.HtmlEncode(avatarUrl)}\"", avatar, StringComparison.Ordinal);
        Assert.Contains("alt=\"\"", avatar, StringComparison.Ordinal);
        Assert.Contains("width=\"32\" height=\"32\"", avatar, StringComparison.Ordinal);
        foreach (var name in new[] { "subscriber", "contributor" })
        {
            var row = UserRow(avatars, name);
            Assert.DoesNotContain("<img", row, StringComparison.Ordinal);
            Assert.Contains("np-avatar--square", row, StringComparison.Ordinal);
            Assert.Contains("<svg", row, StringComparison.Ordinal);
        }

        // —— 步骤：搜索与角色筛选各自只留下匹配的用户 ——
        var search = await site.GetAsync("/admin/users?q=author", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, search.StatusCode);
        Assert.Contains("author显示名", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("editor显示名", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("subscriber显示名", search.Body, StringComparison.Ordinal);
        // 标题旁的「搜索结果：」
        Assert.Contains("搜索结果：<strong>author</strong>", search.Body, StringComparison.Ordinal);

        var role = await site.GetAsync("/admin/users?role=editor", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, role.StatusCode);
        Assert.Contains("editor显示名", role.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("author显示名", role.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("admin@example.com", role.Body, StringComparison.Ordinal);

        var none = await site.GetAsync("/admin/users?q=没有这个人", site.Admin, Ct);
        Assert.Contains("未找到用户。", none.Body, StringComparison.Ordinal);

        // —— 步骤：删除确认页要选接收内容的用户且不含被删的人自己 ——
        var confirmPage = await site.GetAsync($"/admin/users?delete={author.Id}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, confirmPage.StatusCode);
        var confirm = confirmPage.Body;
        // 整页换成删除确认页（照 users.php?action=delete）：这一页本身就是确认，confirm 随表单带上
        Assert.Contains("<h1 class=\"np-h1\">删除用户</h1>", confirm, StringComparison.Ordinal);
        Assert.Contains("您已指定删除此用户：", confirm, StringComparison.Ordinal);
        Assert.Contains("<strong>author</strong>", confirm, StringComparison.Ordinal);
        Assert.Contains($"action=\"{UserActionEndpoints.UsersPath}\"", confirm, StringComparison.Ordinal);
        Assert.Contains("将所有内容归属给：", confirm, StringComparison.Ordinal);
        Assert.Contains("name=\"reassignTo\"", confirm, StringComparison.Ordinal);
        Assert.Contains("name=\"confirm\" value=\"1\"", confirm, StringComparison.Ordinal);
        Assert.Contains(">确认删除<", confirm, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-users__table", confirm, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{author.Id}\"", confirm, StringComparison.Ordinal);

        // 转移下拉里有其他用户，没有被删的人自己
        var select = ReassignSelectPattern().Match(confirm);
        Assert.True(select.Success);
        var options = OptionPattern().Matches(select.Value).Select(static m => m.Groups[1].Value).Where(static v => v.Length > 0).ToList();
        Assert.Equal(4, options.Count);   // 管理员、编辑、订阅者、投稿者
        Assert.DoesNotContain(author.Id.ToString(CultureInfo.InvariantCulture), options);
        Assert.Contains(editor.Id.ToString(CultureInfo.InvariantCulture), options);

        // 删自己：不给确认页，还是列表
        var mine = await site.GetAsync($"/admin/users?delete={self.Id}", site.Admin, Ct);
        Assert.DoesNotContain("删除用户</h1>", mine.Body, StringComparison.Ordinal);
        Assert.Contains("pg-users__table", mine.Body, StringComparison.Ordinal);

        // —— 步骤：删除时缺接收者或没勾确认都不删 ——
        var noTarget = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(author),
            ["reassignTo"] = "",
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, noTarget.StatusCode);
        AssertFlashError(noTarget);
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));

        var noConfirm = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(author),
            ["reassignTo"] = Id(editor),
            ["returnUrl"] = "/admin/users",
        });
        // 没有 confirm（批量「删除」）：先去确认页，不删
        Assert.Equal(StatusCodes.Status302Found, noConfirm.StatusCode);
        Assert.Equal($"/admin/users?delete={Id(author)}", noConfirm.Headers.Location.ToString());
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));

        // —— 步骤：防伪令牌不对时不删并提示重试 ——
        var forged = await site.FormAsync(
            UserActionEndpoints.UsersPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["action"] = "delete",
                ["id"] = Id(author),
                ["reassignTo"] = Id(editor),
                ["confirm"] = "1",
                ["returnUrl"] = "/admin/users",
            },
            site.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, forged.StatusCode);
        AssertFlashError(forged);
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));

        // —— 步骤：不能删除自己 ——
        var selfDelete = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(self),
            ["reassignTo"] = Id(editor),
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, selfDelete.StatusCode);
        AssertFlashError(selfDelete);
        Assert.NotNull(await site.Site.Users.GetAsync(self.Id, Ct));
        Assert.Contains("admin显示名", (await site.GetAsync("/admin/users", site.Admin, Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：没有能力的人打不开也删不了 ——
        var editorPage = await site.GetAsync("/admin/users", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, editorPage.StatusCode);
        Assert.Contains("没有权限打开这一页", editorPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("author@example.com", editorPage.Body, StringComparison.Ordinal);

        // 动作端点自己也判能力：编辑没有 users:delete
        var denied = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(author),
            ["reassignTo"] = Id(subscriber),
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        }, asEditor: true);
        Assert.Equal(StatusCodes.Status302Found, denied.StatusCode);
        AssertFlashError(denied);
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));

        // 匿名：401
        var anonymous = await site.FormAsync(UserActionEndpoints.UsersPath, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "delete" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);

        // —— 步骤：删除用户把内容转给别人并回到列表 ——
        var deleted = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(author),
            ["reassignTo"] = Id(editor),
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, deleted.StatusCode);
        Assert.Equal("/admin/users", deleted.Headers.Location.ToString());
        Assert.Contains(deleted.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));

        Assert.Null(await site.Site.Users.GetAsync(author.Id, Ct));
        var list = await site.GetAsync("/admin/users", site.Admin, Ct);
        Assert.DoesNotContain("author显示名", list.Body, StringComparison.Ordinal);
        Assert.Contains("editor显示名", list.Body, StringComparison.Ordinal);

        // —— 步骤：批量改角色跳过自己，批量删除先到确认页（作者已删，换投稿者与订阅者） ——
        // 「将角色变更为…编辑」+「更改」：投稿者、订阅者都成了编辑
        var promoted = await PostList(site, [("changeit", "1"), ("newRole", "editor"), ("ids", Id(contributor)), ("ids", Id(subscriber)), ("returnUrl", "/admin/users")]);
        Assert.Equal(StatusCodes.Status302Found, promoted.StatusCode);
        Assert.Contains(promoted.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));
        Assert.Equal(["editor"], (await site.Site.Users.GetAsync(contributor.Id, Ct))!.Roles);
        Assert.Equal(["editor"], (await site.Site.Users.GetAsync(subscriber.Id, Ct))!.Roles);

        // 勾了自己：自己的不改，提示出错；没有角色（none）清空
        var withSelf = await PostList(site, [("changeit", "1"), ("newRole", "none"), ("ids", Id(self)), ("ids", Id(contributor)), ("returnUrl", "/admin/users")]);
        AssertFlashError(withSelf);
        Assert.Contains("administrator", (await site.Site.Users.GetAsync(self.Id, Ct))!.Roles);
        Assert.Empty((await site.Site.Users.GetAsync(contributor.Id, Ct))!.Roles);

        // 不认识的角色：不改
        var bad = await PostList(site, [("changeit", "1"), ("newRole", "no-such-role"), ("ids", Id(subscriber)), ("returnUrl", "/admin/users")]);
        AssertFlashError(bad);
        Assert.Equal(["editor"], (await site.Site.Users.GetAsync(subscriber.Id, Ct))!.Roles);

        // 批量删除：先去确认页（两个人 + 自己），确认页说明当前用户不会被删除
        var bulk = await PostList(site, [("action", "delete"), ("ids", Id(contributor)), ("ids", Id(subscriber)), ("ids", Id(self)), ("returnUrl", "/admin/users")]);
        Assert.Equal(StatusCodes.Status302Found, bulk.StatusCode);
        var confirmUrl = bulk.Headers.Location.ToString();
        Assert.StartsWith("/admin/users?delete=", confirmUrl, StringComparison.Ordinal);
        var bulkPage = await site.GetAsync(confirmUrl, site.Admin, Ct);
        Assert.Contains("您已指定删除下列用户：", bulkPage.Body, StringComparison.Ordinal);
        Assert.Contains("当前用户不会被删除。", bulkPage.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{contributor.Id}\"", bulkPage.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{subscriber.Id}\"", bulkPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"name=\"ids\" value=\"{self.Id}\"", bulkPage.Body, StringComparison.Ordinal);

        // 确认：两个都删了，内容归给编辑；自己还在
        var done = await PostList(site, [("action", "delete"), ("confirm", "1"), ("ids", Id(contributor)), ("ids", Id(subscriber)), ("reassignTo", Id(editor)), ("returnUrl", "/admin/users")]);
        Assert.Equal(StatusCodes.Status302Found, done.StatusCode);
        Assert.Null(await site.Site.Users.GetAsync(contributor.Id, Ct));
        Assert.Null(await site.Site.Users.GetAsync(subscriber.Id, Ct));
        Assert.NotNull(await site.Site.Users.GetAsync(self.Id, Ct));

        // —— 大站点：接收者在原列表第 106 位，不能被前 100 位的截断藏起来 ——
        await SeedRecipients(site);
        var recipient = await site.Site.Users.FindByNameAsync("bulk104", Ct);
        Assert.NotNull(recipient);
        var recipientId = Id(recipient);
        var deleteUrl = $"/admin/users?delete={editor.Id}";
        var first = await site.GetAsync(deleteUrl, site.Admin, Ct);
        Assert.DoesNotContain(recipientId, ReassignOptions(first.Body));
        Assert.Contains("name=\"recipientSearch\"", first.Body, StringComparison.Ordinal);
        var nextUrl = Links(first.Body).Single(url => url.Contains("recipientPage=2", StringComparison.Ordinal));
        var second = await site.GetAsync(nextUrl, site.Admin, Ct);
        Assert.Contains(recipientId, ReassignOptions(second.Body));
        Assert.DoesNotContain(Id(editor), ReassignOptions(second.Body));

        // 登录名或邮箱都能找到后面的接收者，过滤只作用于候选，不丢删除目标。
        foreach (var searchTerm in new[] { recipient.UserName, recipient.Email })
        {
            var found = await site.GetAsync(deleteUrl + "&recipientSearch=" + Uri.EscapeDataString(searchTerm), site.Admin, Ct);
            Assert.Equal([recipientId], ReassignOptions(found.Body));
            Assert.Contains($"name=\"ids\" value=\"{editor.Id}\"", found.Body, StringComparison.Ordinal);
        }

        var emptyRecipients = await site.GetAsync(deleteUrl + "&recipientSearch=missing-recipient", site.Admin, Ct);
        Assert.Empty(ReassignOptions(emptyRecipients.Body));
        Assert.Contains("name=\"recipientSearch\"", emptyRecipients.Body, StringComparison.Ordinal);
        Assert.Matches("<button[^>]*disabled[^>]*>确认删除</button>", emptyRecipients.Body);
        var clearUrl = Links(emptyRecipients.Body).Single(url => url.Contains("delete=", StringComparison.Ordinal) && !url.Contains("recipientSearch", StringComparison.Ordinal));
        Assert.NotEmpty(ReassignOptions((await site.GetAsync(clearUrl, site.Admin, Ct)).Body));
        var noRecipient = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(editor),
            ["reassignTo"] = "",
            ["confirm"] = "1",
        });
        AssertFlashError(noRecipient);
        Assert.NotNull(await site.Site.Users.GetAsync(editor.Id, Ct));

        // 原排序的前 100 位全选（含当前用户），仍须从排除后的完整集合提供接收者。
        var firstHundred = await site.Site.Users.QueryAsync(new UserQuery { Order = UserOrder.UserName }.Paged(1, 100), Ct);
        Assert.Equal(100, firstHundred.Items.Count);
        var selected = string.Join(',', firstHundred.Items.Select(Id));
        var excluded = await site.GetAsync("/admin/users?delete=" + selected, site.Admin, Ct);
        var eligible = ReassignOptions(excluded.Body);
        Assert.Contains(recipientId, eligible);
        foreach (var target in firstHundred.Items.Where(u => u.Id != self.Id))
        {
            Assert.DoesNotContain(Id(target), eligible);
        }

        // 被删用户不能靠搜索重新进入候选；无匹配时也不能误提交。
        var excludedSearch = await site.GetAsync(deleteUrl + "&recipientSearch=editor", site.Admin, Ct);
        Assert.Empty(ReassignOptions(excludedSearch.Body));

        long contentId;
        await using (var scope = site.Site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(
                new ContentDraft("post") { Title = "转交给第 106 位用户", AuthorId = editor.Id }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            contentId = saved.Content!.Id;
        }

        var transferred = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = Id(editor),
            ["reassignTo"] = recipientId,
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, transferred.StatusCode);
        Assert.Contains(transferred.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));
        Assert.Null(await site.Site.Users.GetAsync(editor.Id, Ct));
        await using (var scope = site.Site.CreateScope())
        {
            var content = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(contentId, Ct);
            Assert.NotNull(content);
            Assert.Equal(recipient.Id, content.AuthorId);

            // —— 步骤：凭据与会话安全底线（D3-BUG-01/02/03/04） ——
            var roles = scope.ServiceProvider.GetRequiredService<IRoleDirectory>();
            var userDir = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            await roles.CreateAsync("user-edit-only", "仅编辑用户", [Capabilities.UsersEdit, Capabilities.UsersList], Ct);
            var editorOnly = (await userDir.SaveAsync(new UserDraft { UserName = "edit_only_op", Email = "edit-only@example.com", Roles = ["user-edit-only"] }, AdminSite.Password, Ct)).User!;
            var editorOnlyPrincipal = NetPressClaims.ForUser(editorOnly.Id, editorOnly.UserName);

            var editService = scope.ServiceProvider.GetRequiredService<Services.UserEditService>();
            var adminUser = (await userDir.GetAsync(self.Id, Ct))!;
            var resetForm = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            {
                ["newPassword"] = "hijack-pass-1",
                ["newPasswordConfirm"] = "hijack-pass-1",
            });
            var deniedReset = Assert.IsType<Services.UserEditOutcome.Denied>(await editService.ResetPasswordAsync(adminUser, resetForm, editorOnlyPrincipal, Ct));
            Assert.Contains(Capabilities.UsersPromote, deniedReset.Required);

            var emailForm = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            {
                ["email"] = "admin-hijack@example.com",
                ["displayName"] = adminUser.DisplayName,
                ["version"] = adminUser.Version.ToString(CultureInfo.InvariantCulture),
            });
            var deniedEmail = Assert.IsType<Services.UserEditOutcome.Denied>(await editService.SaveAsync(adminUser, Services.UserEditService.Parse(emailForm, adminUser), emailForm, editorOnlyPrincipal, Ct));
            Assert.Contains(Capabilities.UsersPromote, deniedEmail.Required);

            // OAuth 委托身份不能在后台创建个人访问令牌
            var oauthIdentity = new System.Security.Claims.ClaimsIdentity(
                [new(NetPressClaims.UserId, Id(self)), new(NetPressClaims.UserName, self.UserName), new(NetPressClaims.OAuthClientId, "test-client")],
                NetPressClaims.AuthenticationType);
            var oauthPrincipal = new System.Security.Claims.ClaimsPrincipal(oauthIdentity);
            Assert.True(NetPress.Kernel.Users.UserSecurityPolicy.IsTokenAuthenticated(oauthPrincipal));
            var editModel = await editService.LoadAsync(self.Id, editorOnlyPrincipal, Ct);
            Assert.NotNull(editModel);
            Assert.False(editModel.CanResetPassword);

            // 混合 Bearer + 他人 Cookie 调用 DestroyAsync 不得给 Bearer 用户签发新 Cookie
            var tokens = scope.ServiceProvider.GetRequiredService<IAccessTokenService>();
            var pat = await tokens.CreateAsync(self.Id, "mix-test", cancellationToken: Ct);
            var victimLogin = await site.Site.SendAsync(new TestRequest("/api/v1/account/login")
            {
                Method = "POST",
                ContentType = "application/json",
                Body = System.Text.Json.JsonSerializer.Serialize(new { userName = recipient.UserName, password = AdminSite.Password }),
            }, Ct);
            var victimCookie = victimLogin.Headers.SetCookie.Select(static c => c!.Split(';')[0]).FirstOrDefault(static c => c.StartsWith("np_auth=", StringComparison.Ordinal));
            var mixPage = await site.Site.SendAsync(new TestRequest("/admin/account")
            {
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Authorization"] = "Bearer " + pat.Secret,
                    ["Cookie"] = victimCookie ?? "",
                },
            }, Ct);
            var mixCsrf = TokenPattern().Match(mixPage.Body).Groups[1].Value;
            var mixCsrfCookie = mixPage.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
            var destroyMix = await site.Site.SendAsync(new TestRequest(AccountActionEndpoints.Path)
            {
                Method = "POST",
                ContentType = "application/x-www-form-urlencoded",
                Body = $"action={AccountActionEndpoints.DestroySessions}&ajax=1&__RequestVerificationToken={Uri.EscapeDataString(mixCsrf)}",
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Authorization"] = "Bearer " + pat.Secret,
                    ["Cookie"] = string.IsNullOrEmpty(victimCookie) ? mixCsrfCookie : $"{victimCookie}; {mixCsrfCookie}",
                },
            }, Ct);
            Assert.Equal(StatusCodes.Status200OK, destroyMix.StatusCode);
            Assert.DoesNotContain(destroyMix.Headers.SetCookie, static c => c!.StartsWith("np_auth=", StringComparison.Ordinal));

            // —— 步骤：应用管理页将 offline_access 与后台能力分区展示与提交 ——
            var appsPage = await site.GetAsync(Services.ApplicationAdminService.PagePath, site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, appsPage.StatusCode);
            Assert.Contains("name=\"offlineAccess\"", appsPage.Body, StringComparison.Ordinal);
            Assert.Contains("com.example.app:/callback", appsPage.Body, StringComparison.Ordinal);
            var appsCsrf = TokenPattern().Match(appsPage.Body).Groups[1].Value;
            var appsCsrfCookie = appsPage.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
            var createApp = await site.Site.SendAsync(new TestRequest(Services.ApplicationAdminService.ActionPath)
            {
                Method = "POST",
                User = site.Admin,
                ContentType = "application/x-www-form-urlencoded",
                Body = $"action=create&name={Uri.EscapeDataString("后台离线客户端")}&redirectUris={Uri.EscapeDataString("com.example.app:/callback")}&offlineAccess=true&scopes=content%3Apost%3Acreate&__RequestVerificationToken={Uri.EscapeDataString(appsCsrf)}",
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = appsCsrfCookie },
            }, Ct);
            Assert.Equal(StatusCodes.Status302Found, createApp.StatusCode);
            var appsAfter = await site.GetAsync(Services.ApplicationAdminService.PagePath, site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, appsAfter.StatusCode);
            Assert.Contains("后台离线客户端", appsAfter.Body, StringComparison.Ordinal);
            Assert.Contains("np-badge", appsAfter.Body, StringComparison.Ordinal);
            Assert.Contains("<code>offline_access</code>", appsAfter.Body, StringComparison.Ordinal);
            Assert.Contains("<code>content:post:create</code>", appsAfter.Body, StringComparison.Ordinal);

            // —— 步骤：用户列表扩展列、屏幕选项、分组筛选、数值排序、行操作与编辑页顶栏联动 ——
            var coreDb = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await coreDb.Database.ExecuteSqlRawAsync(
                """
                CREATE TABLE IF NOT EXISTS test_members (
                    user_id INTEGER PRIMARY KEY,
                    tier TEXT NOT NULL,
                    is_active INTEGER NOT NULL,
                    balance_cents INTEGER NULL
                );
                CREATE TABLE IF NOT EXISTS test_community (
                    user_id INTEGER PRIMARY KEY,
                    level TEXT NOT NULL
                );
                """,
                Ct);

            var bulk000 = (await userDir.FindByNameAsync("bulk000", Ct))!;
            var bulk001 = (await userDir.FindByNameAsync("bulk001", Ct))!;
            var bulk002 = (await userDir.FindByNameAsync("bulk002", Ct))!;
            await coreDb.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT OR REPLACE INTO test_members (user_id, tier, is_active, balance_cents) VALUES
                    ({self.Id}, 'vip', 1, 9900),
                    ({recipient.Id}, 'vip', 1, 5000),
                    ({bulk000.Id}, 'basic', 1, 0),
                    ({bulk001.Id}, 'expired', 0, -250),
                    ({bulk002.Id}, 'vip', 1, NULL);
                INSERT OR REPLACE INTO test_community (user_id, level) VALUES
                    ({self.Id}, 'core'),
                    ({recipient.Id}, 'core'),
                    ({bulk000.Id}, 'guest');
                """,
                Ct);

            var nowUtc = TimeProvider.System.GetUtcNow().UtcDateTime;
            var baseLoginUtc = new DateTime(nowUtc.Ticks - (nowUtc.Ticks % TimeSpan.TicksPerMicrosecond), DateTimeKind.Utc);
            var adminLoginUtc = baseLoginUtc.AddMinutes(10);
            var bulk000LoginUtc = baseLoginUtc.AddMinutes(5);
            var recipientLoginUtc = baseLoginUtc.AddMinutes(1);
            await coreDb.UserProfiles.Where(p => p.UserId == self.Id).ExecuteUpdateAsync(
                s => s.SetProperty(static p => p.LastLoginAt, adminLoginUtc).SetProperty(static p => p.LastLoginIp, "2001:db8::1"),
                Ct);
            await coreDb.UserProfiles.Where(p => p.UserId == bulk000.Id).ExecuteUpdateAsync(
                s => s.SetProperty(static p => p.LastLoginAt, bulk000LoginUtc).SetProperty(static p => p.LastLoginIp, "203.0.113.25"),
                Ct);
            await coreDb.UserProfiles.Where(p => p.UserId == recipient.Id).ExecuteUpdateAsync(
                s => s.SetProperty(static p => p.LastLoginAt, recipientLoginUtc).SetProperty(static p => p.LastLoginIp, "203.0.113.9"),
                Ct);
            var clock = scope.ServiceProvider.GetRequiredService<Services.AdminClock>();

            var tracker = scope.ServiceProvider.GetRequiredService<MembersProbeTracker>();
            tracker.Reset();

            // 原生 UID（左对齐）、紧凑注册/最后登录时间、默认隐藏的最后登录 IP（受 site:diagnostics 门控）、单对话框 ListScreenOptions、同页仅 1 次批量加载
            var extList = await site.GetAsync("/admin/users", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, extList.StatusCode);
            Assert.Equal(1, tracker.ColumnLoadCalls);
            Assert.Equal(20, tracker.LastLoadedUsersCount);
            Assert.Equal(1, Regex.Count(extList.Body, "id=\"np-saved-list-views\""));
            Assert.Contains("data-np-col=\"id\"", extList.Body, StringComparison.Ordinal);
            Assert.DoesNotMatch("<th[^>]*class=\"[^\"]*np-col-num[^\"]*\"[^>]*data-np-col=\"id\"", extList.Body);
            Assert.Contains("data-np-col=\"registered\"", extList.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-col=\"last-login\"", extList.Body, StringComparison.Ordinal);
            Assert.DoesNotMatch("<th[^>]*data-np-col=\"last-login\"[^>]*hidden", extList.Body);
            Assert.Matches("<th[^>]*data-np-col=\"last-login-ip\"[^>]*hidden", extList.Body);
            Assert.Contains("data-np-col=\"test.members.status\"", extList.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-col=\"test.community.status\"", extList.Body, StringComparison.Ordinal);
            Assert.Matches("<th[^>]*data-np-col=\"test\\.members\\.balance\"[^>]*hidden", extList.Body);
            Assert.DoesNotContain("pg-list__compact-sort", extList.Body, StringComparison.Ordinal);

            // 动态文本 HTML 编码防 XSS，且非法外链/穿越链在列单元格中降级为纯文本、在行操作中被过滤
            Assert.DoesNotContain("<script>alert(1)</script>", extList.Body, StringComparison.Ordinal);
            Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", extList.Body, StringComparison.Ordinal);
            var selfRow = UserRow(extList.Body, "admin");
            Assert.Contains(">" + clock.Tabular(self.CreatedAt) + "</time>", selfRow, StringComparison.Ordinal);
            Assert.Contains($"title=\"{clock.TabularFull(adminLoginUtc)}\">{clock.Tabular(adminLoginUtc)}</time>", WebUtility.HtmlDecode(selfRow), StringComparison.Ordinal);
            var bulk001Row = UserRow(extList.Body, "bulk001");
            Assert.Contains("data-np-col=\"last-login\"", bulk001Row, StringComparison.Ordinal);
            Assert.Contains("<span aria-hidden=\"true\">—</span>", bulk001Row, StringComparison.Ordinal);
            Assert.Contains($"href=\"/admin/members/user?id={self.Id}\"", selfRow, StringComparison.Ordinal);
            Assert.Contains(">会员资产</a>", selfRow, StringComparison.Ordinal);
            Assert.DoesNotContain("https://evil.test", selfRow, StringComparison.Ordinal);
            Assert.DoesNotContain("javascript:alert", selfRow, StringComparison.Ordinal);
            Assert.DoesNotContain("//evil.test", selfRow, StringComparison.Ordinal);
            Assert.DoesNotContain("/admin/../logout", selfRow, StringComparison.Ordinal);
            Assert.DoesNotContain("/admin/%2e%2e/logout", selfRow, StringComparison.Ordinal);

            // 用户名可切倒序、UID / 注册时间 / 最后登录时间可正倒序（NULL 固定排末尾）
            var orderDesc = await site.GetAsync("/admin/users?order=-username", site.Admin, Ct);
            Assert.Contains("aria-sort=\"descending\"", orderDesc.Body, StringComparison.Ordinal);
            var orderIdDesc = await site.GetAsync("/admin/users?order=-id", site.Admin, Ct);
            var firstIdRow = RowPattern().Matches(orderIdDesc.Body).First(static m => m.Value.Contains("data-np-col-primary", StringComparison.Ordinal)).Value;
            Assert.Contains($">{editorOnly.Id}<", firstIdRow, StringComparison.Ordinal);
            var orderRegAsc = await site.GetAsync("/admin/users?order=registered", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, orderRegAsc.StatusCode);

            var lastLoginDescBody = TableBody((await site.GetAsync("/admin/users?order=-last-login", site.Admin, Ct)).Body);
            var descAdminPos = lastLoginDescBody.IndexOf("admin显示名", StringComparison.Ordinal);
            var descBulk000Pos = lastLoginDescBody.IndexOf(bulk000.UserName + "显示名", StringComparison.Ordinal);
            var descRecipientPos = lastLoginDescBody.IndexOf(recipient.UserName + "显示名", StringComparison.Ordinal);
            var descEditorOnlyPos = lastLoginDescBody.IndexOf(editorOnly.UserName, StringComparison.Ordinal);
            Assert.True(descAdminPos >= 0 && descAdminPos < descBulk000Pos);
            Assert.True(descBulk000Pos < descRecipientPos);
            Assert.True(descRecipientPos < descEditorOnlyPos);
            var lastLoginAscBody = TableBody((await site.GetAsync("/admin/users?order=last-login", site.Admin, Ct)).Body);
            var ascRecipientPos = lastLoginAscBody.IndexOf(recipient.UserName + "显示名", StringComparison.Ordinal);
            var ascBulk000Pos = lastLoginAscBody.IndexOf(bulk000.UserName + "显示名", StringComparison.Ordinal);
            var ascAdminPos = lastLoginAscBody.IndexOf("admin显示名", StringComparison.Ordinal);
            var ascBulk001Pos = lastLoginAscBody.IndexOf(bulk001.UserName + "显示名", StringComparison.Ordinal);
            Assert.True(ascRecipientPos >= 0 && ascRecipientPos < ascBulk000Pos);
            Assert.True(ascBulk000Pos < ascAdminPos);
            Assert.True(ascAdminPos < ascBulk001Pos);

            // 屏幕选项保存「全部显示」后，默认隐藏列不再输出 hidden；不带 known= 的旧版 cookie 仍维持默认隐藏新列
            var csrfToken = TokenPattern().Match(extList.Body).Groups[1].Value;
            var csrfCookie = extList.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
            var screenSave = await site.Site.SendAsync(new TestRequest(ScreenOptionsEndpoints.Path)
            {
                Method = "POST",
                User = site.Admin,
                ContentType = "application/x-www-form-urlencoded",
                Body = string.Join('&', new (string Key, string Value)[]
                {
                    ("list", "users"),
                    ("returnUrl", "/admin/users"),
                    ("perPage", "20"),
                    ("columns", "id"),
                    ("columns", "display-name"),
                    ("columns", "email"),
                    ("columns", "role"),
                    ("columns", "registered"),
                    ("columns", "last-login"),
                    ("columns", "last-login-ip"),
                    ("columns", "test.members.status"),
                    ("columns", "test.members.balance"),
                    ("columns", "test.community.status"),
                    ("show", "id"),
                    ("show", "display-name"),
                    ("show", "email"),
                    ("show", "role"),
                    ("show", "registered"),
                    ("show", "last-login"),
                    ("show", "last-login-ip"),
                    ("show", "test.members.status"),
                    ("show", "test.members.balance"),
                    ("show", "test.community.status"),
                    ("__RequestVerificationToken", csrfToken),
                }.Select(static kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))),
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = csrfCookie },
            }, Ct);
            Assert.Equal(StatusCodes.Status302Found, screenSave.StatusCode);
            var screenCookie = screenSave.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_screen_users=", StringComparison.Ordinal));
            var shownAll = await site.Site.SendAsync(new TestRequest("/admin/users")
            {
                User = site.Admin,
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = screenCookie },
            }, Ct);
            Assert.DoesNotMatch("<th[^>]*data-np-col=\"test\\.members\\.balance\"[^>]*hidden", shownAll.Body);
            Assert.DoesNotMatch("<th[^>]*data-np-col=\"last-login-ip\"[^>]*hidden", shownAll.Body);
            Assert.Contains("2001:db8::1", shownAll.Body, StringComparison.Ordinal);
            Assert.Contains("203.0.113.25", shownAll.Body, StringComparison.Ordinal);

            // 空页仍保留列头、屏幕选项、排序链接，且不触发 LoadAsync
            tracker.Reset();
            var emptyExt = await site.GetAsync("/admin/users?q=missing-ext-user-xyz", site.Admin, Ct);
            Assert.Equal(0, tracker.ColumnLoadCalls);
            Assert.Contains("data-np-col=\"test.members.status\"", emptyExt.Body, StringComparison.Ordinal);
            Assert.Contains("name=\"uf.test.members.tier\"", emptyExt.Body, StringComparison.Ordinal);
            Assert.Contains("colspan=\"10\"", emptyExt.Body, StringComparison.Ordinal);

            // 分组下拉筛选 + 搜索（含纯数字 UID）+ 数字排序联动，无重复隐藏字段，芯片单删与清空全部生效
            var combined = await site.GetAsync("/admin/users?uf.test.members.tier=vip&uf.test.community.tier=active&order=-computed:test.members.balance", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, combined.StatusCode);
            var combinedBody = TableBody(combined.Body);
            Assert.Contains("admin显示名", combinedBody, StringComparison.Ordinal);
            Assert.Contains(recipient.UserName + "显示名", combinedBody, StringComparison.Ordinal);
            Assert.DoesNotContain(bulk000.UserName + "显示名", combinedBody, StringComparison.Ordinal);
            Assert.DoesNotContain(bulk002.UserName + "显示名", combinedBody, StringComparison.Ordinal);
            Assert.DoesNotContain("type=\"hidden\" name=\"uf.test.members.tier\"", combined.Body, StringComparison.Ordinal);
            Assert.Contains("np-filterbar", combined.Body, StringComparison.Ordinal);
            Assert.Contains("href=\"/admin/users?order=-computed%3Atest.members.balance&amp;uf.test.community.tier=active\"", combined.Body, StringComparison.Ordinal);
            Assert.Contains("href=\"/admin/users?order=-computed%3Atest.members.balance\">清除筛选</a>", combined.Body, StringComparison.Ordinal);
            Assert.True(combinedBody.IndexOf("admin显示名", StringComparison.Ordinal) < combinedBody.IndexOf(recipient.UserName + "显示名", StringComparison.Ordinal));

            var ascNumeric = await site.GetAsync("/admin/users?uf.test.members.tier=active&order=computed:test.members.balance", site.Admin, Ct);
            var ascBody = TableBody(ascNumeric.Body);
            Assert.True(ascBody.IndexOf(bulk000.UserName + "显示名", StringComparison.Ordinal) < ascBody.IndexOf(recipient.UserName + "显示名", StringComparison.Ordinal));
            Assert.True(ascBody.IndexOf(recipient.UserName + "显示名", StringComparison.Ordinal) < ascBody.IndexOf("admin显示名", StringComparison.Ordinal));
            Assert.True(ascBody.IndexOf("admin显示名", StringComparison.Ordinal) < ascBody.IndexOf(bulk002.UserName + "显示名", StringComparison.Ordinal));

            // 纯数字 UID 搜索与筛选组合
            var uidFiltered = await site.GetAsync($"/admin/users?q={recipient.Id}&uf.test.members.tier=vip", site.Admin, Ct);
            var uidFilteredBody = TableBody(uidFiltered.Body);
            Assert.Contains(recipient.UserName + "显示名", uidFilteredBody, StringComparison.Ordinal);
            Assert.DoesNotContain("admin显示名", uidFilteredBody, StringComparison.Ordinal);

            // 权限边界：仅拥有 users:list 但无 members:view / site:diagnostics 的编辑者，URL 探测与登录 IP 均不得生效或泄露，空态 colspan 仍准确
            var unauthProbe = await site.GetAsync("/admin/users?uf.test.members.tier=vip&order=-computed:test.members.balance", editorOnlyPrincipal, Ct);
            Assert.Equal(StatusCodes.Status200OK, unauthProbe.StatusCode);
            Assert.DoesNotContain("data-np-col=\"test.members.status\"", unauthProbe.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("name=\"uf.test.members.tier\"", unauthProbe.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("会员资产", unauthProbe.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("data-np-col=\"last-login-ip\"", unauthProbe.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("value=\"last-login-ip\"", unauthProbe.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("2001:db8::1", unauthProbe.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("203.0.113.25", unauthProbe.Body, StringComparison.Ordinal);
            Assert.Contains(bulk001.UserName + "显示名", TableBody(unauthProbe.Body), StringComparison.Ordinal);

            var unauthEmpty = await site.GetAsync("/admin/users?q=missing-ext-user-xyz", editorOnlyPrincipal, Ct);
            Assert.Contains("colspan=\"8\"", unauthEmpty.Body, StringComparison.Ordinal);

            // 筛选执行失败时禁止静默扩大结果集并隐藏批量操作
            var brokenFilter = await site.GetAsync("/admin/users?uf.test.members.tier=broken", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, brokenFilter.StatusCode);
            Assert.Contains("筛选执行失败", brokenFilter.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("name=\"changeit\"", brokenFilter.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("admin显示名", TableBody(brokenFilter.Body), StringComparison.Ordinal);

            // 删除确认页带着列表筛选参数进入时，候选接收者不受列表会员筛选限制
            var deleteWithFilters = await site.GetAsync($"/admin/users?uf.test.members.tier=vip&order=-id&page=2&delete={recipient.Id}", site.Admin, Ct);
            Assert.Contains("将所有内容归属给", deleteWithFilters.Body, StringComparison.Ordinal);
            Assert.Contains(bulk001.UserName, deleteWithFilters.Body, StringComparison.Ordinal);

            // 编辑页顶栏复用行操作（不依赖 users:create），同时展示只读注册/最后登录信息（IP 仅对 site:diagnostics 可见）；新建页不调用行操作钩子
            await roles.GrantAsync("user-edit-only", [MembersListProbePlugin.ViewCapability], Ct);
            tracker.Reset();
            var editPage = await site.GetAsync($"/admin/users/{recipient.Id}", editorOnlyPrincipal, Ct);
            Assert.Equal(StatusCodes.Status200OK, editPage.StatusCode);
            Assert.Equal(1, tracker.EditRowActionCalls);
            Assert.DoesNotContain("href=\"/admin/users/new\"", editPage.Body, StringComparison.Ordinal);
            Assert.Contains($"href=\"/admin/members/user?id={recipient.Id}\"", editPage.Body, StringComparison.Ordinal);
            Assert.Contains(">会员资产</a>", editPage.Body, StringComparison.Ordinal);
            Assert.Contains("注册时间", editPage.Body, StringComparison.Ordinal);
            Assert.Contains("最后登录时间", editPage.Body, StringComparison.Ordinal);
            Assert.Contains("class=\"pg-user__time\"", editPage.Body, StringComparison.Ordinal);
            Assert.Contains(">" + clock.Tabular(recipientLoginUtc) + "</time>", editPage.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("最后登录 IP", editPage.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("203.0.113.9", editPage.Body, StringComparison.Ordinal);

            var adminEditPage = await site.GetAsync($"/admin/users/{recipient.Id}", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, adminEditPage.StatusCode);
            Assert.Contains("最后登录 IP", adminEditPage.Body, StringComparison.Ordinal);
            Assert.Contains("class=\"pg-user__ip\"", adminEditPage.Body, StringComparison.Ordinal);
            Assert.Contains("203.0.113.9", adminEditPage.Body, StringComparison.Ordinal);

            tracker.Reset();
            var newPage = await site.GetAsync("/admin/users/new", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, newPage.StatusCode);
            Assert.Equal(0, tracker.EditRowActionCalls);
        }
    }

    /// <summary>只用于选择器的免登录账号：一批落库，不为每个候选执行密码哈希。</summary>
    private static async Task SeedRecipients(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var firstId = await db.Users.MaxAsync(static user => user.Id, Ct) + 1;
        for (var index = 0; index < 105; index++)
        {
            var name = "bulk" + index.ToString("D3", CultureInfo.InvariantCulture);
            var email = name + "@recipients.example";
            db.Users.Add(new UserRecord { Id = firstId + index, UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant() });
            db.UserProfiles.Add(new UserProfileRecord { UserId = firstId + index, DisplayName = name + "显示名", Slug = name, Fields = "{}" });
        }

        await db.SaveChangesAsync(Ct);
    }

    private static string TableBody(string html)
    {
        var start = html.IndexOf("<tbody>", StringComparison.Ordinal);
        var end = start < 0 ? -1 : html.IndexOf("</tbody>", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "Expected <tbody>...</tbody> in user list HTML.");
        return html[start..end];
    }

    private static string UserRow(string html, string name) =>
        RowPattern().Matches(html).Single(match => match.Value.Contains($">{name}</a>", StringComparison.Ordinal)).Value;

    private static string[] ReassignOptions(string html) =>
        [.. OptionPattern().Matches(ReassignSelectPattern().Match(html).Value).Select(static m => m.Groups[1].Value).Where(static value => value.Length > 0)];

    private static IEnumerable<string> Links(string html) =>
        LinkPattern().Matches(html).Select(static match => WebUtility.HtmlDecode(match.Groups[1].Value)).Distinct(StringComparer.Ordinal);

    private static void AssertFlashError(TestResponse response) =>
        Assert.Contains(response.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("error", StringComparison.Ordinal));

    /// <summary>带防伪令牌提交用户动作：先以同一身份 GET 一个后台页取令牌与 cookie（令牌绑身份）。</summary>
    private static async Task<TestResponse> Post(AdminSite site, Dictionary<string, string> fields, bool asEditor = false)
    {
        var user = asEditor ? site.Editor : site.Admin;
        var page = await site.GetAsync(asEditor ? "/admin" : "/admin/users", user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        fields["__RequestVerificationToken"] = token;
        return await site.FormAsync(
            UserActionEndpoints.UsersPath,
            fields,
            user,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
            Ct);
    }

    /// <summary>同名多值（ids）：自己拼字段列表提交。</summary>
    private static async Task<TestResponse> PostList(AdminSite site, IReadOnlyList<(string Name, string Value)> fields)
    {
        var page = await site.GetAsync("/admin/users", site.Admin, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return await site.Site.SendAsync(new TestRequest(UserActionEndpoints.UsersPath)
        {
            Method = "POST",
            User = site.Admin,
            Body = string.Join('&', fields.Append((Name: "__RequestVerificationToken", Value: token)).Select(static f => Uri.EscapeDataString(f.Name) + "=" + Uri.EscapeDataString(f.Value))),
            ContentType = "application/x-www-form-urlencoded",
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
        }, Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<select[^>]*name=\"reassignTo\"[\\s\\S]*?</select>")]
    private static partial Regex ReassignSelectPattern();

    [GeneratedRegex("<option value=\"(\\d*)\"")]
    private static partial Regex OptionPattern();

    [GeneratedRegex("<tr\\b[^>]*>[\\s\\S]*?</tr>")]
    private static partial Regex RowPattern();

    [GeneratedRegex("<img\\b[^>]*>")]
    private static partial Regex ImagePattern();

    [GeneratedRegex("href=\"([^\"]+)\"")]
    private static partial Regex LinkPattern();
}

internal sealed class MembersProbeTracker
{
    public int ColumnLoadCalls { get; private set; }
    public int LastLoadedUsersCount { get; private set; }
    public int EditRowActionCalls { get; private set; }

    public void RecordColumns(int usersCount)
    {
        ColumnLoadCalls++;
        LastLoadedUsersCount = usersCount;
    }

    public void RecordEditActions() => EditRowActionCalls++;

    public void Reset()
    {
        ColumnLoadCalls = 0;
        LastLoadedUsersCount = 0;
        EditRowActionCalls = 0;
    }
}

public sealed class MembersListProbePlugin : Plugin
{
    public const string ViewCapability = "members:view";

    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        services.AddSingleton<MembersProbeTracker>();
    }

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(ViewCapability, "查看会员列与筛选", CoreRoles.Administrator);

        shell.Hooks.FilterAsync(UserHooks.AdminColumns, static (sets, _, _) =>
        {
            UserAdminColumnSet set = new(
                "test.members",
                [
                    new UserAdminColumn("status", "会员状态")
                    {
                        Order = 100,
                        Capability = ViewCapability,
                    },
                    new UserAdminColumn("balance", "钱包余额")
                    {
                        Align = AdminAlign.End,
                        Order = 110,
                        DefaultHidden = true,
                        Capability = ViewCapability,
                        NumberOrder = new UserNumericOrder($"SELECT user_id, balance_cents AS sort_value FROM test_members", Descending: true),
                    },
                ],
                LoadColumnsAsync);
            return ValueTask.FromResult<IReadOnlyList<UserAdminColumnSet>>([.. sets, set]);
        }, id: "members-columns");

        shell.Hooks.FilterAsync(UserHooks.AdminFilters, static (groups, _, _) =>
        {
            UserAdminFilterGroup group = new(
                "test.members",
                "tier",
                "会员状态",
                [
                    new UserAdminFilterOption("active", "有效会员", static (_, _, _) =>
                        ValueTask.FromResult(new UserRelationalFilter($"SELECT user_id FROM test_members WHERE is_active = {1}"))),
                    new UserAdminFilterOption("vip", "VIP 会员", static (_, _, _) =>
                        ValueTask.FromResult(new UserRelationalFilter($"SELECT user_id FROM test_members WHERE tier = {"vip"}"))),
                    new UserAdminFilterOption("non-member", "非会员", static (_, _, _) =>
                        ValueTask.FromResult(new UserRelationalFilter($"SELECT user_id FROM test_members WHERE is_active = {1}", Exclude: true))),
                    new UserAdminFilterOption("broken", "故障筛选", static (_, _, _) =>
                        ValueTask.FromException<UserRelationalFilter>(new InvalidOperationException("simulated filter failure"))),
                ])
            {
                Order = 100,
                Capability = ViewCapability,
            };
            return ValueTask.FromResult<IReadOnlyList<UserAdminFilterGroup>>([.. groups, group]);
        }, id: "members-filters");

        shell.Hooks.FilterAsync(UserHooks.AdminRowActions, static (actions, args, ctx) =>
        {
            if (args.Surface == UserAdminSurface.Edit)
            {
                ctx.Services.GetRequiredService<MembersProbeTracker>().RecordEditActions();
            }

            var list = new List<UserAdminRowAction>(actions);
            foreach (var user in args.Users)
            {
                list.Add(new UserAdminRowAction("test.members", "assets", user.Id, "会员资产", $"/admin/members/user?id={user.Id}")
                {
                    Order = 100,
                    Capability = ViewCapability,
                });
                if (string.Equals(user.UserName, "admin", StringComparison.Ordinal))
                {
                    list.Add(new UserAdminRowAction("test.members", "bad-http", user.Id, "外链测试", "https://evil.test") { Capability = ViewCapability });
                    list.Add(new UserAdminRowAction("test.members", "bad-js", user.Id, "脚本测试", "javascript:alert(1)") { Capability = ViewCapability });
                    list.Add(new UserAdminRowAction("test.members", "bad-proto", user.Id, "双斜杠测试", "//evil.test/x") { Capability = ViewCapability });
                    list.Add(new UserAdminRowAction("test.members", "bad-dot", user.Id, "穿越测试", "/admin/../logout") { Capability = ViewCapability });
                    list.Add(new UserAdminRowAction("test.members", "bad-enc", user.Id, "编码穿越测试", "/admin/%2e%2e/logout") { Capability = ViewCapability });
                }
            }

            return ValueTask.FromResult<IReadOnlyList<UserAdminRowAction>>(list);
        }, id: "members-actions");
    }

    private static ValueTask<IReadOnlyList<UserAdminColumnValues>> LoadColumnsAsync(
        UserAdminList list,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        services.GetRequiredService<MembersProbeTracker>().RecordColumns(list.Users.Count);
        var status = new Dictionary<long, UserAdminCell>();
        var balance = new Dictionary<long, UserAdminCell>();
        foreach (var user in list.Users)
        {
            if (string.Equals(user.UserName, "admin", StringComparison.Ordinal))
            {
                status[user.Id] = new UserAdminCell("永久 VIP")
                {
                    Badge = "有效",
                    BadgeTone = AdminNoticeTone.Success,
                    Secondary = "2099-12-31",
                    Url = "javascript:alert(1)",
                };
                balance[user.Id] = new UserAdminCell("99.00");
            }
            else
            {
                status[user.Id] = new UserAdminCell("普通")
                {
                    Url = $"/admin/members/user?id={user.Id}",
                };
                balance[user.Id] = new UserAdminCell("0.00");
            }
        }

        return ValueTask.FromResult<IReadOnlyList<UserAdminColumnValues>>(
            [
                new UserAdminColumnValues("status", status),
                new UserAdminColumnValues("balance", balance),
            ]);
    }
}

public sealed class CommunityListProbePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.FilterAsync(UserHooks.AdminColumns, static (sets, _, _) =>
        {
            UserAdminColumnSet set = new(
                "test.community",
                [new UserAdminColumn("status", "社区状态") { Order = 120 }],
                static (list, _, _) =>
                {
                    var values = list.Users.ToDictionary(
                        static u => u.Id,
                        static _ => new UserAdminCell("<script>alert(1)</script>")
                        {
                            Badge = "LV1",
                            BadgeTone = AdminNoticeTone.Info,
                            Secondary = "社区",
                        });
                    return ValueTask.FromResult<IReadOnlyList<UserAdminColumnValues>>([new UserAdminColumnValues("status", values)]);
                });
            return ValueTask.FromResult<IReadOnlyList<UserAdminColumnSet>>([.. sets, set]);
        }, id: "community-columns");

        shell.Hooks.FilterAsync(UserHooks.AdminFilters, static (groups, _, _) =>
        {
            UserAdminFilterGroup group = new(
                "test.community",
                "tier",
                "社区等级",
                [
                    new UserAdminFilterOption("active", "核心成员", static (_, _, _) =>
                        ValueTask.FromResult(new UserRelationalFilter($"SELECT user_id FROM test_community WHERE level = {"core"}"))),
                ])
            {
                Order = 120,
            };
            return ValueTask.FromResult<IReadOnlyList<UserAdminFilterGroup>>([.. groups, group]);
        }, id: "community-filters");
    }
}
