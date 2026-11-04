using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

public sealed class QueryIdentityCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 同一用户不同令牌范围分别缓存_相同身份复用结果()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ScopedQueryPlugin)], cancellationToken: Ct);
        _ = await site.Content.SaveAsync(new ContentDraft("post") { Title = "公开", Status = ContentStatus.Published }, Ct);
        _ = await site.Content.SaveAsync(new ContentDraft("post") { Title = "受限", Status = ContentStatus.Published }, Ct);
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        var query = ContentQuery.For("post").WithStatus(ContentStatus.Published);
        async Task<(ContentPage Full, ContentOutlinePage Outline)> ReadAsync(string scopes, bool noCache = false)
        {
            accessor.HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(NetPressClaims.UserId, "7"), new Claim(NetPressClaims.TokenScopes, scopes)], "token")),
            };
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var intent = query with { NoCache = noCache };
            return (await store.QueryAsync(intent, Ct), await Assert.IsAssignableFrom<IContentOutlineStore>(store).QueryOutlineAsync(intent, Ct));
        }

        try
        {
            var full = await ReadAsync("read:restricted");
            Assert.Equal(2, full.Full.Total);
            Assert.Equal(2, full.Outline.Total);
            var hit = await ReadAsync("read:restricted");
            Assert.Same(full.Full, hit.Full);
            Assert.Same(full.Outline, hit.Outline);
            var limited = await ReadAsync("read:public");
            Assert.Equal(["公开"], limited.Full.Items.Select(static c => c.Title));
            Assert.Equal(["公开"], limited.Outline.Items.Select(static c => c.Title));
            hit = await ReadAsync("read:public");
            Assert.Same(limited.Full, hit.Full);
            Assert.Same(limited.Outline, hit.Outline);
            var uncached = await ReadAsync("read:restricted", noCache: true);
            var uncachedAgain = await ReadAsync("read:restricted", noCache: true);
            Assert.NotSame(full.Full, uncached.Full);
            Assert.NotSame(full.Outline, uncached.Outline);
            Assert.NotSame(uncached.Full, uncachedAgain.Full);
            Assert.NotSame(uncached.Outline, uncachedAgain.Outline);
            Assert.Equal(full.Full.Items, uncached.Full.Items);
            Assert.Equal(full.Outline.Items, uncached.Outline.Items);
            hit = await ReadAsync("read:restricted");
            Assert.Same(full.Full, hit.Full);
            Assert.Same(full.Outline, hit.Outline);

            var saved = await site.Content.SaveAsync(new ContentDraft("post") { Title = "新增公开", Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed);
            var changed = await ReadAsync("read:restricted");
            Assert.NotSame(full.Full, changed.Full);
            Assert.NotSame(full.Outline, changed.Outline);
            Assert.Equal(3, changed.Full.Total);
            Assert.Equal(3, changed.Outline.Total);
            changed = await ReadAsync("read:public");
            Assert.NotSame(limited.Full, changed.Full);
            Assert.NotSame(limited.Outline, changed.Outline);
            Assert.Equal(2, changed.Full.Total);
            Assert.Equal(changed.Full.Items.Select(static c => c.Id), changed.Outline.Items.Select(static c => c.Id));
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }
}

public sealed class ScopedQueryPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) =>
        shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, context) =>
            context.User.HasClaim(NetPressClaims.TokenScopes, "read:restricted") ? rows : rows.Where(static row => row.Title != "受限"), id: "scope");
}
