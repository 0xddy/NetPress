using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Jobs;
using NetPress.Routing;

namespace NetPress.Plugins.TotalCache;

/// <summary>仅为匿名公开主题文档发出边缘缓存期限，并在内容更新后清理边缘。</summary>
internal sealed class CdnFullSiteDelivery(ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
    ReadCacheSettingsStore reads, CdnPurgeService purge, CdnDeployment deployment, IJobQueue jobs)
{
    private static readonly object CacheableRoute = new();

    internal async ValueTask PrepareAsync(HttpContext http, CancellationToken token)
    {
        var config = await settings.ReadAsync(token);
        if (purge.FullSiteConnection(config) is not { } connection ||
            !string.Equals(http.Request.Host.Host, connection.PublicBase.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var pageConfig = await pages.ReadAsync(token);
        var readConfig = await reads.ReadAsync(token);
        var request = http.Request;
        var exclusion = new EdgeExclusionFeature(http.Features.Get<IPageCacheFeature>());
        http.Features.Set<IPageCacheFeature>(exclusion);

        var eligible = (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && !request.QueryString.HasValue &&
            !request.Headers.ContainsKey(HeaderNames.Authorization) && !request.Headers.ContainsKey(HeaderNames.Cookie) &&
            !request.Headers.ContainsKey(HeaderNames.Range) && !http.User.Identities.Any(static identity => identity.IsAuthenticated) &&
            !CachePathRules.IsExcluded(request.Path.Value ?? "/", pageConfig.ExcludedPaths) &&
            !RequestCacheGroups.Select(http, readConfig.Groups).Bypass;
        http.Response.OnStarting(() =>
        {
            var response = http.Response;
            if (response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) != true)
                return Task.CompletedTask;

            var headers = response.Headers;
            var vary = headers.GetCommaSeparatedValues(HeaderNames.Vary);
            var canStore = eligible && !exclusion.IsExcluded && http.Items.ContainsKey(CacheableRoute) &&
                response.StatusCode == StatusCodes.Status200OK &&
                !headers.ContainsKey(HeaderNames.SetCookie) && !headers.ContainsKey(HeaderNames.Pragma) &&
                vary.All(IsEdgeVariation) &&
                (!headers.TryGetValue(HeaderNames.CacheControl, out var raw) ||
                    CacheControlHeaderValue.TryParse(raw.ToString(), out var control) &&
                    !control.Private && !control.NoStore && !control.NoCache &&
                    control.MaxAge != TimeSpan.Zero && control.SharedMaxAge != TimeSpan.Zero);
            if (!canStore)
            {
                headers.CacheControl = "private, no-store";
                headers.Remove(HeaderNames.Expires);
                return Task.CompletedTask;
            }

            headers.Remove(HeaderNames.Expires);
            response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue
            {
                Public = true,
                MaxAge = TimeSpan.Zero,
                SharedMaxAge = TimeSpan.FromSeconds(config.CdnFullSiteTtlSeconds),
                MustRevalidate = true,
            };
            if (!vary.Contains(HeaderNames.Cookie, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
            if (!vary.Contains(HeaderNames.Authorization, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Authorization);
            return Task.CompletedTask;
        });
    }

    internal static void SetRoute(HttpContext http, RouteKind kind)
    {
        if (kind is RouteKind.FrontPage or RouteKind.Singular or RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive or RouteKind.DateArchive)
            http.Items[CacheableRoute] = true;
    }

    internal async ValueTask EnqueueInvalidationAsync(CancellationToken token)
    {
        var config = await settings.ReadAsync(token);
        if (deployment.SiteAddress is not { } canonical || !purge.CanPurge(config, true))
            return;
        await EnqueueFullPurgeAsync(config, canonical, token);
    }

    internal async ValueTask InvalidateAsync(CancellationToken token, ResourceDeliverySettings? previous = null)
    {
        var config = previous ?? await settings.ReadAsync(token);
        if (deployment.SiteAddress is not { } canonical || !purge.CanPurge(config, true))
            return;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (await purge.PurgeAsync(config, null, true, budget.Token) is CdnPurgeOutcome.Completed or CdnPurgeOutcome.Accepted)
                return;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // 控制面超时后交由站点作业重试。
        }

        await EnqueueFullPurgeAsync(config, canonical, token);
    }

    private Task<Job> EnqueueFullPurgeAsync(ResourceDeliverySettings config, Uri canonical, CancellationToken token) =>
        jobs.EnqueueAsync(CdnMediaInvalidation.JobType, new CdnPurgeBatch
        {
            Provider = config.CdnFullSiteProvider,
            Origin = canonical.AbsoluteUri,
            FullSite = true,
        }, new JobEnqueueOptions { UniqueKey = $"{CdnMediaInvalidation.JobType}:full:{config.CdnFullSiteProvider}" }, token);

    private static bool IsEdgeVariation(string header) => header.Equals(HeaderNames.AcceptEncoding, StringComparison.OrdinalIgnoreCase) ||
        header.Equals(HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase) || header.Equals(HeaderNames.Authorization, StringComparison.OrdinalIgnoreCase);

    private sealed class EdgeExclusionFeature(IPageCacheFeature? inner) : IPageCacheFeature
    {
        public bool IsExcluded { get; private set; }
        public void Exclude()
        {
            IsExcluded = true;
            inner?.Exclude();
        }
        public void AddTag(string tag) => inner?.AddTag(tag);
    }
}
