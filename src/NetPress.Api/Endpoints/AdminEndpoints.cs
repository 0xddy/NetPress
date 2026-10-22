using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/admin/plugins</c>（<c>site:plugins</c>）、<c>/themes</c>（<c>site:themes</c>）、<c>/jobs</c>（<c>site:diagnostics</c>）。启停插件、切主题都是改站点描述并重建 Shell，不重启进程。</summary>
public static class AdminEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var plugins = api.MapGroup("/admin/plugins").WithTags("管理 · 插件").RequireCapability(Capabilities.SitePlugins);
        plugins.MapGet("/", ListPluginsAsync).WithName("ListPlugins");
        plugins.MapPost("/{id}/enable", (HttpContext http, string id, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken ct) => TogglePluginAsync(id, enable: true, catalog, shells, store, context, ct)).WithName("EnablePlugin");
        plugins.MapPost("/{id}/disable", (HttpContext http, string id, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken ct) => TogglePluginAsync(id, enable: false, catalog, shells, store, context, ct)).WithName("DisablePlugin");

        var themes = api.MapGroup("/admin/themes").WithTags("管理 · 主题").RequireCapability(Capabilities.SiteThemes);
        themes.MapGet("/", ListThemes).WithName("ListThemes");
        themes.MapPost("/{id}/activate", ActivateThemeAsync).WithName("ActivateTheme");

        var jobs = api.MapGroup("/admin/jobs").WithTags("管理 · 任务").RequireCapability(Capabilities.SiteDiagnostics);
        jobs.MapGet("/", ListJobsAsync).WithName("ListJobs").WithSummary("任务队列：status、type、page、pageSize");
        jobs.MapGet("/{id:long}", GetJobAsync).WithName("GetJob");
        jobs.MapPost("/", EnqueueAsync).WithName("EnqueueJob").WithSummary("入队（type、payload、runAt、uniqueKey）");
        jobs.MapPost("/run", RunAsync).WithName("RunJobs").WithSummary("手动跑一轮：入队到点的周期任务并执行");
        jobs.MapPost("/{id:long}/retry", RetryAsync).WithName("RetryJob");
        jobs.MapDelete("/{id:long}", DeleteJobAsync).WithName("DeleteJob");
    }

    private static async Task<IResult> ListPluginsAsync(IPluginCatalog catalog, ShellBuildContext context, CancellationToken cancellationToken)
    {
        await catalog.RefreshAsync(cancellationToken);
        var enabled = context.Descriptor.Plugins.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var list = catalog.Plugins
            .OrderBy(static p => p.Id, StringComparer.Ordinal)
            .Select(p => new PluginResponse(p.Id, p.Manifest.Name, p.Version.ToString(), p.Manifest.Description, p.Origin.ToString().ToLowerInvariant(), enabled.Contains(p.Id)))
            .ToList();
        return Results.Ok(new PluginsResponse(context.Descriptor.Version, list, [.. catalog.Problems.Select(static p => new PluginProblemResponse(p.Path, p.Message))]));
    }

    private static async Task<IResult> TogglePluginAsync(string id, bool enable, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken cancellationToken)
    {
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = context.Descriptor;
        var plugins = descriptor.Plugins.ToList();
        var index = plugins.FindIndex(p => p.Id == id);
        if (enable)
        {
            if (index >= 0)
            {
                return Results.Ok(Describe(descriptor));
            }

            var candidates = catalog.Find(id);
            if (candidates.Count == 0)
            {
                return Problems.NotFound($"插件 {id} 没有安装");
            }

            plugins.Add(new PluginRef(id, candidates[0].Version));
        }
        else
        {
            if (index < 0)
            {
                return Results.Ok(Describe(descriptor));
            }

            plugins.RemoveAt(index);
        }

        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, shells, store, cancellationToken);
    }

    private static IResult ListThemes(IThemeCatalog themes, ShellBuildContext context) =>
        Results.Ok(themes.List().Select(t => new ThemeResponse(t.Id, t.Name, t.Version, t.Description, t.Parent, t.Id == context.Descriptor.Theme)).ToArray());

    private static async Task<IResult> ActivateThemeAsync(string id, IThemeCatalog themes, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var descriptor = context.Descriptor;
        if (descriptor.Theme == id)
        {
            return Results.Ok(Describe(descriptor));
        }

        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Theme = id }, shells, store, cancellationToken);
    }

    private static async Task<IResult> ApplyAsync(ShellDescriptor next, ShellHost shells, IShellDescriptorStore store, CancellationToken cancellationToken)
    {
        var result = await shells.ReloadAsync(next, cancellationToken);
        if (!result.Succeeded)
        {
            var error = result.Error!;
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Shell 构建失败，站点描述未改动", detail: error.Message, extensions: new Dictionary<string, object?> { ["step"] = error.Step.ToString(), ["pluginId"] = error.PluginId });
        }

        try
        {
            await store.SaveAsync(next, cancellationToken);
        }
        catch (ShellDescriptorConflictException ex)
        {
            return Problems.Conflict(ex.Message);
        }

        return Results.Ok(Describe(next));
    }

    private static DescriptorResponse Describe(ShellDescriptor descriptor) => new(descriptor.Version, descriptor.Theme, [.. descriptor.Plugins.Select(static p => p.Id)]);

    private static async Task<IResult> ListJobsAsync(HttpContext http, IJobQueue queue, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, JobQuery.DefaultPageSize, options.MaxPageSize);
        var statuses = ContentEndpoints.Split(q["status"]);
        if (statuses.Any(s => !JobStatus.All.Contains(s, StringComparer.Ordinal)))
        {
            return Problems.BadRequest($"状态只能是：{string.Join(" / ", JobStatus.All)}");
        }

        var result = await queue.QueryAsync(new JobQuery { Statuses = statuses, Type = ContentEndpoints.Value(q["type"]), PluginId = ContentEndpoints.Value(q["plugin"]), Page = page, PageSize = size }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<JobResponse>([.. result.Items.Select(Mappers.ToResponse)], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetJobAsync(long id, IJobQueue queue, CancellationToken cancellationToken)
    {
        var job = await queue.GetAsync(id, cancellationToken);
        return job is null ? Problems.NotFound($"任务 {id} 不存在") : Results.Ok(Mappers.ToResponse(job));
    }

    private static async Task<IResult> EnqueueAsync(JobEnqueueRequest body, IJobQueue queue, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Type))
        {
            return Problems.BadRequest("要给任务类型 type");
        }

        using var empty = JsonDocument.Parse("{}");
        var job = await queue.EnqueueJsonAsync(body.Type, body.Payload ?? empty.RootElement, new JobEnqueueOptions { RunAt = body.RunAt, UniqueKey = body.UniqueKey }, cancellationToken);
        return Results.Created($"/api/v1/admin/jobs/{job.Id}", Mappers.ToResponse(job));
    }

    private static async Task<IResult> RunAsync(IJobRunner runner, IJobQueue queue, CancellationToken cancellationToken)
    {
        var scheduled = await runner.ScheduleDueAsync(cancellationToken);
        var executed = await runner.RunPendingAsync(cancellationToken: cancellationToken);
        return Results.Ok(new JobRunResponse(scheduled, executed, await queue.CountsAsync(cancellationToken)));
    }

    private static async Task<IResult> RetryAsync(long id, IJobQueue queue, CancellationToken cancellationToken)
    {
        var job = await queue.RetryAsync(id, cancellationToken);
        return job is null ? Problems.NotFound($"任务 {id} 不存在") : Results.Ok(Mappers.ToResponse(job));
    }

    private static async Task<IResult> DeleteJobAsync(long id, IJobQueue queue, CancellationToken cancellationToken) =>
        await queue.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound($"任务 {id} 不存在或正在执行");
}
