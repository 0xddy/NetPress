using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>站点的公开内容 API、第三方标注、头部保留、授权、异常与写入失效使用同一缓存场景。</summary>
public sealed class TotalCacheRestScenarioTests
{
    private const string StatusHeader = "Cache-Status";
    private const string Miss = "NetPress-REST; fwd=uri-miss";
    private const string Hit = "NetPress-REST; hit";

    [Fact]
    public async Task 公开REST缓存命中且保留HTTP协议和访问隔离()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RestCacheScenarioPlugin)], cancellationToken: ct);
        var users = await TestUsers.CreateAsync(site, ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        await SaveAsync("较早文章");
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var post = await SaveAsync("公开缓存夹具");

        const string list = "/api/v1/content/post?pageSize=1&include=author,terms";
        var detail = FormattableString.Invariant($"/api/v1/content/post/{post.Id}");
        var coldHead = await ApiClient.SendAsync(site, HttpMethods.Head, list, cancellationToken: ct);
        Assert.Equal(StatusCodes.Status200OK, coldHead.StatusCode);
        Assert.Equal(Miss, coldHead.Headers[StatusHeader].ToString());
        Assert.Empty(coldHead.Body);
        var listHit = await ReusesAsync(list);
        var listed = ApiClient.Json(listHit).GetProperty("items")[0];
        Assert.Equal("公开缓存夹具", listed.GetProperty("title").GetString());
        Assert.Equal(users.Admin.GetUserId(), listed.GetProperty("author").GetProperty("id").GetInt64());
        Assert.Equal("2", listHit.Headers["X-Total-Count"].ToString());
        Assert.Equal("2", listHit.Headers["X-Total-Pages"].ToString());
        Assert.Contains("rel=\"next\"", listHit.Headers.Link.ToString(), StringComparison.Ordinal);

        var detailHit = await ReusesAsync(detail);
        var etag = detailHit.Headers.ETag.ToString();
        Assert.NotEmpty(etag);
        await AssertHeadAsync(list, listHit);
        await AssertHeadAsync(detail, detailHit);
        var conditional = await GetAsync(detail, headers: ApiClient.Headers((HeaderNames.IfNoneMatch, etag)));
        Assert.Equal(StatusCodes.Status304NotModified, conditional.StatusCode);
        Assert.False(conditional.Headers.ContainsKey(StatusHeader));
        var conditionalHead = await ApiClient.SendAsync(site, HttpMethods.Head, detail,
            headers: ApiClient.Headers((HeaderNames.IfNoneMatch, etag)), cancellationToken: ct);
        Assert.Equal(StatusCodes.Status304NotModified, conditionalHead.StatusCode);
        Assert.False(conditionalHead.Headers.ContainsKey(StatusHeader));
        Assert.Empty(conditionalHead.Body);

        foreach (var path in new[] { detail + "?context=edit", detail + "?preview=true", detail + "?password=probe" })
        {
            Assert.False((await GetAsync(path)).Headers.ContainsKey(StatusHeader));
        }
        Assert.False((await GetAsync(detail, users.Admin)).Headers.ContainsKey(StatusHeader));
        Assert.False((await GetAsync(detail, headers: ApiClient.Headers((HeaderNames.Authorization, "Bearer invalid")))).Headers.ContainsKey(StatusHeader));
        Assert.False((await GetAsync(detail, headers: ApiClient.Headers((HeaderNames.Cookie, "np_postpass=probe")))).Headers.ContainsKey(StatusHeader));
        Assert.Equal(Miss, (await GetAsync(detail, headers: ApiClient.Headers((HeaderNames.UserAgent, "alternate")))).Headers[StatusHeader].ToString());
        Assert.Equal(Hit, (await GetAsync(detail)).Headers[StatusHeader].ToString());

        var updated = await ApiClient.SendAsync(site, "PUT", detail, new { title = "已修改并加密", password = "probe-password" },
            users.Admin, ApiClient.Headers((HeaderNames.IfMatch, etag)), ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        var protectedDetail = await GetAsync(detail);
        var locked = ApiClient.Json(protectedDetail);
        Assert.True(locked.GetProperty("protected").GetBoolean());
        Assert.True(BlockTree.Parse(locked.GetProperty("body").GetRawText()).IsEmpty);
        Assert.False(protectedDetail.Headers.ContainsKey(StatusHeader));
        Assert.Contains("no-store", protectedDetail.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        var protectedList = await GetAsync(list);
        Assert.Equal("已修改并加密", ApiClient.Json(protectedList).GetProperty("items")[0].GetProperty("title").GetString());
        Assert.False(protectedList.Headers.ContainsKey(StatusHeader));

        const string addon = "/api/netpress.tests.rest-cache-scenario-plugin/v1";
        var coldPluginHead = await ApiClient.SendAsync(site, HttpMethods.Head, addon + "/public", cancellationToken: ct);
        Assert.Equal(StatusCodes.Status200OK, coldPluginHead.StatusCode);
        Assert.Equal(Miss, coldPluginHead.Headers[StatusHeader].ToString());
        Assert.Empty(coldPluginHead.Body);
        var publicPlugin = await ReusesAsync(addon + "/public");
        Assert.Equal("public,max-age=60", publicPlugin.Headers.CacheControl.ToString());
        Assert.Equal("\"shared-representation\"", publicPlugin.Headers.ETag.ToString());
        await AssertHeadAsync(addon + "/public", publicPlugin);

        var previewHead = await ApiClient.SendAsync(site, HttpMethods.Head, addon + "/public?preview=true", cancellationToken: ct);
        Assert.Equal(StatusCodes.Status200OK, previewHead.StatusCode);
        Assert.False(previewHead.Headers.ContainsKey(StatusHeader));
        Assert.Empty(previewHead.Body);

        await ReusesAsync(addon + "/separate");
        var separateHead = await ApiClient.SendAsync(site, HttpMethods.Head, addon + "/separate", cancellationToken: ct);
        Assert.Equal(StatusCodes.Status204NoContent, separateHead.StatusCode);
        Assert.False(separateHead.Headers.ContainsKey(StatusHeader));
        Assert.Empty(separateHead.Body);
        foreach (var (path, status) in new (string Path, int Status)[]
        {
            ("/private", StatusCodes.Status200OK), ("/vary", StatusCodes.Status200OK), ("/cookie", StatusCodes.Status200OK),
            ("/large", StatusCodes.Status200OK), ("/unmarked", StatusCodes.Status200OK), ("/filtered", StatusCodes.Status200OK),
            ("/redirect", StatusCodes.Status302Found), ("/missing", StatusCodes.Status404NotFound),
            ("/fault", StatusCodes.Status500InternalServerError), ("/secret", StatusCodes.Status401Unauthorized),
        })
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var response = await GetAsync(addon + path);
                Assert.Equal(status, response.StatusCode);
                Assert.False(response.Headers.ContainsKey(StatusHeader), path);
                if (path == "/large")
                {
                    Assert.Equal(300 * 1024, ApiClient.Json(response).GetProperty("body").GetString()!.Length);
                }
            }
        }
        Assert.Equal(StatusCodes.Status401Unauthorized, (await GetAsync(addon + "/filtered",
            headers: ApiClient.Headers(("X-Probe-Deny", "1")))).StatusCode);

        Task<TestResponse> GetAsync(string path, System.Security.Claims.ClaimsPrincipal? user = null, IReadOnlyDictionary<string, string>? headers = null) =>
            ApiClient.GetAsync(site, path, user, headers, ct);

        async Task<Content> SaveAsync(string title)
        {
            var saved = await store.SaveAsync(new ContentDraft("post")
            {
                Title = title,
                Status = ContentStatus.Published,
                AuthorId = users.Admin.GetUserId(),
                Body = BlockTree.FromText("正文夹具"),
            }, ct);
            return Assert.IsType<Content>(saved.Content);
        }

        async Task AssertHeadAsync(string path, TestResponse get)
        {
            var response = await ApiClient.SendAsync(site, HttpMethods.Head, path, cancellationToken: ct);
            Assert.Equal(get.StatusCode, response.StatusCode);
            Assert.Equal(Hit, response.Headers[StatusHeader].ToString());
            Assert.Empty(response.Body);
            foreach (var header in new[] { HeaderNames.ContentType, HeaderNames.Link, HeaderNames.ETag, "X-Total-Count", "X-Total-Pages" })
            {
                Assert.Equal(get.Headers[header], response.Headers[header]);
            }
        }

        async Task<TestResponse> ReusesAsync(string path)
        {
            var miss = await GetAsync(path);
            var hit = await GetAsync(path);
            Assert.Equal(StatusCodes.Status200OK, miss.StatusCode);
            Assert.Equal(miss.StatusCode, hit.StatusCode);
            Assert.Equal(Miss, miss.Headers[StatusHeader].ToString());
            Assert.Equal(Hit, hit.Headers[StatusHeader].ToString());
            Assert.Equal(miss.Body, hit.Body);
            Assert.Equal(HeaderNames.UserAgent, hit.Headers.Vary.ToString());
            foreach (var header in new[] { HeaderNames.ContentType, HeaderNames.Link, HeaderNames.ETag, "X-Total-Count", "X-Total-Pages" })
            {
                Assert.Equal(miss.Headers[header], hit.Headers[header]);
            }
            return hit;
        }
    }
}

