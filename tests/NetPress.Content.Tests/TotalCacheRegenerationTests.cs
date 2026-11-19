using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>以真实 SQLite 站点验证匿名整页缓存的编辑重生成与可见性边界。</summary>
public sealed class TotalCacheRegenerationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 保留普通编辑前的页面_重新验证回填_可见性变更立即失效()
    {
        const string path = "/editorial-regeneration";
        const string relatedPath = "/editorial-related";
        const string originalTitle = "Editorial fixture original title";
        const string originalBody = "Editorial fixture original body";
        const string editedTitle = "Editorial fixture edited title";
        const string editedBody = "Editorial fixture edited body";
        const string protectedTitle = "Editorial fixture title while protected";
        const string reopenedTitle = "Editorial fixture republished title";
        const string reopenedBody = "Editorial fixture republished body";

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EditorialProbePlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var template = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync(
                "aurora", "templates/single.liquid", """
                {% layout 'base' %}
                <article>
                  <h1>{{ content.title }}</h1>
                  <span id="editorial-render">{{ '' | editorial_render }}</span>
                  {{ content.body }}
                  {% if content.slug == 'editorial-related' %}
                    {% query type: 'post', exclude: content.id as related %}
                    {% for item in related %}<h2>{{ item.title }}</h2>{{ item.body }}{% endfor %}
                  {% endif %}
                </article>
                """, Ct);
            Assert.False(template.Vetoed, string.Join("；", template.Messages));
        }

        var post = await SaveAsync(new ContentDraft("post")
        {
            Status = ContentStatus.Published,
            Slug = "editorial-regeneration",
            Title = originalTitle,
            Body = BlockTree.FromText(originalBody),
        });
        await SaveAsync(new ContentDraft("post")
        {
            Status = ContentStatus.Published,
            Slug = "editorial-related",
            Title = "Editorial fixture related page",
        });

        var original = await WarmAsync(originalTitle, originalBody);
        post = await SaveAsync(post.ToDraft() with { Title = editedTitle, Body = BlockTree.FromText(editedBody) });

        var stale = await site.SendAsync(path, Ct);
        AssertPublic(stale, originalTitle, originalBody);
        Assert.DoesNotContain(editedTitle, stale.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(editedBody, stale.Body, StringComparison.Ordinal);
        Assert.Equal("NetPress; hit; detail=editorial-stale", stale.Headers["Cache-Status"].ToString());
        Assert.Contains("no-store", stale.Headers.GetCommaSeparatedValues("Cache-Control"));
        Assert.Equal(original, RenderProbe(stale));

        var revalidated = await site.SendAsync(new TestRequest(path)
        {
            Headers = ApiClient.Headers(("Cache-Control", "no-cache")),
        }, Ct);
        AssertPublic(revalidated, editedTitle, editedBody);
        Assert.DoesNotContain(originalBody, revalidated.Body, StringComparison.Ordinal);
        Assert.NotEqual(original, RenderProbe(revalidated));
        Assert.Equal("NetPress; fwd=uri-miss", revalidated.Headers["Cache-Status"].ToString());

        var fresh = await site.SendAsync(path, Ct);
        AssertPublic(fresh, editedTitle, editedBody);
        Assert.Equal("NetPress; hit", fresh.Headers["Cache-Status"].ToString());
        Assert.Equal(RenderProbe(revalidated), RenderProbe(fresh));

        post = await SaveAsync(post.ToDraft() with { Password = "editorial-fixture-secret", Title = protectedTitle });
        var locked = await site.SendAsync(path, Ct);
        Assert.Equal(StatusCodes.Status200OK, locked.StatusCode);
        Assert.Contains("post-password-form", locked.Body, StringComparison.Ordinal);
        Assert.Contains(protectedTitle, locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(editedTitle, locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(editedBody, locked.Body, StringComparison.Ordinal);
        Assert.NotEqual(RenderProbe(fresh), RenderProbe(locked));

        post = await SaveAsync(post.ToDraft() with { Password = null, Title = reopenedTitle, Body = BlockTree.FromText(reopenedBody) });
        Assert.NotEqual(RenderProbe(fresh), await WarmAsync(reopenedTitle, reopenedBody));
        await WarmRelatedAsync();
        post = await SaveAsync(post.ToDraft() with { Status = ContentStatus.Draft });
        await AssertHiddenAsync(reopenedTitle, reopenedBody);

        post = await SaveAsync(post.ToDraft() with { Status = ContentStatus.Published });
        await WarmAsync(reopenedTitle, reopenedBody);
        await WarmRelatedAsync();
        await SaveAsync(post.ToDraft() with { Status = ContentStatus.Private });
        await AssertHiddenAsync(reopenedTitle, reopenedBody);

        async Task<Content> SaveAsync(ContentDraft draft)
        {
            await using var scope = site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(draft, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            Assert.NotNull(saved.Content);
            return saved.Content;
        }

        async Task<string> WarmAsync(string title, string body)
        {
            var cold = await site.SendAsync(path, Ct);
            AssertPublic(cold, title, body);
            Assert.Equal("NetPress; fwd=uri-miss", cold.Headers["Cache-Status"].ToString());
            var warm = await site.SendAsync(path, Ct);
            AssertPublic(warm, title, body);
            Assert.Equal("NetPress; hit", warm.Headers["Cache-Status"].ToString());
            var marker = RenderProbe(cold);
            Assert.Equal(marker, RenderProbe(warm));
            return marker;
        }

        async Task WarmRelatedAsync()
        {
            var related = await site.SendAsync(relatedPath, Ct);
            var warm = await site.SendAsync(relatedPath, Ct);
            Assert.Equal(StatusCodes.Status200OK, warm.StatusCode);
            Assert.Equal("NetPress; hit", warm.Headers["Cache-Status"].ToString());
            Assert.Equal(RenderProbe(related), RenderProbe(warm));
            Assert.Contains(reopenedTitle, warm.Body, StringComparison.Ordinal);
            Assert.Contains(reopenedBody, warm.Body, StringComparison.Ordinal);
        }

        async Task AssertHiddenAsync(string title, string body)
        {
            var hidden = await site.SendAsync(path, Ct);
            Assert.Equal(StatusCodes.Status404NotFound, hidden.StatusCode);
            Assert.DoesNotContain(title, hidden.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(body, hidden.Body, StringComparison.Ordinal);

            // 关联页本身没有修改，主路由的内容 ID 不变。
            var related = await site.SendAsync(relatedPath, Ct);
            Assert.Equal(StatusCodes.Status200OK, related.StatusCode);
            Assert.Equal("NetPress; fwd=uri-miss", related.Headers["Cache-Status"].ToString());
            Assert.DoesNotContain(title, related.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(body, related.Body, StringComparison.Ordinal);
        }
    }

    private static void AssertPublic(TestResponse response, string title, string body)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains($"<h1>{title}</h1>", response.Body, StringComparison.Ordinal);
        Assert.Contains($"<p>{body}</p>", response.Body, StringComparison.Ordinal);
    }

    private static string RenderProbe(TestResponse response)
    {
        const string startTag = "<span id=\"editorial-render\">";
        Assert.Contains(startTag, response.Body, StringComparison.Ordinal);
        var marker = response.Body.Split(startTag, 2, StringSplitOptions.None)[1].Split("</span>", 2, StringSplitOptions.None)[0];
        Assert.NotEmpty(marker);
        return marker;
    }

    public sealed class EditorialProbePlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddSingleton<IPublicPageCachePolicy, EditorialPagePolicy>();

        public override void Configure(IShellBuilder shell)
        {
            var sequence = 0;
            shell.Liquid.Filter("editorial_render", (_, _, _) => ValueTask.FromResult<object?>(
                Interlocked.Increment(ref sequence)));
        }
    }

    private sealed class EditorialPagePolicy : IPublicPageCachePolicy
    {
        private static readonly PublicPageCacheRule Rule = new(TimeSpan.FromMinutes(5)) { KeepDuringEditorialChanges = true };

        public ValueTask<PublicPageCacheRule?> EvaluateAsync(HttpContext http, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<PublicPageCacheRule?>(Rule);
    }
}
