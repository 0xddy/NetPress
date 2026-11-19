using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Localization;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证查询行中的文章作者、头像和空标签在访客页面与编辑器预览中的输出。</summary>
public sealed class AuthorTermsParityTests
{
    [Fact]
    public async Task 查询行按访客和编辑器上下文渲染作者及空标签()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: cancellationToken);
        var principals = await TestUsers.CreateAsync(site, cancellationToken);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<IUserDirectory>();
        var author = Assert.IsType<User>(await users.GetAsync(principals.Author.GetUserId()!.Value, cancellationToken));
        Assert.NotEmpty(author.DisplayName);

        const string title = "AuthorTermsParity 无标签文章";
        var article = await services.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
        {
            Title = title,
            Slug = "author-terms-parity",
            AuthorId = author.Id,
            Status = ContentStatus.Published,
        }, cancellationToken);
        Assert.False(article.Vetoed, string.Join("；", article.Messages));

        var query = new Block
        {
            Type = "core/query",
            Attrs = JsonSerializer.SerializeToElement(new { search = "AuthorTermsParity", perPage = 1, sticky = "ignore" }),
            Children =
            [
                new Block
                {
                    Type = "core/post-template",
                    Children =
                    [
                        new Block { Type = "core/post-title" },
                        new Block { Type = "core/post-terms", Attrs = JsonSerializer.SerializeToElement(new { term = "tag", prefix = "<strong>标签：</strong>", suffix = "<em>。</em>" }) },
                        new Block { Type = "core/post-author-name", Attrs = JsonSerializer.SerializeToElement(new { isLink = true, linkTarget = "_blank" }) },
                        new Block { Type = "core/post-author", Version = 1, Attrs = JsonSerializer.SerializeToElement(new { showAvatar = true }) },
                        new Block { Type = "core/avatar", Attrs = JsonSerializer.Deserialize<JsonElement>("""{"viewportStyles":{"@mobile":{"border":{"width":"5px"}}}}""") },
                    ],
                },
            ],
        };
        var template = "{% layout 'base' %}{% blocks '" + new BlockTree { Blocks = [query] }.ToJson() + "' %}";
        var templateSave = await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/index.liquid", template, cancellationToken);
        Assert.False(templateSave.Vetoed, string.Join("；", templateSave.Messages));

        const string rowSelector = ".np-post-template > li";
        const string termsSelector = ".np-post-terms.taxonomy-tag";
        const string authorLinkSelector = ".np-post-author-name a";
        const string legacyAvatarSelector = "img.np-post-author__avatar-image";
        var visitor = await site.SendAsync("/", cancellationToken);
        Assert.Equal(200, visitor.StatusCode);
        var parser = new HtmlParser();
        using (var document = parser.ParseDocument(visitor.Body))
        {
            var row = Assert.Single(document.QuerySelectorAll(rowSelector));
            Assert.Equal(title, Assert.Single(row.QuerySelectorAll(".np-post-title")).TextContent);
            Assert.Empty(row.QuerySelectorAll(termsSelector));
            var link = Assert.Single(row.QuerySelectorAll(authorLinkSelector));
            Assert.Equal(author.DisplayName, link.TextContent);
            Assert.Equal("/author/" + author.Slug, link.GetAttribute("href"));
            Assert.Equal("_blank", link.GetAttribute("target"));
            Assert.Equal("", Assert.Single(row.QuerySelectorAll(legacyAvatarSelector)).GetAttribute("alt"));
            var avatar = Assert.Single(row.QuerySelectorAll(".np-block-avatar"));
            var viewportClass = Assert.Single(avatar.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
            Assert.Contains($".{viewportClass} img{{border-width:5px!important}}", visitor.Body, StringComparison.Ordinal);
        }

        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = query }, principals.Admin, cancellationToken: cancellationToken);
        Assert.Equal(200, preview.StatusCode);
        using (var document = parser.ParseDocument(ApiClient.Json(preview).GetProperty("html").GetString()!))
        {
            var row = Assert.Single(document.QuerySelectorAll(rowSelector));
            Assert.Equal(title, Assert.Single(row.QuerySelectorAll(".np-post-title")).TextContent);
            var terms = Assert.Single(row.QuerySelectorAll(termsSelector));
            Assert.Equal("标签：" + I18n.Source["PostTerms.NoTags"].Value + "。", terms.TextContent);
            Assert.Equal("标签：", Assert.Single(terms.QuerySelectorAll(".np-post-terms__prefix > strong")).TextContent);
            Assert.Equal("。", Assert.Single(terms.QuerySelectorAll(".np-post-terms__suffix > em")).TextContent);
            Assert.Empty(terms.QuerySelectorAll("a"));
            var link = Assert.Single(row.QuerySelectorAll(authorLinkSelector));
            Assert.Equal(author.DisplayName, link.TextContent);
            Assert.Equal("#author-pseudo-link", link.GetAttribute("href"));
            Assert.False(link.HasAttribute("target"));
            Assert.Equal(author.DisplayName, Assert.Single(row.QuerySelectorAll(legacyAvatarSelector)).GetAttribute("alt"));
        }
    }
}
