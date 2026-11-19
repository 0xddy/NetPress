using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Jobs;

namespace NetPress.Plugins.TotalCache;

internal sealed record RegenerationJobView(long Id, string Path, string Status, DateTimeOffset RunAt, int Attempts,
    bool Current, bool RefreshFailed);

internal sealed record RegenerationQueueView(RegenerationJobView[] Items, int Page, int PageSize, int Total,
    bool CanConfigure, bool RegenerationEnabled, bool RegenerationAvailable);

internal sealed record RegenerationQueueChange(int Count);

internal static class RegenerationApi
{
    private const int BatchLimit = 100;

    public static void Map(RouteGroupBuilder api)
    {
        var queue = api.MapGroup("/regeneration");
        queue.MapGet("/jobs", ViewAsync).RequireCapability(TotalCachePlugin.Manage);
        queue.MapPost("/process", ProcessAsync).RequireCapability(TotalCachePlugin.Manage);
        queue.MapDelete("/jobs", ClearAsync).RequireCapability(TotalCachePlugin.Manage);
    }

    private static async Task<IResult> ViewAsync(int? page, HttpContext http, PageCacheSettingsStore settings,
        ReadCacheSettingsStore reads, IJobQueue queue, CancellationToken token)
    {
        if (page is < 1 or > 1_000_000)
        {
            return Results.BadRequest();
        }

        var config = await settings.ReadAsync(token);
        var groups = (await reads.ReadAsync(token)).Generation;
        var jobs = await queue.QueryAsync(Query() with { Page = page ?? 1, PageSize = JobQuery.DefaultPageSize }, token);
        var items = new List<RegenerationJobView>(jobs.Items.Count);
        foreach (var job in jobs.Items)
        {
            if (ReadPayload(job) is { } payload)
            {
                items.Add(new RegenerationJobView(job.Id, payload.Path, job.Status, job.RunAt, job.Attempts,
                    PageRegeneration.IsCurrent(config, groups, payload), job.LastError is not null));
            }
        }

        return Results.Json(new RegenerationQueueView([.. items], jobs.Page, jobs.PageSize, jobs.Total, true,
            PageRegeneration.IsEnabled(config), SitemapPreloadAddress.Resolve(http.RequestServices) is not null),
            TotalCacheJson.Default.RegenerationQueueView);
    }

    private static async Task<IResult> ProcessAsync(HttpContext http, PageCacheSettingsStore settings, ReadCacheSettingsStore reads,
        IJobQueue queue, CancellationToken token)
    {
        var config = await settings.ReadAsync(token);
        if (!PageRegeneration.IsEnabled(config) || SitemapPreloadAddress.Resolve(http.RequestServices) is null)
        {
            return Results.Conflict();
        }

        var groups = (await reads.ReadAsync(token)).Generation;
        var jobs = await queue.QueryAsync(Query() with { Statuses = [JobStatus.Pending, JobStatus.Failed] }, token);
        var count = 0;
        foreach (var job in jobs.Items)
        {
            if (ReadPayload(job) is { } payload && PageRegeneration.IsCurrent(config, groups, payload)
                && await queue.MakeDueAsync(job.Id, token))
            {
                count++;
            }
        }

        return Results.Json(new RegenerationQueueChange(count), TotalCacheJson.Default.RegenerationQueueChange);
    }

    private static async Task<IResult> ClearAsync(IJobQueue queue, CancellationToken token)
    {
        var jobs = await queue.QueryAsync(Query() with { Statuses = [JobStatus.Pending, JobStatus.Failed, JobStatus.Dead, JobStatus.Succeeded] }, token);
        var count = 0;
        foreach (var job in jobs.Items)
        {
            if (await queue.DeleteAsync(job.Id, token))
            {
                count++;
            }
        }

        return Results.Json(new RegenerationQueueChange(count), TotalCacheJson.Default.RegenerationQueueChange);
    }

    private static JobQuery Query() => new() { Type = PageRegeneration.Type, PluginId = TotalCachePlugin.Id, PageSize = BatchLimit };

    private static RegenerationJobPayload? ReadPayload(Job job)
    {
        try
        {
            return job.Payload.Deserialize(TotalCacheJson.Default.RegenerationJobPayload);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
