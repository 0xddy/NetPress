using Microsoft.AspNetCore.Http;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>插件详情页（35 P21）：内置模块的清单、依赖关系、权限声明、已安装版本表；不存在 404；没有能力 403；<c>add</c> 不被当成插件 ID。</summary>
public sealed class PluginDetailTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员看到内置插件的详情()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);

        // 文章：没有依赖；评论依赖它，所以「依赖它的插件」里有评论；内置模块没有独立的安装包
        var posts = await site.GetAsync("/admin/plugins/netpress.posts", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, posts.StatusCode);
        var postsHtml = posts.Body;
        Assert.Contains("<h1 class=\"np-h1\">文章与页面</h1>", postsHtml, StringComparison.Ordinal);
        Assert.Contains("<strong>状态：</strong><span class=\"pg-pinfo__status is-active\">已启用</span>", postsHtml, StringComparison.Ordinal);
        Assert.Contains("netpress.posts", postsHtml, StringComparison.Ordinal);
        Assert.Contains("内置模块", postsHtml, StringComparison.Ordinal);
        Assert.Contains("netpress.comments", postsHtml, StringComparison.Ordinal);   // 依赖它的插件
        Assert.Contains("0.1.0", postsHtml, StringComparison.Ordinal);   // 信息栏「需要 NetPress 版本」
        Assert.Contains("内置模块不能设自动更新。", postsHtml, StringComparison.Ordinal);
        Assert.Contains("内置模块不能卸载。", postsHtml, StringComparison.Ordinal);
        // 其余几块在各自的标签里（照 WordPress 插件信息窗口的标签）
        Assert.Contains("href=\"/admin/plugins/netpress.posts?section=deps\"", postsHtml, StringComparison.Ordinal);
        Assert.Contains("要求宿主", (await site.GetAsync("/admin/plugins/netpress.posts?section=deps", site.Admin, Ct)).Body, StringComparison.Ordinal);   // 文章清单声明了 requires.netpress，没有依赖 / 可选依赖 / 冲突
        Assert.Contains("没有声明权限。", (await site.GetAsync("/admin/plugins/netpress.posts?section=permissions", site.Admin, Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("内置模块，没有独立的安装包。", (await site.GetAsync("/admin/plugins/netpress.posts?section=versions", site.Admin, Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("内置模块不会被熔断。", (await site.GetAsync("/admin/plugins/netpress.posts?section=health", site.Admin, Ct)).Body, StringComparison.Ordinal);
        // 五块内容都渲染出来（脚本就地切标签、详情窗也取这一页）：当前的显示，其余 hidden；整块包在 data-np-modal-content 里
        Assert.Contains("data-np-section=\"description\">", postsHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-section=\"deps\" hidden>", postsHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-tab=\"permissions\"", postsHtml, StringComparison.Ordinal);
        Assert.Contains("<div data-np-modal-content>", postsHtml, StringComparison.Ordinal);
        // 停用按钮存在（已启用），没有「启用」按钮
        Assert.Contains("value=\"disable:netpress.posts\"", postsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"enable:netpress.posts\"", postsHtml, StringComparison.Ordinal);

        // 评论：依赖文章，已启用且满足约束 → 「满足」
        var comments = await site.GetAsync("/admin/plugins/netpress.comments?section=deps", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, comments.StatusCode);
        var commentsHtml = comments.Body;
        Assert.Contains("<h1 class=\"np-h1\">评论</h1>", commentsHtml, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-pinfo__ok\">满足</span>", commentsHtml, StringComparison.Ordinal);
        Assert.Contains("已启用", commentsHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 不存在的插件404且add不是插件ID()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        var missing = await site.GetAsync("/admin/plugins/netpress.nope", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);

        // /admin/plugins/add 是另一个页面（装插件），不该被这个详情页当成插件 ID 吞掉：不会出现详情页特有的「权限声明」卡片
        var add = await site.GetAsync("/admin/plugins/add", site.Admin, Ct);
        Assert.DoesNotContain("<h1 class=\"np-h1\">add</h1>", add.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-pinfo__fyi", add.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有site_plugins能力403()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/plugins/netpress.posts", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
    }
}
