using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>在完整站点内验证公开重新分派的身份、查询、恢复与请求收尾。</summary>
public sealed class PublicRequestDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 内部重写保留身份重新解析查询恢复原请求且只收尾一次()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(DispatchProbePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            _ = await store.SaveAsync(new ContentDraft("post") { Title = "needle result", Slug = "search-result", Status = ContentStatus.Published }, Ct);
            _ = await store.SaveAsync(new ContentDraft("post") { Title = "hidden draft", Slug = "restricted-draft", Status = ContentStatus.Draft, AuthorId = users.Author.GetUserId() }, Ct);
        }

        var trace = site.Shell.Services.GetRequiredService<DispatchTrace>();
        var search = await site.SendAsync("/dispatch-search?original=outer&q=discarded", users.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, search.StatusCode);
        Assert.Contains("needle result", search.Body, StringComparison.Ordinal);
        Assert.Contains("start:/search:q=needle:tag=one,two", trace.Events);
        Assert.Contains("restore:/dispatch-search?original=outer&q=discarded:same-user=True:original=outer", trace.Events);
        Assert.Equal(1, trace.MainQueries);
        Assert.Equal("complete:200:resolved=True:http=/dispatch-search:route=/search", Assert.Single(trace.Events, static item => item.StartsWith("complete:", StringComparison.Ordinal)));

        // 同一条重写不能借系统身份读取草稿，作者仍可看自己的草稿。
        trace.Clear();
        var anonymous = await site.SendAsync("/dispatch-draft?original=guest", Ct);
        Assert.Equal(StatusCodes.Status404NotFound, anonymous.StatusCode);
        Assert.DoesNotContain("hidden draft", anonymous.Body, StringComparison.Ordinal);
        Assert.Contains("restore:/dispatch-draft?original=guest:same-user=True:original=guest", trace.Events);
        Assert.Single(trace.Events, static item => item.StartsWith("complete:", StringComparison.Ordinal));
        trace.Clear();
        var owner = await site.SendAsync("/dispatch-draft?original=owner", users.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, owner.StatusCode);
        Assert.Contains("hidden draft", owner.Body, StringComparison.Ordinal);
        Assert.Contains("restore:/dispatch-draft?original=owner:same-user=True:original=owner", trace.Events);
        Assert.Single(trace.Events, static item => item.StartsWith("complete:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 开始接管不执行主查询循环八层返回508且解析后拦截优先旧链接()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(DispatchProbePlugin)], cancellationToken: Ct);
        var trace = site.Shell.Services.GetRequiredService<DispatchTrace>();

        var early = await site.SendAsync("/dispatch-early", Ct);
        Assert.Equal(StatusCodes.Status307TemporaryRedirect, early.StatusCode);
        Assert.Equal("/early-target", early.Headers.Location.ToString());
        Assert.Equal(0, trace.MainQueries);
        Assert.DoesNotContain(trace.Events, static item => item.StartsWith("route:", StringComparison.Ordinal) || item.StartsWith("resolved:", StringComparison.Ordinal));
        Assert.StartsWith("complete:307:resolved=False:http=/dispatch-early:", Assert.Single(trace.Events, static item => item.StartsWith("complete:", StringComparison.Ordinal)), StringComparison.Ordinal);

        trace.Clear();
        var loop = await site.SendAsync("/dispatch-loop-1?original=loop", Ct);
        Assert.Equal(StatusCodes.Status508LoopDetected, loop.StatusCode);
        Assert.Equal(8, trace.Events.Count(static item => item.StartsWith("start:/dispatch-loop-", StringComparison.Ordinal)));
        Assert.Equal(0, trace.MainQueries);
        Assert.Contains("restore:/dispatch-loop-1?original=loop:same-user=True:original=loop", trace.Events);
        Assert.Single(trace.Events, static item => item.StartsWith("complete:508:", StringComparison.Ordinal));

        // 旧 slug 已存在时，解析后插件仍有机会先接管；不能被核心 301 抢走。
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = (await store.SaveAsync(new ContentDraft("post") { Title = "Old route", Slug = "dispatch-old-slug", Status = ContentStatus.Published }, Ct)).Content!;
            _ = await store.SaveAsync(saved.ToDraft() with { Slug = "dispatch-new-slug" }, Ct);
        }
        trace.Clear();
        var intercepted = await site.SendAsync("/dispatch-old-slug", Ct);
        Assert.Equal(StatusCodes.Status307TemporaryRedirect, intercepted.StatusCode);
        Assert.Equal("/plugin-wins", intercepted.Headers.Location.ToString());
        Assert.Contains(trace.Events, static item => item.StartsWith("resolved:", StringComparison.Ordinal));
        Assert.Single(trace.Events, static item => item.StartsWith("complete:", StringComparison.Ordinal));
    }
}

