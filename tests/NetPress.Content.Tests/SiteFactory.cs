using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel;
using NetPress.Kernel.Plugins;
using NetPress.Routing;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>用独立测试库起一个带内容、路由、区块、占位渲染的站点，缺省为 SQLite 临时文件。</summary>
internal sealed class SiteFactory(IDatabaseProvider? provider = null, string? connectionString = null) : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "netpress-tests", $"content-{Guid.NewGuid():N}.db");
    private readonly string _uploads = Path.Combine(Path.GetTempPath(), "netpress-tests", $"uploads-{Guid.NewGuid():N}");
    private readonly ShellFixture _fixture = new();

    public Recorder Recorder { get; } = new();

    /// <summary>站点的日志（含插件生命周期回调里记的），断言用。</summary>
    public LogSink Logs { get; } = new();

    /// <summary>本站点的上传目录。</summary>
    public string Uploads => _uploads;

    public ShellFixture Fixture => _fixture;

    /// <summary>独立 Liquid 主题夹具目录；既有主题系统场景不依赖随产品部署的默认主题。</summary>
    public static string ThemesPath { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(SiteFactory).Assembly.Location)!, "..", "..", "..", "..", "tests", "Fixtures", "themes"));

    /// <summary>仓库随产品部署的 themes/ 目录，供真实默认主题的集成场景显式使用。</summary>
    public static string BundledThemesPath { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(SiteFactory).Assembly.Location)!, "..", "..", "..", "..", "themes"));

    public async Task<TestSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, Action<KernelBuilder>? configure = null, string? theme = null, bool install = true, CancellationToken cancellationToken = default) =>
        await CreateAsync(plugins, configure, theme, null, install, cancellationToken);

    /// <summary>起站点，可指定主题目录（子主题覆盖测试用临时目录）。</summary>
    public async Task<TestSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, Action<KernelBuilder>? configure, string? theme, string? themesPath, CancellationToken cancellationToken) =>
        await CreateAsync(plugins, configure, theme, themesPath, install: true, cancellationToken);

    /// <summary>起站点；<paramref name="install"/> 为假时不写站点行（装之前的样子，安装接口测试用）；<paramref name="hostServices"/> 往宿主容器再加服务（换 Shell 里的实现用）。</summary>
    public async Task<TestSite> CreateAsync(IReadOnlyList<TypePluginSource.Entry> plugins, Action<KernelBuilder>? configure, string? theme, string? themesPath, bool install, CancellationToken cancellationToken, Action<IServiceCollection>? hostServices = null, IConfiguration? configuration = null)
    {
        // 完整站点由 NetPress.Testing 组合（插件作者用的就是这一行），这里只加记录器、日志收集与独立 Liquid 主题夹具
        var recorder = Recorder;
        var logs = Logs;
        return await _fixture.CreateSiteAsync(
            new TestSiteOptions
            {
                DatabasePath = _path,
                Database = provider is null ? null : (provider, connectionString ?? $"Data Source={_path}"),
                UploadsDirectory = _uploads,
                ThemesPath = themesPath ?? ThemesPath,
                Theme = theme ?? "aurora",
                Install = install,
                Configuration = configuration,
            },
            plugins,
            configure: kernel =>
            {
                kernel.ConfigureShell(o => o.ForwardedServices.Add(typeof(Recorder)));
                configure?.Invoke(kernel);
            },
            hostServices: services =>
            {
                services.AddSingleton(recorder).AddLogSink(logs);
                hostServices?.Invoke(services);
            },
            cancellationToken: cancellationToken);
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
