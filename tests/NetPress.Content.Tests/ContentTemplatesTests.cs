using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Plugins;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>
/// 主题 <c>theme.json</c> 的 <c>templates.custom</c>（16「theme.json」）：清单按内容类型给、文件不在的不算、子主题遮父主题（临时主题目录）；
/// 清单里的名字要合法且不重复，Aurora 给页面的「无标题页面」模板选了之后在模板层级里排第一（默认站点）。
/// </summary>
public sealed class ContentTemplatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 清单按类型给且子主题遮住父主题文件不在的不算()
    {
        var themes = Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));
        CopyDirectory(Path.Combine(SiteFactory.ThemesPath, "aurora"), Path.Combine(themes, "aurora"));

        // 子主题：把父主题的 page-no-title 改名并开放给文章；再声明两个——一个没有文件（不算）、一个不给 for（所有类型都可选）
        var child = Path.Combine(themes, "kid");
        Directory.CreateDirectory(Path.Combine(child, "templates"));
        await File.WriteAllTextAsync(Path.Combine(child, "theme.json"), """
            { "id": "kid", "name": "Kid", "version": "0.1.0", "parent": "aurora",
              "templates": { "custom": [
                { "name": "page-no-title", "title": "无标题", "for": [ "post", "page" ] },
                { "name": "ghost", "title": "没有文件" },
                { "name": "wide" } ] } }
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(child, "templates", "wide.liquid"), "{% layout 'base' %}<main class=\"wide\">{{ content.body }}</main>", Ct);
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, "kid", themes, Ct);
            await using var scope = site.CreateScope();
            var templates = scope.ServiceProvider.GetRequiredService<IContentTemplates>();

            // 页面：父主题的文件 + 子主题的改名；按显示名排（「无」在「wide」前面是因为比 Unicode 码位）；没给 title 的用名字
            Assert.Equal([("page-no-title", "无标题"), ("wide", "wide")], (await templates.ForTypeAsync("page", Ct)).Select(static t => (t.Name, t.Title)).OrderBy(static t => t.Name));
            Assert.Equal(["page-no-title", "wide"], (await templates.ForTypeAsync("post", Ct)).Select(static t => t.Name).OrderBy(static n => n));
            Assert.DoesNotContain(await templates.ForTypeAsync("page", Ct), static t => t.Name == "ghost");
        }
        finally
        {
            Directory.Delete(themes, recursive: true);
        }
    }

    [Fact]
    public async Task 清单里的模板名要合法且Aurora的无标题页面模板排在层级最前()
    {
        // —— 步骤：清单里的模板名要合法且不重复 ——
        var ex = Assert.Throws<PluginManifestException>(static () => ThemeManifest.Parse("""
            { "id": "t", "name": "T", "version": "1.0.0",
              "templates": { "custom": [ { "name": "Bad Name" }, { "name": "ok" }, { "name": "ok" } ] } }
            """));
        Assert.Contains("Bad Name", ex.Message, StringComparison.Ordinal);
        Assert.Contains("重复", ex.Message, StringComparison.Ordinal);
        Assert.True(ThemeManifest.IsValidTemplateName("page-no_title2"));
        Assert.False(ThemeManifest.IsValidTemplateName("templates/x"));

        // —— 步骤：Aurora 给页面一个「无标题页面」模板，选了之后排在层级最前 ——
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var templates = scope.ServiceProvider.GetRequiredService<IContentTemplates>();
            Assert.Equal([("page-no-title", "无标题页面")], (await templates.ForTypeAsync("page", Ct)).Select(static t => (t.Name, t.Title)));
            Assert.Empty(await templates.ForTypeAsync("post", Ct));

            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = await contents.SaveAsync(new ContentDraft("page") { Title = "关于本站", Slug = "about", Status = ContentStatus.Published, Template = "page-no-title" }, Ct);
            Assert.Equal("page-no-title", saved.Content!.Template);
        }

        // 前台：选了的模板先于 single-page-about / single-page / single
        var page = await site.SendAsync("/about", Ct);
        Assert.Equal(200, page.StatusCode);
        Assert.Contains("entry--no-title", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<h1>关于本站</h1>", page.Body, StringComparison.Ordinal);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
