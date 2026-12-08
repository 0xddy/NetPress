using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Search;
using NetPress.Users;

namespace NetPress.Plugins.Meilisearch;

/// <summary>登记 Meilisearch 后台设置标签页与仅管理员可调用的连接管理接口。</summary>
internal static class MeilisearchAdmin
{
    internal static void Register(IShellBuilder shell)
    {
        shell.Capabilities.Add(MeilisearchPlugin.Manage, "Manage Meilisearch full-text search settings", CoreRoles.Administrator);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = MeilisearchPlugin.AdminPath,
            Title = "Meilisearch",
            Capabilities = [MeilisearchPlugin.Manage],
            Module = "admin/meilisearch.js",
            Style = "admin/meilisearch.css",
            IsPluginSettings = true,
            SettingsGroup = AdminSettingsGroups.SearchEngines,
            Aliases = ["/admin/meilisearch"],
        });
        shell.Api.Map("v1", Map);
    }

    private static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(request);
        }).RequireCapability(MeilisearchPlugin.Manage);

        api.MapGet("/settings", ReadAsync);
        api.MapPut("/settings", SaveAsync).RequireRateLimiting(ApiRateLimitPolicies.Write);
        api.MapDelete("/settings", RemoveAsync).RequireRateLimiting(ApiRateLimitPolicies.Write);
        api.MapPost("/test", TestAsync).RequireRateLimiting(ApiRateLimitPolicies.Write);
        api.MapPost("/rebuild", RebuildAsync).RequireRateLimiting(ApiRateLimitPolicies.Write);
    }

    private static async Task<IResult> ReadAsync(MeilisearchSettings settings, CancellationToken cancellationToken) =>
        View(await settings.ReadAsync(cancellationToken), needsRebuild: false, switchedBackToLocal: false);

    private static async Task<IResult> SaveAsync(
        HttpContext http,
        MeilisearchSettings settings,
        ISearchIndexManager indexManager,
        CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadEditAsync(http, cancellationToken);
        if (edit is null)
        {
            return error!;
        }

        var result = await settings.SaveAsync(edit, cancellationToken);
        if (result.Configuration is not { } configuration)
        {
            return Invalid(http, result.Message!, result.Field);
        }

        if (result.SwitchedBackToLocal)
        {
            // 停用 Meilisearch 切回本地数据库引擎时自动入队补建，避免启用期间新增/修改的内容漏检。
            await indexManager.EnqueueRebuildAsync(cancellationToken: cancellationToken);
        }

        return View(configuration, result.NeedsRebuild, result.SwitchedBackToLocal);
    }

    private static async Task<IResult> TestAsync(
        HttpContext http,
        MeilisearchSettings settings,
        MeilisearchApiClient client,
        CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadEditAsync(http, cancellationToken);
        if (edit is null)
        {
            return error!;
        }

        edit.Enabled = true;
        var result = await settings.PrepareTestAsync(edit, cancellationToken);
        if (result.Configuration is not { } configuration)
        {
            return Invalid(http, result.Message!, result.Field);
        }

        string? apiKey;
        try
        {
            apiKey = settings.UnprotectApiKey(configuration.ProtectedApiKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.Response.Headers["X-NetPress-Long-Op"] = "0";
            return Results.Json(new MeilisearchTestView
            {
                Healthy = false,
                Message = ex.Message,
            }, MeilisearchJson.Default.MeilisearchTestView);
        }

        var contacted = false;
        try
        {
            var health = await client.CheckHealthAsync(configuration, apiKey, cancellationToken, onBeforeSend: () => contacted = true);
            http.Response.Headers["X-NetPress-Long-Op"] = contacted ? "1" : "0";
            return Results.Json(health, MeilisearchJson.Default.MeilisearchTestView);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.Response.Headers["X-NetPress-Long-Op"] = contacted ? "1" : "0";
            return Results.Json(new MeilisearchTestView
            {
                Healthy = false,
                Message = ex.Message,
            }, MeilisearchJson.Default.MeilisearchTestView);
        }
    }

    private static async Task<IResult> RemoveAsync(
        MeilisearchSettings settings,
        ISearchIndexManager indexManager,
        CancellationToken cancellationToken)
    {
        var wasActive = await settings.RemoveAsync(cancellationToken);
        if (wasActive)
        {
            await indexManager.EnqueueRebuildAsync(cancellationToken: cancellationToken);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> RebuildAsync(
        HttpContext http,
        MeilisearchSettings settings,
        ISearchIndexManager indexManager,
        CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            return Invalid(http, "Enable and save a Meilisearch connection before rebuilding the Meilisearch index.");
        }

        var result = await indexManager.RebuildAsync(cancellationToken: cancellationToken);
        return Results.Json(new MeilisearchRebuildView
        {
            Provider = result.Provider,
            Indexed = result.Indexed,
            Skipped = result.Skipped,
            ElapsedMs = (long)Math.Round(result.Elapsed.TotalMilliseconds),
        }, MeilisearchJson.Default.MeilisearchRebuildView);
    }

    private static async Task<(MeilisearchSettingsEdit? Edit, IResult? Error)> ReadEditAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (!http.Request.HasJsonContentType())
        {
            return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));
        }

        try
        {
            if (await http.Request.ReadFromJsonAsync(MeilisearchJson.Default.MeilisearchSettingsEdit, cancellationToken) is { } edit)
            {
                return (edit, null);
            }
        }
        catch (JsonException)
        {
        }

        return (null, Invalid(http, "Enter valid Meilisearch connection settings."));
    }

    private static IResult View(MeilisearchConfiguration configuration, bool needsRebuild, bool switchedBackToLocal) =>
        Results.Json(new MeilisearchSettingsView
        {
            Endpoint = configuration.Endpoint,
            IndexUid = configuration.IndexUid,
            TimeoutSeconds = configuration.TimeoutSeconds,
            Enabled = configuration.Enabled,
            HasApiKey = configuration.ProtectedApiKey is not null,
            NeedsRebuild = needsRebuild,
            SwitchedBackToLocal = switchedBackToLocal,
        }, MeilisearchJson.Default.MeilisearchSettingsView);

    private static IResult Invalid(HttpContext http, string message, string? field = null)
    {
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(MeilisearchPlugin.Id, "");
        var detail = localizer[message].Value;
        return Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            detail: detail,
            extensions: field is null ? null : new Dictionary<string, object?>
            {
                ["fieldErrors"] = new Dictionary<string, string[]> { [field] = [detail] },
            });
    }
}