/// <summary>只观察真实控制器经过的钩子，不替换查询、存储或身份服务。</summary>
public sealed class DispatchProbePlugin : Plugin
{
    private readonly DispatchTrace _trace = new();

    public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton(_trace);

    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(QueryHooks.Building, (query, args) =>
        {
            if (args.IsMain)
                _trace.MainQueries++;
            return query;
        }, id: "count-main");
        shell.Hooks.Filter(RequestHooks.Routing, (route, _) =>
        {
            _trace.Events.Add("route:" + route.Path);
            return route;
        }, id: "route");
        shell.Hooks.On(RequestHooks.Resolved, (args, _) =>
        {
            _trace.Events.Add("resolved:" + args.Request.Route.Path);
            return ValueTask.CompletedTask;
        }, id: "resolved");
        shell.Hooks.On(RequestHooks.Completed, (args, context) =>
        {
            var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!;
            _trace.Events.Add($"complete:{args.StatusCode}:resolved={args.Request.IsResolved}:http={http.Request.Path}:route={args.Request.Route.Path}");
            return ValueTask.CompletedTask;
        }, id: "completed");
        shell.Hooks.Takeover(RequestHooks.Starting, (http, _) =>
        {
            _trace.Events.Add($"start:{http.Request.Path}:q={http.Request.Query["q"]}:tag={http.Request.Query["tag"]}");
            IResult? result = http.Request.Path.Value switch
            {
                "/dispatch-early" => Results.Redirect("/early-target", preserveMethod: true),
                "/dispatch-search" => new RewriteProbeResult("/search", "?q=needle&tag=one&tag=two"),
                "/dispatch-draft" => new RewriteProbeResult("/restricted-draft", "?inside=yes"),
                { } path when path.StartsWith("/dispatch-loop-", StringComparison.Ordinal) => new RewriteProbeResult("/dispatch-loop-" + (int.Parse(path[15..], CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture), "?inside=loop"),
                _ => null,
            };
            return ValueTask.FromResult(result is null ? Takeover.Unhandled<IResult>() : Takeover.Handled(result));
        }, id: "starting");
        shell.Hooks.Takeover(RequestHooks.Intercept, static (args, _) => ValueTask.FromResult(
            args.Request.Route.Path == "/dispatch-old-slug" ? Takeover.Handled(Results.Redirect("/plugin-wins", preserveMethod: true)) : Takeover.Unhandled<IResult>()), id: "before-old-slug");
    }

    private sealed class RewriteProbeResult(string path, string query) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var principal = httpContext.User;
            // 先访问原查询集合，确保重新分派确实使 ASP.NET 的查询缓存失效。
            _ = httpContext.Request.Query["original"];
            await httpContext.RequestServices.GetRequiredService<IPublicRequestDispatcher>().DispatchAsync(httpContext, new PathString(path), new QueryString(query));
            httpContext.RequestServices.GetRequiredService<DispatchTrace>().Events.Add(
                $"restore:{httpContext.Request.Path}{httpContext.Request.QueryString}:same-user={ReferenceEquals(principal, httpContext.User)}:original={httpContext.Request.Query["original"]}");
        }
    }
}

/// <summary>每个站点独立的请求观测值。</summary>
public sealed class DispatchTrace
{
    public List<string> Events { get; } = [];
    public int MainQueries { get; set; }

    public void Clear()
    {
        Events.Clear();
        MainQueries = 0;
    }
}
