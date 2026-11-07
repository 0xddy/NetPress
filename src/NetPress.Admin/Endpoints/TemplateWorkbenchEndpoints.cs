using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Kernel.Shells;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static class TemplateWorkbenchEndpoints
{
    internal const string ApiPath = "/admin/template-workbench";

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1" + ApiPath).AddEndpointFilter(AuthorizeAsync).ExcludeFromDescription();
        group.MapGet("", ReadAsync);
        group.MapPut("", SaveAsync).DisableAntiforgery();
        group.MapGet("/history", HistoryAsync);
        group.MapPost("/history/restore", RestoreAsync).DisableAntiforgery();
        group.MapPost("/reset", ResetAsync).DisableAntiforgery();
        group.MapGet("/parts/{region}", ReadPartAsync);
        group.MapPut("/parts/{region}", SavePartAsync).DisableAntiforgery();
    }

    private static async ValueTask<object?> AuthorizeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        var services = http.RequestServices;
        if (!await services.GetRequiredService<ICapabilityChecker>().HasAsync(http.User, Capabilities.SiteThemes, http.RequestAborted))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = 2 * 1024 * 1024 + 65536;
            try
            {
                await services.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }
        }
        return await next(invocation);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, string? path, IVisualTemplateStore store, TemplateDraftService drafts, ShellBuildContext shell, CancellationToken ct)
    {
        if (!ValidPath(path) || await LoadAsync(http, path!, store, drafts, shell, ct) is not { } template)
            return Results.NotFound();
        return Canvas(template.Document.Body, template.Version);
    }

    private static async Task<IResult> SaveAsync(HttpContext http, string? path, IVisualTemplateStore store, TemplateDraftService drafts, ShellBuildContext shell, CancellationToken ct)
    {
        if (!ValidPath(path) || await LoadAsync(http, path!, store, drafts, shell, ct) is not { } template)
            return Results.NotFound();
        if (await ReadBodyAsync(http, ct) is not { Body: { } body } request)
            return Results.BadRequest();
        var result = await store.SaveAsync(template.Path, template.Document with { Body = body }, request.EntityVersion, ct);
        return SaveResult(result);
    }

    private static async Task<VisualTemplateSnapshot?> LoadAsync(HttpContext http, string path, IVisualTemplateStore store, TemplateDraftService drafts, ShellBuildContext shell, CancellationToken ct)
    {
        var existing = await store.OpenAsync(path, ct);
        if (existing is not null || shell.Descriptor.Theme is not { } theme || TemplateDraftRequest.Read(http.Request.Query) is not { } request)
            return existing;
        var seed = await drafts.SeedAsync(theme, request, ct);
        return seed?.Path == path ? seed : null;
    }

    private static async Task<IResult> HistoryAsync(string? path, IVisualTemplateStore store, CancellationToken ct) => ValidPath(path)
        ? Results.Ok(await store.HistoryAsync(path!, ct)) : Results.NotFound();

    private static async Task<IResult> RestoreAsync(HttpContext http, string? path, int revision, IVisualTemplateStore store, CancellationToken ct)
    {
        if (!ValidPath(path) || await ReadBodyAsync(http, ct) is not { EntityVersion: { } expected })
            return Results.BadRequest();
        return SaveResult(await store.RestoreAsync(path!, revision, expected, ct));
    }

    private static async Task<IResult> ResetAsync(HttpContext http, string? path, IVisualTemplateStore store, CancellationToken ct)
    {
        if (!ValidPath(path) || await ReadBodyAsync(http, ct) is not { EntityVersion: { } expected })
            return Results.BadRequest();
        return await store.ResetAsync(path!, expected, ct) ? Results.NoContent() : Results.Conflict();
    }

    private static async Task<IResult> ReadPartAsync(string region, ShellBuildContext shell, RegionAdminService regions, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || await regions.LoadAsync(theme, region, ct) is not { } model)
            return Results.NotFound();
        var saved = model.Saved;
        return Canvas(saved?.Body ?? model.Default ?? new BlockTree(), saved is null ? null : new(saved.Id, saved.Version), saved?.UpdatedAt);
    }

    private static async Task<IResult> SavePartAsync(HttpContext http, string region, ShellBuildContext shell, RegionAdminService regions, IRegionStore store, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || !regions.Declared(theme).Any(item => item.Name == region))
            return Results.NotFound();
        if (await ReadBodyAsync(http, ct) is not { Body: { } body } request)
            return Results.BadRequest();
        return await store.TrySaveAsync(theme, region, body, request.EntityVersion, ct) is { } saved
            ? Canvas(saved.Body, new(saved.Id, saved.Version), saved.UpdatedAt) : Results.Conflict();
    }

    private static async Task<TemplateWorkbenchWrite?> ReadBodyAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasJsonContentType())
            return null;
        try
        {
            return await http.Request.ReadFromJsonAsync(TemplateWorkbenchJsonContext.Default.TemplateWorkbenchWrite, ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ValidPath(string? path) => path is { Length: > 0 and <= 240 };

    private static IResult SaveResult(TemplateSaveResult? result) => result switch
    {
        { Override: { } saved } => Canvas(BlockTree.Parse(saved.Content), new(saved.Id, saved.Version), saved.UpdatedAt),
        { Vetoed: true } => Results.UnprocessableEntity(new { message = string.Join("\n", result.Messages) }),
        _ => Results.Conflict(),
    };

    private static IResult Canvas(BlockTree body, VisualEntityVersion? entityVersion, DateTimeOffset? updatedAt = null) =>
        Results.Ok(new { body, entityVersion, version = entityVersion?.Version ?? 0, updatedAt });
}

internal sealed class TemplateWorkbenchWrite
{
    public BlockTree? Body { get; set; }
    public VisualEntityVersion? EntityVersion { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TemplateWorkbenchWrite))]
internal sealed partial class TemplateWorkbenchJsonContext : JsonSerializerContext;
