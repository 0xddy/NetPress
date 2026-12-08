using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Search;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/admin/search</c>：后台全文搜索引擎状态、重建索引与沙盒检索测试接口。
/// </summary>
public static class SearchAdminEndpoints
{
    /// <summary>映射端点。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/admin/search")
            .WithTags("管理 · 全文检索") // i18n: ignore
            .AddEndpointFilter(static (request, next) =>
            {
                request.HttpContext.Response.Headers.CacheControl = "private, no-store";
                return next(request);
            });

        group.MapGet("/status", StatusAsync)
            .RequireCapability(Capabilities.SiteSettings)
            .WithName("GetAdminSearchStatus")
            .WithSummary("读取当前生效的全文搜索引擎状态、健康信息、文档计数与能力声明"); // i18n: ignore

        group.MapPost("/rebuild", RebuildAsync)
            .RequireCapability(Capabilities.SiteSettings)
            .RequireRateLimiting(ApiRateLimitPolicies.Write)
            .WithName("RebuildAdminSearchIndex")
            .WithSummary("同步或入队重建站点全文索引（可选 type 与 async 参数）"); // i18n: ignore

        group.MapPost("/test", TestAsync)
            .RequireCapability(Capabilities.SiteSettings)
            .RequireRateLimiting(ApiRateLimitPolicies.Search)
            .WithName("TestAdminSearchQuery")
            .WithSummary("在当前生效的全文搜索引擎上执行测试查询并返回相关性得分与摘要片段"); // i18n: ignore
    }

    private static async Task<IResult> StatusAsync(
        ISearchIndexManager manager,
        ISearchProvider provider,
        CancellationToken cancellationToken)
    {
        var status = await manager.GetStatusAsync(cancellationToken);
        var caps = provider.Capabilities;
        return Results.Ok(new AdminSearchStatusResponse(
            status.Provider,
            status.Healthy,
            status.DocumentCount,
            status.Message,
            caps.SupportsTransactionalIndexing,
            caps.SupportsSnippets,
            caps.SupportsSuggestions,
            caps.SupportsTypoTolerance,
            status.LastRebuiltAt,
            status.LastRebuildIndexed,
            status.LastRebuildElapsedMs));
    }

    private static async Task<IResult> RebuildAsync(
        HttpContext http,
        ISearchIndexManager manager,
        ISearchProvider provider,
        CancellationToken cancellationToken)
    {
        var type = ContentEndpoints.Value(http.Request.Query["type"]);
        var queued = string.Equals(http.Request.Query["async"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
        if (queued)
        {
            LongOperationHeaders.MarkNormal(http.Response);
            await manager.EnqueueRebuildAsync(type, cancellationToken);
            return Results.Ok(new AdminSearchRebuildResponse(true, provider.Name, 0, 0, 0));
        }

        LongOperationHeaders.Mark(http.Response);
        var result = await manager.RebuildAsync(type, cancellationToken);
        return Results.Ok(new AdminSearchRebuildResponse(
            false,
            result.Provider,
            result.Indexed,
            result.Skipped,
            (long)Math.Round(result.Elapsed.TotalMilliseconds)));
    }

    private static async Task<IResult> TestAsync(
        AdminSearchTestRequest body,
        ISearchProvider provider,
        IContentTypeRegistry types,
        IContentStore contents,
        IPermalinkRouter router,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var q = body.Query?.Trim() ?? "";
        if (q.Length == 0)
        {
            return Results.Ok(new AdminSearchTestResponse(provider.Name, 0, 0, []));
        }

        var typeFilter = string.IsNullOrWhiteSpace(body.Type) ? null : body.Type.Trim();
        var publicTypes = types.All
            .Where(t => t.IsPublic && (typeFilter is null || string.Equals(t.Name, typeFilter, StringComparison.Ordinal)))
            .Select(static t => t.Name)
            .ToArray();
        if (publicTypes.Length == 0)
        {
            return Results.Ok(new AdminSearchTestResponse(provider.Name, 0, 0, []));
        }

        var size = Math.Clamp(body.PageSize <= 0 ? 10 : body.PageSize, 1, 50);
        var started = timeProvider.GetTimestamp();
        var search = await provider.SearchAsync(new SearchRequest
        {
            Query = q,
            Types = publicTypes,
            Statuses = [ContentStatus.Published],
            Page = 1,
            PageSize = size,
            IncludeSnippets = true,
        }, cancellationToken);
        var elapsedMs = (long)Math.Round(timeProvider.GetElapsedTime(started).TotalMilliseconds);

        if (search.Hits.Count == 0)
        {
            return Results.Ok(new AdminSearchTestResponse(search.Provider, search.Total, elapsedMs, []));
        }

        var loaded = await contents.QueryAsync(new ContentQuery
        {
            Ids = [.. search.Hits.Select(static h => h.ContentId)],
            Types = publicTypes,
            Statuses = [ContentStatus.Published],
            PageSize = Math.Max(size, search.Hits.Count),
            NoCache = true,
        }, cancellationToken);
        var byId = loaded.Items.ToDictionary(static c => c.Id);

        var items = new List<AdminSearchTestHitResponse>(search.Hits.Count);
        foreach (var hit in search.Hits)
        {
            if (byId.TryGetValue(hit.ContentId, out var content))
            {
                items.Add(new AdminSearchTestHitResponse(
                    content.Id,
                    content.Type,
                    content.Title,
                    router.PermalinkFor(content),
                    Math.Round(hit.Score, 4),
                    content.IsProtected ? null : hit.Snippet));
            }
        }

        var adjustedTotal = items.Count == 0
            ? 0
            : Math.Max(search.Total - (search.Hits.Count - items.Count), items.Count);
        return Results.Ok(new AdminSearchTestResponse(search.Provider, adjustedTotal, elapsedMs, items));
    }
}
