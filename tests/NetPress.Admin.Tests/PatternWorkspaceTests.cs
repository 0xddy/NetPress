using Microsoft.AspNetCore.Http;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>覆盖样板目录和独立预览的访问权限、隔离与真实区块渲染。</summary>
public sealed class PatternWorkspaceTests
{
    /// <summary>管理员能浏览主题样板并预览渲染结果，低权限请求无法访问。</summary>
    [Fact]
    public async Task 主题样板目录与独立预览按权限开放()
    {
        const string workspacePath = "/admin/design/patterns";
        const string previewPath = "/_np/pattern-preview?name=";
        const string heroPreview = previewPath + "aurora%2Fhero";
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);

        var workspace = await site.GetAsync(workspacePath, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, workspace.StatusCode);
        Assert.Contains("data-np-pattern-workspace", workspace.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-pattern-item", workspace.Body, StringComparison.Ordinal);
        Assert.Contains("欢迎横幅", workspace.Body, StringComparison.Ordinal);
        Assert.Contains(heroPreview, workspace.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(workspacePath, site.Subscriber, ct)).StatusCode);

        var preview = await site.GetAsync(heroPreview, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.Equal("no-store", preview.Headers.CacheControl.ToString());
        Assert.Equal("SAMEORIGIN", preview.Headers.XFrameOptions.ToString());
        Assert.Contains("frame-ancestors 'self'", preview.Headers.ContentSecurityPolicy.ToString(), StringComparison.Ordinal);
        Assert.Contains("data-np-pattern-preview inert", preview.Body, StringComparison.Ordinal);
        Assert.Matches("<h2(?:\\s[^>]*)?>欢迎来到 NetPress</h2>", preview.Body);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(heroPreview, null, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(heroPreview, site.Subscriber, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(previewPath + "aurora%2Fmissing", site.Admin, ct)).StatusCode);
    }
}
