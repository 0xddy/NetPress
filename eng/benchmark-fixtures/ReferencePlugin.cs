using NetPress;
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
}
