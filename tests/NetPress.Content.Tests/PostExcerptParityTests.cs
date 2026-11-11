using System.Text.Json;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Localization;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证原生摘要的正文边界，以及独立阅读更多在访客和编辑器查询中的输出。</summary>
public sealed class PostExcerptParityTests
{
    [Fact]
    public async Task 原生摘要按文章上下文取正文且查询预览不输出访客链接()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: cancellationToken);
        var admin = (await TestUsers.CreateAsync(site, cancellationToken)).Admin;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var excerpt = new Block { Type = "core/post-excerpt", Version = 2, Attrs = JsonSerializer.SerializeToElement(new { excerptLength = 55 }) };
        var legacyExcerpt = new Block { Type = "core/post-excerpt", Version = 1, Attrs = JsonSerializer.SerializeToElement(new { length = 7 }) };
        var article = await SaveAsync("ExcerptParity A", "excerpt-parity", new BlockTree
        {
            Blocks =
            [
                new Block
                {
                    Type = "core/group",
                    Children = [new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = "alpha <strong>bravo</strong>" }) }],
                },
                new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { src = "/excerpt-image.png", caption = "图片说明" }) },
                new Block { Type = "core/more" },
                new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = "后续正文" }) },
                excerpt,
            ],
        });
        await SaveAsync("ExcerptParity B", "excerpt-parity-empty", BlockTree.Empty);

        const string excerptSelector = ".np-post-excerpt__excerpt";
        const string readMoreSelector = "a.np-block-read-more";
        var singular = await site.SendAsync("/excerpt-parity", cancellationToken);
        Assert.Equal(200, singular.StatusCode);
        var parser = new HtmlParser();
        using (var document = parser.ParseDocument(singular.Body))
        {
            Assert.Contains(document.QuerySelectorAll("article.entry > p"), static paragraph => paragraph.TextContent == "后续正文");
            Assert.Equal("图片说明", document.QuerySelector("article.entry figcaption")?.TextContent);
            Assert.Equal("alpha bravo 后续正文", document.QuerySelector(excerptSelector)?.TextContent);
        }

        var query = new Block
        {
            Type = "core/query",
            Attrs = JsonSerializer.SerializeToElement(new { search = "ExcerptParity", perPage = 2, sticky = "ignore", orderBy = "title", order = "asc" }),
            Children = [new Block { Type = "core/post-template", Children = [excerpt, legacyExcerpt, new Block { Type = "core/read-more" }] }],
        };
        var template = "{% blocks '" + new BlockTree { Blocks = [query] }.ToJson() + "' %}";
        var templateSave = await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/index.liquid", template, cancellationToken);
        Assert.False(templateSave.Vetoed, string.Join("；", templateSave.Messages));

        var visitor = await site.SendAsync("/", cancellationToken);
        Assert.Equal(200, visitor.StatusCode);
        using (var document = parser.ParseDocument(visitor.Body))
        {
            var rows = Rows(document);
            Assert.Equal(["alpha bravo", "alpha b…"], rows[0].QuerySelectorAll(excerptSelector).Select(static paragraph => paragraph.TextContent));
            Assert.Empty(Assert.Single(rows[1].QuerySelectorAll(excerptSelector)).TextContent);
            var link = Assert.Single(rows[0].QuerySelectorAll(readMoreSelector));
            Assert.Equal("/excerpt-parity", link.GetAttribute("href"));
            Assert.StartsWith(I18n.Source["ContentBoundary.ReadMore"].Value, link.TextContent, StringComparison.Ordinal);
            Assert.Contains(article.Title, Assert.Single(link.QuerySelectorAll(".screen-reader-text")).TextContent, StringComparison.Ordinal);
        }

        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = query }, admin, cancellationToken: cancellationToken);
        Assert.Equal(200, preview.StatusCode);
        using (var document = parser.ParseDocument(ApiClient.Json(preview).GetProperty("html").GetString()!))
        {
            var rows = Rows(document);
            Assert.Equal(["alpha bravo", "alpha b…"], rows[0].QuerySelectorAll(excerptSelector).Select(static paragraph => paragraph.TextContent));
            Assert.Equal("alpha bravo", rows[0].QuerySelector(".np-post-excerpt")?.GetAttribute("data-np-excerpt-source"));
            Assert.Equal(I18n.Source["PostLeafSettings.NoExcerpt"].Value, Assert.Single(rows[1].QuerySelectorAll(excerptSelector)).TextContent);
            Assert.All(document.QuerySelectorAll(readMoreSelector), static link =>
            {
                Assert.Empty(link.TextContent);
                Assert.False(link.HasAttribute("href"));
                Assert.Null(link.QuerySelector(".screen-reader-text"));
            });
            Assert.Equal(2, document.QuerySelectorAll(readMoreSelector).Length);
        }

        async Task<Content> SaveAsync(string title, string slug, BlockTree body)
        {
            var saved = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = title,
                Slug = slug,
                AuthorId = admin.GetUserId(),
                Status = ContentStatus.Published,
                Body = body,
            }, cancellationToken);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return Assert.IsType<Content>(saved.Content);
        }
    }

    private static AngleSharp.Dom.IHtmlCollection<AngleSharp.Dom.IElement> Rows(IHtmlDocument document)
    {
        var rows = document.QuerySelectorAll(".np-post-template > li");
        Assert.Equal(2, rows.Length);
        return rows;
    }
}