public sealed class RestCacheScenarioPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
        services.AddScoped<IPublicReadCachePolicy, RestPolicy>();

    public override void Configure(IShellBuilder shell) => shell.Api.Map("v1", api =>
    {
        var marker = new OutputCacheAttribute { PolicyName = "netpress.public" };
        api.MapMethods("/public", [HttpMethods.Get, HttpMethods.Head], static (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "public,max-age=60";
            http.Response.Headers.ETag = "\"shared-representation\"";
            return Results.Ok(new { body = "public" });
        }).WithMetadata(marker);
        api.MapGet("/separate", static () => Results.Ok(new { body = "get-only" })).WithMetadata(marker);
        api.MapMethods("/separate", [HttpMethods.Head], static () => Results.NoContent()).WithMetadata(marker);
        api.MapGet("/private", static (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private,no-store";
            return Results.Ok(new { body = "private" });
        }).WithMetadata(marker);
        api.MapGet("/vary", static (HttpContext http) =>
        {
            http.Response.Headers.Vary = HeaderNames.AcceptLanguage;
            return Results.Ok(new { body = "varied" });
        }).WithMetadata(marker);
        api.MapGet("/cookie", static (HttpContext http) =>
        {
            http.Response.Cookies.Append("probe", "value");
            return Results.Ok(new { body = "cookie" });
        }).WithMetadata(marker);
        api.MapGet("/large", static () => Results.Ok(new { body = new string('x', 300 * 1024) })).WithMetadata(marker);
        api.MapGet("/unmarked", static () => Results.Ok(new { body = "unmarked" }));
        api.MapGet("/filtered", static () => Results.Ok(new { body = "filtered" })).WithMetadata(marker)
            .AddEndpointFilter(static (context, next) => context.HttpContext.Request.Headers.ContainsKey("X-Probe-Deny")
                ? ValueTask.FromResult<object?>(Results.Unauthorized()) : next(context));
        api.MapGet("/redirect", static () => Results.Redirect("/")).WithMetadata(marker);
        api.MapGet("/missing", static () => Results.NotFound()).WithMetadata(marker);
        api.MapGet("/fault", static IResult () => throw new InvalidOperationException("REST 场景故障")).WithMetadata(marker);
        api.MapGet("/secret", static () => Results.Ok(new { body = "classified" })).WithMetadata(marker).RequireCapability(Capabilities.SiteSettings);
    });

    private sealed class RestPolicy : IPublicReadCachePolicy
    {
        public ValueTask<PublicPageCacheRule?> EvaluateAsync(string area, HttpContext http, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<PublicPageCacheRule?>(area == PublicReadAreas.Rest
                ? new PublicPageCacheRule(TimeSpan.FromMinutes(2), http.Request.Headers.UserAgent.ToString()) { VaryByHeaders = [HeaderNames.UserAgent] }
                : null);
    }
}
