using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress;
using NetPress.Hooks;
using NetPress.Plugins;
using NetPress.Rendering;
using NetPress.Routing;

[assembly: PluginEntry(typeof(NetPress.Benchmarks.ReferencePlugin))]

namespace NetPress.Benchmarks;

/// <summary>基准专用轻量参照；不代表真实业务插件的负载分布。</summary>
public sealed class ReferencePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
#if REFERENCE_B
        // 标记新 Shell 已真正接管文章渲染，而不是只更新了数据库描述。
        shell.Hooks.Filter(RenderHooks.Title, static (title, request) =>
            request.IsSingular && request.Content?.Slug == "netpress-benchmark-post"
                ? title + " NP-BENCHMARK-REFERENCE-B" : title, id: "ready-marker");
#else
        // 开关只由脚本交给冷启动宿主；普通运行、CLI 和热重建宿主不注册诊断处理器。
        if (Environment.GetEnvironmentVariable("BenchmarkSite__TraceStartup__TraceHost") == "true")
        {
            var trace = new TraceHost();
            shell.Hooks.Filter(RequestHooks.Routing, (route, http) =>
            {
                if (route.Slug == "netpress-benchmark-post") trace.Begin(http);
                return route;
            }, id: "startup-routing");
            shell.Hooks.On(RequestHooks.Resolved, (_, context) =>
            {
                trace.Record(context, "main-query-resolved", 2);
                return ValueTask.CompletedTask;
            }, id: "startup-resolved");
            shell.Hooks.FilterAsync(RenderHooks.Head, (html, _, context) =>
            {
                trace.Record(context, "template-head", 4);
                return ValueTask.FromResult(html);
            }, id: "startup-head");
            shell.Hooks.On(RequestHooks.Completed, (_, context) =>
            {
                trace.Record(context, "request-completed", 8);
                return ValueTask.CompletedTask;
            }, id: "startup-completed");
        }
        shell.Hooks.Filter(QueryHooks.Building, static (query, args) =>
            args.IsMain && args.Route.Slug == "netpress-benchmark-post"
                ? query with { NoCache = true } : query, id: "uncached-main-query");
        shell.Hooks.Filter(RequestHooks.Routing, static (route, http) =>
        {
            if (route.Slug == "netpress-benchmark-post") http.Response.Headers.CacheControl = "no-store";
            return route;
        }, id: "no-store");
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, request, _) =>
            ValueTask.FromResult(request.IsSingular && request.Content?.Slug == "netpress-benchmark-post"
                ? new Html(html.Value + "<meta name=\"np-benchmark-render\" content=\"" + Guid.NewGuid().ToString("N") + "\">")
                : html), id: "fresh-render");
#endif
    }

#if !REFERENCE_B
    /// <summary>仅追踪本 Shell 的首个目标请求，状态留在该请求内；每个阶段最多一条日志。</summary>
    private sealed class TraceHost
    {
        private readonly object _item = new();
        private int _started;

        public void Begin(HttpContext http)
        {
            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                return;
            var state = new TraceState(Stopwatch.GetTimestamp());
            http.Items[_item] = state;
            Write(http, state, "routing-entry", 1);
        }

        public void Record(HookContext context, string stage, int flag)
        {
            var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (http?.Items.TryGetValue(_item, out var value) == true && value is TraceState state)
                Write(http, state, stage, flag);
        }

        private static void Write(HttpContext http, TraceState state, string stage, int flag)
        {
            if ((Interlocked.Or(ref state.Recorded, flag) & flag) != 0)
                return;
            var elapsed = Stopwatch.GetElapsedTime(state.Stamp).TotalMilliseconds;
            var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("BenchmarkSite.TraceStartup.TraceHost");
            // UTC 由宿主 JSON 格式器写入。只输出固定阶段、单调耗时和服务端 ID，不读取正文或请求头。
            logger.LogInformation(new EventId(7100 + flag), "Startup article {Stage}; {ElapsedMs} ms; request {RequestId}; process {ProcessId}",
                stage, elapsed, http.TraceIdentifier, Environment.ProcessId);
        }

        private sealed class TraceState(long stamp)
        {
            public long Stamp { get; } = stamp;
            public int Recorded;
        }
    }
#endif
}
