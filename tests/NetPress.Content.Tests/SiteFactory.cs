using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Hooks;
using NetPress.Identity;
using NetPress.Jobs;
using NetPress.Kernel;
using NetPress.Kernel.Plugins;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Testing;
using NetPress.Theming;

namespace NetPress.Contents.Tests;

/// <summary>用 SQLite 临时库起一个带内容、路由、区块、占位渲染的站点。</summary>
internal sealed class SiteFactory : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "netpress-tests", $"content-{Guid.NewGuid():N}.db");
    private readonly string _uploads = Path.Combine(Path.GetTempPath(), "netpress-tests", $"uploads-{Guid.NewGuid():N}");
    private readonly ShellFixture _fixture = new();

    public Recorder Recorder { get; } = new();

    /// <summary>本站点的上传目录。</summary>
    public string Uploads => _uploads;

    public ShellFixture Fixture => _fixture;

    /// <summary>仓库里的 themes/ 目录（测试进程的工作目录是 artifacts/bin/…）。</summary>
    public static string ThemesPath { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(SiteFactory).Assembly.Location)!, "..", "..", "..", "..", "themes"));

    public async Task<TestSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, Action<KernelBuilder>? configure = null, string? theme = null, CancellationToken cancellationToken = default) =>
        await CreateAsync(plugins, configure, theme, null, cancellationToken);

    /// <summary>起站点，可指定主题目录（子主题覆盖测试用临时目录）。</summary>
    public async Task<TestSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, Action<KernelBuilder>? configure, string? theme, string? themesPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        await using (var data = new ServiceCollection().AddNetPressData(new SqliteDatabaseProvider(), $"Data Source={_path}").BuildServiceProvider())
        {
            // 先建库：插件的 OnActivatedAsync（授予能力）在 Shell 启动时就要用到表
            await using var migrating = data.CreateAsyncScope();
            await migrating.ServiceProvider.GetRequiredService<NetPressDbContext>().Database.MigrateAsync(cancellationToken);
        }

        var recorder = Recorder;
        var site = await _fixture.CreateSiteAsync(
            plugins,
            configure: kernel =>
            {
                kernel.ConfigureShell(o => o.ForwardedServices.Add(typeof(Recorder)));
                kernel.ConfigureShell(o => o.DefaultTheme = theme ?? "aurora");
                configure?.Invoke(kernel);
            },
            hostServices: services =>
            {
                services.AddSingleton(recorder);
                services
                    .AddNetPressData(new SqliteDatabaseProvider(), $"Data Source={_path}")
                    .AddNetPressContent()
                    .AddNetPressRouting()
                    .AddNetPressTheming()
                    .AddNetPressBlocks()
                    .AddNetPressIdentity()
                    .AddNetPressMedia(media => media.UploadsDirectory = _uploads)
                    .AddNetPressJobs(jobs => jobs.Worker = false)
                    .AddNetPressApi();
                services.Configure<ThemingOptions>(o => o.Path = themesPath ?? ThemesPath);
            },
            cancellationToken: cancellationToken);
        return site;
    }

    public async ValueTask DisposeAsync()
    {
        await _fixture.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_path);
            if (Directory.Exists(_uploads))
            {
                Directory.Delete(_uploads, recursive: true);
            }
        }
        catch (IOException)
        {
            // 留给系统临时目录清理
        }
    }
}

/// <summary>从宿主转发进 Shell 的记录器。</summary>
public sealed class Recorder
{
    private readonly List<string> _events = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_lock)
            {
                return [.. _events];
            }
        }
    }

    public void Add(string entry)
    {
        lock (_lock)
        {
            _events.Add(entry);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _events.Clear();
        }
    }
}

/// <summary>记录内容与请求钩子。</summary>
public sealed class RecorderPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.On(ContentHooks.Saved, static (e, ctx) => Record(ctx, $"saved:{e.Content.Type}/{e.Content.Slug}:{(e.IsNew ? "new" : "update")}"), id: "saved");
        shell.Hooks.On(ContentHooks.StatusChanged, static (e, ctx) => Record(ctx, $"status:{e.From ?? "-"}>{e.To}"), id: "status");
        shell.Hooks.On(ContentHooks.Published, static (e, ctx) => Record(ctx, $"published:{e.Content.Slug}"), id: "published");
        shell.Hooks.On(ContentHooks.Deleted, static (e, ctx) => Record(ctx, $"deleted:{e.Id}"), id: "deleted");
        shell.Hooks.On(RequestHooks.Resolved, static (e, ctx) => Record(ctx, $"resolved:{e.Request.Route.Kind}:{(e.Request.Is404 ? "404" : "ok")}"), id: "resolved");
        shell.Hooks.On(RequestHooks.Completed, static (e, ctx) => Record(ctx, $"completed:{e.StatusCode}"), id: "completed");
    }

    private static ValueTask Record(HookContext ctx, string entry)
    {
        ctx.Services.GetRequiredService<Recorder>().Add(entry);
        return ValueTask.CompletedTask;
    }
}

/// <summary>标题含「禁」时否决保存。</summary>
public sealed class VetoPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) =>
        shell.Hooks.On(ContentHooks.Saving, static (e, _) =>
        {
            if (e.Draft.Title.Contains('禁', StringComparison.Ordinal))
            {
                e.Veto("标题含敏感词");
            }

            return ValueTask.CompletedTask;
        }, id: "veto");
}

/// <summary>保存前给文章的 slug 加前缀。</summary>
public sealed class NormalizePlugin : Plugin
{
    public override void Configure(IShellBuilder shell) =>
        shell.Hooks.FilterAsync(ContentHooks.Normalize.For("post"), static (draft, _, _) => ValueTask.FromResult(draft with { Slug = "n-" + draft.Slug }), id: "prefix");
}

/// <summary>拦截 /go → 跳转到 /hello-world；把 /alias 改写成首页路由。</summary>
public sealed class InterceptPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Takeover(RequestHooks.Intercept, static (e, _) =>
            ValueTask.FromResult(e.Request.Route.Path == "/go" ? Takeover.Handled(Results.Redirect("/hello-world")) : Takeover.Unhandled<IResult>()), id: "go");
        shell.Hooks.Filter(RequestHooks.Routing, static (route, http) =>
            route.Path == "/alias" ? http.RequestServices.GetRequiredService<IPermalinkRouter>().Match("/") with { Path = "/alias" } : route, id: "alias");
    }
}
