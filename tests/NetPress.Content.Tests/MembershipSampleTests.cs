using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Feeds;
using NetPress.Modules.Posts;
using NetPress.Modules.Sitemaps;
using NetPress.Samples.Membership;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同一站点走完会员内容管理、私有阅读、撤权、停用重启与再次启用。</summary>
public sealed class MembershipSampleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 只读会员的内容隔离撤权与插件生命周期()
    {
        TypePluginSource.Entry[] publicPlugins = [typeof(PostsPlugin), typeof(FeedsPlugin), typeof(SitemapsPlugin)];
        TypePluginSource.Entry[] plugins = [.. publicPlugins, typeof(MembershipPlugin)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var roles = site.Services.GetRequiredService<IRoleDirectory>();
        Assert.Equal([MembershipPlugin.ReadCapability], (await roles.FindAsync(MembershipPlugin.MemberRole, Ct))!.Capabilities);
        var memberUser = (await site.Users.SaveAsync(new UserDraft
        {
            UserName = "member",
            Email = "member@example.test",
            Roles = [MembershipPlugin.MemberRole],
        }, TestUsers.Password, Ct)).User!;
        var member = NetPressClaims.ForUser(memberUser.Id, memberUser.UserName);
        const string title = "MembershipSecret <script>alert(1)</script> & title";
        const string body = "MembershipSecret-body";
        const string slug = "membership-secret";
        var readingPath = MembershipPlugin.ReadingPath + "/" + slug;
        var listPath = "/api/v1/content/" + MembershipPlugin.ContentType;

        // 编辑管理独立类型；作者和投稿者不因原有文章能力获得会员文章的写权限。
        foreach (var writer in new[] { users.Author, users.Contributor, member })
        {
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", listPath,
                new { title = "Unauthorized" }, writer, cancellationToken: Ct)).StatusCode);
        }

        var created = await ApiClient.SendAsync(site, "POST", listPath,
            new { title, slug, text = body, status = ContentStatus.Private, authorId = memberUser.Id }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var id = ApiClient.Json(created).GetProperty("id").GetInt64();
        var resourcePath = listPath + "/" + id;
        foreach (var status in new[] { ContentStatus.Published, ContentStatus.Scheduled })
        {
            var rejected = await site.Content.SaveAsync((await site.Content.GetAsync(id, Ct))!.ToDraft() with { Status = status }, Ct);
            Assert.True(rejected.Vetoed);
            Assert.Equal(ContentStatus.Private, (await site.Content.GetAsync(id, Ct))!.Status);
        }

        // 同一入口严格区分身份；标题编码而正文经过区块渲染，私有响应禁止共享缓存。
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, readingPath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, readingPath, users.Subscriber, cancellationToken: Ct)).StatusCode);
        var page = await ApiClient.GetAsync(site, readingPath, member, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.StartsWith("text/html", page.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("private", page.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Contains("no-store", page.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Contains("<h1>" + HtmlEncoder.Default.Encode(title) + "</h1>", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", page.Body, StringComparison.Ordinal);
        Assert.Contains("<p>" + body + "</p>", page.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, resourcePath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, resourcePath, users.Subscriber, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, resourcePath, member, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, listPath + "?status=private", member, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", resourcePath, new { title = "Changed" }, member, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", resourcePath, user: member, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, resourcePath + "/revisions", member, cancellationToken: Ct)).StatusCode);

        foreach (var status in new[] { ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Trashed })
        {
            var hidden = await site.Content.SaveAsync(new ContentDraft(MembershipPlugin.ContentType)
            {
                Title = "MembershipSecret-" + status,
                Slug = "member-" + status,
                Status = status,
                Body = BlockTree.FromText(body),
            }, Ct);
            Assert.False(hidden.Vetoed);
            Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site,
                MembershipPlugin.ReadingPath + "/" + hidden.Content!.Slug, member, cancellationToken: Ct)).StatusCode);
        }

        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, MembershipPlugin.ReadingPath + "/missing", member, cancellationToken: Ct)).StatusCode);
        var protectedContent = await site.Content.SaveAsync(new ContentDraft(MembershipPlugin.ContentType)
        {
            Title = "MembershipSecret-password",
            Slug = "member-password",
            Status = ContentStatus.Private,
            Password = "extra-secret",
            Body = BlockTree.FromText(body),
        }, Ct);
        Assert.False(protectedContent.Vetoed);
        var locked = await ApiClient.GetAsync(site, MembershipPlugin.ReadingPath + "/member-password", member, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, locked.StatusCode);
        Assert.Contains("action=\"" + ContentPassword.FormAction + "\"", locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(body, locked.Body, StringComparison.Ordinal);

        // 公开渠道确实运行并含公开对照文章，会员正文、标题、slug 均不得出现。
        Assert.False((await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "PublicControl",
            Slug = "public-control",
            Status = ContentStatus.Published,
        }, Ct)).Vetoed);
        await AssertPublicIsolationAsync(site, listPath, expectRegistered: true);

        // 撤销角色后沿用原主体发新请求，连曾为作者的核心单条读取也必须拒绝。
        Assert.False((await site.Users.SetRolesAsync(memberUser.Id, [CoreRoles.Subscriber], Ct)).Vetoed);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, readingPath, member, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, resourcePath, member, cancellationToken: Ct)).StatusCode);
        Assert.False((await site.Users.SetRolesAsync(memberUser.Id, [MembershipPlugin.MemberRole], Ct)).Vetoed);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, readingPath, member, cancellationToken: Ct)).StatusCode);

        // 管理员定制角色后停用，再用同一个数据库启动新宿主；内容仍保存为私有。
        _ = await roles.RevokeAsync(MembershipPlugin.MemberRole, [MembershipPlugin.ReadCapability], Ct);
        _ = await roles.GrantAsync(MembershipPlugin.MemberRole, ["sample:custom"], Ct);
        Assert.True((await site.ReloadAsync(publicPlugins, Ct)).Succeeded);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, readingPath, member, cancellationToken: Ct)).StatusCode);
        await AssertPublicIsolationAsync(site, listPath, expectRegistered: false);
        await using var restarted = await factory.CreateAsync(publicPlugins, cancellationToken: Ct);
        Assert.Equal(ContentStatus.Private, (await restarted.Content.GetAsync(id, Ct))!.Status);
        await AssertPublicIsolationAsync(restarted, listPath, expectRegistered: false);
        Assert.True((await restarted.ReloadAsync(plugins, Ct)).Succeeded);
        Assert.Equal(["sample:custom"], (await restarted.Services.GetRequiredService<IRoleDirectory>().FindAsync(MembershipPlugin.MemberRole, Ct))!.Capabilities);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(restarted, readingPath, member, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(restarted, readingPath, users.Editor, cancellationToken: Ct)).StatusCode);
    }

    private static async Task AssertPublicIsolationAsync(NetPress.Testing.TestSite site, string listPath, bool expectRegistered)
    {
        foreach (var path in new[] { "/", "/search?q=MembershipSecret", "/api/v1/search?q=MembershipSecret", "/api/v1/content/post", "/feed", "/feed/atom", "/sitemap.xml", "/sitemap-post.xml" })
        {
            var response = await ApiClient.GetAsync(site, path, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.DoesNotContain("MembershipSecret-body", response.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(HtmlEncoder.Default.Encode("MembershipSecret <script>alert(1)</script> & title"), response.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("membership-secret", response.Body, StringComparison.Ordinal);
        }

        Assert.Contains("PublicControl", (await ApiClient.GetAsync(site, "/", cancellationToken: Ct)).Body, StringComparison.Ordinal);
        var list = await ApiClient.GetAsync(site, listPath, cancellationToken: Ct);
        Assert.Equal(expectRegistered ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, list.StatusCode);
        if (expectRegistered)
        {
            Assert.Empty(ApiClient.Json(list).GetProperty("items").EnumerateArray());
        }

        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/membership-secret", cancellationToken: Ct)).StatusCode);
    }
}
