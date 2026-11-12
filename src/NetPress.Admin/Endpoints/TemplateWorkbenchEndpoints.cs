using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static class TemplateWorkbenchEndpoints
{
    internal const string ApiPath = "/admin/template-workbench";
    internal const string PartActionPath = "/api/v1" + ApiPath + "/parts/action";
    internal static string PartPath(string slug) => ApiPath + "/parts/" + Uri.EscapeDataString(slug);
    internal static string PartPreviewPath(string slug) => "/api/v1" + PartPath(slug) + "/preview";
    internal static string PartHistoryPath(string slug) => PartPath(slug) + "/history";

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1" + ApiPath).AddEndpointFilter(AuthorizeAsync).ExcludeFromDescription();
        group.MapGet("", ReadAsync);
        group.MapGet("/content/{type}/{id:long}", ReadContentTemplateAsync);
        group.MapPost("/content/{type}/{id:long}/templates", CreateContentTemplateAsync).DisableAntiforgery();
        group.MapGet("/preferences/{type}", ReadContentTemplatePreferenceAsync);
        group.MapPut("/preferences/{type}", SaveContentTemplatePreferenceAsync).DisableAntiforgery();
        group.MapPut("", SaveAsync).DisableAntiforgery();
        group.MapPut("/title", RenameAsync).DisableAntiforgery();
        group.MapPut("/linked", SaveLinkedAsync).DisableAntiforgery();
        group.MapGet("/history", HistoryAsync);
        group.MapPost("/history/restore", RestoreAsync).DisableAntiforgery();
        group.MapPost("/reset", ResetAsync).DisableAntiforgery();
        group.MapGet("/parts/{region}", ReadPartAsync);
        group.MapPut("/parts/{region}", SavePartAsync).DisableAntiforgery();
        group.MapGet("/parts/{region}/preview", PreviewPartAsync);
        group.MapGet("/parts/{region}/history", PartHistoryAsync);
        group.MapPost("/parts/{region}/history/restore", RestorePartAsync).DisableAntiforgery();
        group.MapPost("/parts/action", ChangePartAsync).DisableAntiforgery();
    }

    private static async Task<IResult> ReadContentTemplateAsync(HttpContext http, string type, long id, string? template, bool? choices,
        IContentStore contents, IContentAuthorizer authorizer, ISiteOptions options, TemplateWorkspaceService workspace,
        ShellBuildContext shell, CancellationToken ct)
    {
        if (type is not ("post" or "page") || await contents.GetAsync(id, ct) is not { } content || content.Type != type ||
            shell.Descriptor.Theme is not { } theme || http.RequestServices.GetService<IVisualTemplateStore>() is not { } visuals)
        {
            return Results.NotFound();
        }
        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var (staticFrontPage, postsPage) = ContentTemplateRoute(content, await options.ReadingAsync(ct));
        var catalog = http.RequestServices.GetService<IContentTemplates>();
        IReadOnlyList<ContentTemplate>? assignable = null;
        if (!postsPage && template is not null)
        {
            var wanted = template is "" or ContentEditService.DefaultTemplate ? null : template;
            if (wanted is not null && wanted != content.Template)
            {
                assignable = catalog is null ? [] : await catalog.ForTypeAsync(type, ct);
                if (!assignable.Any(item => item.Name == wanted))
                    return Results.BadRequest();
            }
            content = content with { Template = wanted };
        }
        var snapshot = postsPage
            ? await visuals.OpenPostsPageAsync(ct)
            : await visuals.OpenForContentAsync(content, staticFrontPage, ct);
        if (snapshot is null)
            return Results.NotFound();
        var entries = await workspace.ListAsync(theme, ct) ?? [];
        var entry = entries.FirstOrDefault(item => Path.ChangeExtension(item.File.Path, ".json") == snapshot.Path);
        var path = entry?.File.Path ?? snapshot.Path;
        var canAssign = CanAssignContentTemplate(snapshot, staticFrontPage, postsPage);
        assignable ??= canAssign && catalog is not null ? await catalog.ForTypeAsync(type, ct) : [];
        var canChange = canAssign && (assignable.Count > 0 || !string.IsNullOrEmpty(content.Template));
        var available = choices == true && canAssign
            ? await ContentTemplateChoicesAsync(visuals, content, staticFrontPage, assignable, entries, ct)
            : null;
        return Results.Json(new ContentTemplateCanvas(snapshot.Document.Body, entry?.Title ?? snapshot.Document.Title ?? Path.GetFileNameWithoutExtension(path),
            ContentTemplateEditUrl(path), canAssign, canChange, available));
    }

    private static async Task<IResult> CreateContentTemplateAsync(HttpContext http, string type, long id, ContentTemplateName request,
        IContentStore contents, IContentAuthorizer authorizer, ISiteOptions options, TemplateDraftService drafts,
        ShellBuildContext shell, IStringLocalizer translator, CancellationToken ct)
    {
        if (type is not ("post" or "page") || await contents.GetAsync(id, ct) is not { } content || content.Type != type ||
            shell.Descriptor.Theme is not { } theme || http.RequestServices.GetService<IVisualTemplateStore>() is not { } visuals)
        {
            return Results.NotFound();
        }
        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var (staticFrontPage, postsPage) = ContentTemplateRoute(content, await options.ReadingAsync(ct));
        if (postsPage)
            return Results.Problem(detail: translator["SiteEditor.ReadingTemplateLocked"].Value, statusCode: StatusCodes.Status409Conflict);
        if (await visuals.OpenForContentAsync(content, staticFrontPage, ct) is not { } current)
            return Results.NotFound();
        if (!CanAssignContentTemplate(current, staticFrontPage, postsPage))
            return Results.Problem(detail: translator["SiteEditor.ReadingTemplateLocked"].Value, statusCode: StatusCodes.Status409Conflict);
        var title = request.Title?.Trim();
        if (title is { Length: > TemplateDraftService.MaximumCustomTitleLength })
            return Results.BadRequest();
        if (string.IsNullOrEmpty(title))
            title = translator["Rows.CustomTemplateName"].Value;
        var saved = await drafts.CreateFromContentAsync(theme, title, ct);
        if (saved?.Override is not { } created)
            return SaveResult(saved);
        var editUrl = ContentTemplateEditUrl(created.Path);
        return Results.Created(editUrl, new CreatedContentTemplate(created.Id, Path.GetFileNameWithoutExtension(created.Path), title, editUrl));
    }

    private static (bool StaticFrontPage, bool PostsPage) ContentTemplateRoute(Content content, ReadingSettings reading)
    {
        var staticPages = content.Type == "page" && reading.FrontPage == FrontPageMode.Page;
        return (staticPages && reading.FrontPageId == content.Id, staticPages && content.IsPublished && reading.PostsPageId == content.Id);
    }

    private static bool CanAssignContentTemplate(VisualTemplateSnapshot snapshot, bool staticFrontPage, bool postsPage) =>
        !postsPage && !(staticFrontPage && snapshot.Path == "templates/front-page.json");

    private static string ContentTemplateEditUrl(string path) =>
        AdminPaths.SiteEditorTemplates + "/edit" + QueryString.Create("path", path);

    private static async Task<IResult> ReadContentTemplatePreferenceAsync(string type, string theme, ShellBuildContext shell,
        ContentTemplatePreferences preferences, CancellationToken ct) =>
        type is ("post" or "page") && theme == shell.Descriptor.Theme
            ? Results.Json(new { showTemplate = await preferences.ReadAsync(theme, type, ct) })
            : Results.NotFound();

    private static async Task<IResult> SaveContentTemplatePreferenceAsync(string type, string theme, ContentTemplatePreference request,
        ShellBuildContext shell, ContentTemplatePreferences preferences, CancellationToken ct)
    {
        if (type is not ("post" or "page") || theme != shell.Descriptor.Theme)
            return Results.NotFound();
        if (request.ShowTemplate is not { } show)
            return Results.BadRequest();
        return await preferences.SaveAsync(theme, type, show, ct) ? Results.NoContent() : Results.Unauthorized();
    }

    private static async Task<IReadOnlyList<ContentTemplateChoice>> ContentTemplateChoicesAsync(IVisualTemplateStore visuals, Content content,
        bool staticFrontPage, IReadOnlyList<ContentTemplate> assignable, IReadOnlyList<WorkspaceTemplate> entries, CancellationToken ct)
    {
        var choices = new List<ContentTemplateChoice>();
        if (await visuals.OpenForContentAsync(content with { Template = null }, staticFrontPage, ct) is { } fallback)
        {
            var entry = entries.FirstOrDefault(item => Path.ChangeExtension(item.File.Path, ".json") == fallback.Path);
            choices.Add(new(ContentEditService.DefaultTemplate, entry?.Title ?? fallback.Document.Title ?? Path.GetFileNameWithoutExtension(fallback.Path),
                fallback.Document.Body));
        }
        foreach (var item in assignable)
        {
            if (await visuals.OpenAsync($"templates/{item.Name}.json", ct) is { } snapshot)
            {
                var entry = entries.FirstOrDefault(entry => Path.ChangeExtension(entry.File.Path, ".json") == snapshot.Path);
                choices.Add(new(item.Name, entry?.Title ?? item.Title, snapshot.Document.Body));
            }
        }
        return choices;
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
                limit.MaxRequestBodySize = (http.Request.Path.Value?.EndsWith("/linked", StringComparison.OrdinalIgnoreCase) == true ? 8 : 2) * 1024 * 1024 + 65536;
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
        return Canvas(template.Document.Body, template.Version, description: template.Document.Description);
    }

    private static async Task<IResult> SaveAsync(HttpContext http, string? path, IVisualTemplateStore store, TemplateDraftService drafts, ShellBuildContext shell, CancellationToken ct)
    {
        if (!ValidPath(path) || await LoadAsync(http, path!, store, drafts, shell, ct) is not { } template)
            return Results.NotFound();
        if (await ReadBodyAsync(http, ct) is not { Body: { } body } request)
            return Results.BadRequest();
        var document = WithWrite(template.Document, body, request.Description);
        var result = await store.SaveAsync(template.Path, document, request.EntityVersion, ct);
        return SaveResult(result, document.Description);
    }

    private static async Task<IResult> RenameAsync(HttpContext http, string? path, IVisualTemplateStore store,
        TemplateWorkspaceService workspace, ShellBuildContext shell, CancellationToken ct)
    {
        if (!ValidPath(path) || shell.Descriptor.Theme is not { } theme ||
            await ReadBodyAsync(http, ct) is not { Title: { } name, EntityVersion: { } expected } ||
            name.Trim() is not { Length: > 0 and <= 200 } title)
        {
            return Results.BadRequest();
        }

        if (await workspace.ListAsync(theme, ct) is not { } entries ||
            !entries.Any(entry => entry.File.Path == path && entry.File.Overridden && entry.Origin is null) ||
            await store.OpenAsync(path!, ct) is not { Version: { } actual } template || template.Path != path)
        {
            return Results.NotFound();
        }

        if (actual != expected)
            return Results.Conflict();
        var result = await store.SaveAsync(template.Path, template.Document with { Title = title }, expected, ct);
        return result?.Override is not null ? Results.NoContent() : SaveResult(result);
    }

    private static async Task<IResult> SaveLinkedAsync(HttpContext http, string? path, IVisualTemplateStore store,
        TemplateDraftService drafts, ShellBuildContext shell, SiteTemplatePartsService parts, NetPressDbContext db,
        ICapabilityChecker capabilities, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme)
            return Results.NotFound();
        if (!http.Request.HasJsonContentType())
            return Results.BadRequest();

        TemplateWorkbenchBatch? request;
        try
        {
            request = await http.Request.ReadFromJsonAsync(TemplateWorkbenchJsonContext.Default.TemplateWorkbenchBatch, ct);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (request is not { Parts: { Count: > 0 and <= 24 } writes } ||
            writes.Any(static write => write is not { Slug.Length: > 0 and <= 240, Body: not null }) ||
            writes.Select(static write => write.Slug).Distinct(StringComparer.Ordinal).Count() != writes.Count)
        {
            return Results.BadRequest();
        }
        var templates = new List<(string Path, VisualTemplateSnapshot Snapshot, TemplateWorkbenchWrite Write)>();
        if (request.Template is { } templateWrite)
        {
            if (templateWrite.Body is null || request.Templates is not null)
                return Results.BadRequest();
            if (!ValidPath(path) || await LoadAsync(http, path!, store, drafts, shell, ct) is not { } snapshot)
                return Results.NotFound();
            templates.Add((path!, snapshot, templateWrite));
        }
        else if (request.Templates is { } templateWrites)
        {
            if (path is not null || templateWrites.Count is < 1 or > 24 ||
                templateWrites.Any(static write => write is not { Body: not null, Path.Length: > 0 and <= 240 } || write.DraftQuery is { Length: > 1024 }))
            {
                return Results.BadRequest();
            }

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var write in templateWrites)
            {
                var draft = TemplateDraftRequest.Read(new QueryCollection(QueryHelpers.ParseQuery(write.DraftQuery)));
                if (await LoadAsync(write.Path!, store, drafts, shell, draft, ct) is not { } snapshot)
                    return Results.NotFound();
                if (!paths.Add(snapshot.Path))
                    return Results.BadRequest();
                templates.Add((write.Path!, snapshot, write));
            }
        }
        else if (path is not null || writes.Count < 2)
        {
            return Results.BadRequest();
        }

        var unfiltered = await capabilities.HasAsync(http.User, Capabilities.HtmlUnfiltered, ct);
        var author = http.User.GetUserId();
        return await db.SaveBatchAsync<IResult>(async token =>
        {
            var snapshots = new Dictionary<string, TemplateWorkbenchCanvas>(StringComparer.Ordinal);
            foreach (var write in writes)
            {
                if (await parts.GetAsync(theme, write.Slug!, token) is not { } part)
                    return (false, Results.NotFound());
                if (part.Version != write.EntityVersion)
                    return (false, Results.Conflict());
                var result = await parts.SaveAsync(theme, part, write.Body!, unfiltered, author, token);
                if (result.Part is not { Body: { } saved } updated)
                    return (false, PartError(result.Status));
                snapshots.Add(part.Slug, Snapshot(saved, updated.Version, updated.UpdatedAt));
            }
            if (templates.Count == 0)
                return (true, Results.Ok(new { parts = snapshots }));

            var roots = new Dictionary<string, TemplateWorkbenchCanvas>(StringComparer.Ordinal);
            foreach (var (key, template, write) in templates)
            {
                var document = WithWrite(template.Document, write.Body!, write.Description);
                var result = await store.SaveAsync(template.Path, document, write.EntityVersion, token);
                if (result?.Override is not { } saved)
                    return (false, SaveResult(result));
                roots.Add(key, Snapshot(BlockTree.Parse(saved.Content), new(saved.Id, saved.Version), saved.UpdatedAt, document.Description));
            }
            return request.Template is not null
                ? (true, Results.Ok(new { template = roots[path!], parts = snapshots }))
                : (true, Results.Ok(new { templates = roots, parts = snapshots }));
        }, ct);
    }

    private static Task<VisualTemplateSnapshot?> LoadAsync(HttpContext http, string path, IVisualTemplateStore store,
        TemplateDraftService drafts, ShellBuildContext shell, CancellationToken ct) =>
        LoadAsync(path, store, drafts, shell, TemplateDraftRequest.Read(http.Request.Query), ct);

    private static async Task<VisualTemplateSnapshot?> LoadAsync(string path, IVisualTemplateStore store, TemplateDraftService drafts,
        ShellBuildContext shell, TemplateDraftRequest? request, CancellationToken ct)
    {
        var existing = await store.OpenAsync(path, ct);
        if (existing is not null || shell.Descriptor.Theme is not { } theme || request is null)
            return existing;
        var seed = await drafts.SeedAsync(theme, request, ct);
        return seed?.Path == path ? seed : null;
    }

    private static async Task<IResult> HistoryAsync(string? path, bool? snapshot, IVisualTemplateStore store, CancellationToken ct)
    {
        if (!ValidPath(path))
            return Results.NotFound();
        if (snapshot != true)
            return Results.Ok(await store.HistoryAsync(path!, ct));

        var entityVersion = (await store.OpenAsync(path!, ct))?.Version;
        var revisions = await store.HistoryAsync(path!, ct);
        if ((await store.OpenAsync(path!, ct))?.Version != entityVersion ||
            revisions.Count > 0 && revisions[0].Version != entityVersion?.Version)
        {
            return Results.Conflict();
        }
        return Results.Ok(new { entityVersion, requiresEntity = true, revisions });
    }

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

    private static async Task<IResult> ReadPartAsync(string region, ShellBuildContext shell, SiteTemplatePartsService parts, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || await parts.GetAsync(theme, region, ct) is not { } part)
            return Results.NotFound();
        return Canvas(part.Body ?? BlockTree.Empty, part.Version, part.UpdatedAt);
    }

    private static async Task<IResult> SavePartAsync(HttpContext http, string region, ShellBuildContext shell, SiteTemplatePartsService parts, ICapabilityChecker capabilities, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || await parts.GetAsync(theme, region, ct) is not { } part)
            return Results.NotFound();
        if (await ReadBodyAsync(http, ct) is not { Body: { } body } request)
            return Results.BadRequest();
        if (request.EntityVersion != part.Version)
            return Results.Conflict();
        var unfiltered = await capabilities.HasAsync(http.User, Capabilities.HtmlUnfiltered, ct);
        var result = await parts.SaveAsync(theme, part, body, unfiltered, http.User.GetUserId(), ct);
        return result.Part is { Body: { } saved } updated ? Canvas(saved, updated.Version, updated.UpdatedAt) : PartError(result.Status);
    }

    private static async Task<IResult> PreviewPartAsync(HttpContext http, string region, ShellBuildContext shell, SiteTemplatePartsService parts, IBlockRenderer renderer, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || await parts.GetAsync(theme, region, ct) is not { } part)
            return Results.NotFound();
        var preview = await RegionAdminService.RenderBodyPreviewAsync(part.Body, renderer, ct);
        http.Response.Headers.ContentSecurityPolicy = "sandbox allow-same-origin; default-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' data: https: http:; font-src 'self' data:; frame-ancestors 'self'; base-uri 'self'";
        return Results.Content(preview ?? "<!doctype html><meta charset=\"utf-8\">", "text/html; charset=utf-8");
    }

    private static async Task<IResult> PartHistoryAsync(string region, bool? snapshot, ShellBuildContext shell, SiteTemplatePartsService parts, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || await parts.GetAsync(theme, region, ct) is not { } part)
            return Results.NotFound();
        var revisions = await parts.HistoryAsync(theme, part, ct);
        if (snapshot != true)
            return Results.Ok(revisions);
        if (await parts.GetAsync(theme, region, ct) is not { } current)
            return Results.NotFound();
        if (current.Version != part.Version)
            return Results.Conflict();
        return Results.Ok(new { entityVersion = part.Version, requiresEntity = part.Content is null, revisions });
    }

    private static async Task<IResult> RestorePartAsync(HttpContext http, string region, long revision, ShellBuildContext shell,
        SiteTemplatePartsService parts, ICapabilityChecker capabilities, CancellationToken ct)
    {
        if (await ReadBodyAsync(http, ct) is not { EntityVersion: { } expected })
            return Results.BadRequest();
        if (shell.Descriptor.Theme is not { } theme || await parts.GetAsync(theme, region, ct) is not { } part)
            return Results.NotFound();
        if (expected != part.Version)
            return Results.Conflict();

        var unfiltered = await capabilities.HasAsync(http.User, Capabilities.HtmlUnfiltered, ct);
        var result = await parts.RestoreAsync(theme, part, revision, unfiltered, http.User.GetUserId(), ct);
        return result.Part is { Body: { } body } updated
            ? Results.Ok(new { body, entityVersion = updated.Version, version = updated.Version?.Version ?? 0, updated.UpdatedAt, updated.Title })
            : PartError(result.Status);
    }

    private static async Task<IResult> ChangePartAsync(HttpContext http, ShellBuildContext shell, SiteTemplatePartsService parts, ICapabilityChecker capabilities, IStringLocalizer translator, CancellationToken ct)
    {
        if (shell.Descriptor.Theme is not { } theme || !http.Request.HasFormContentType)
            return Results.BadRequest();

        var form = await http.Request.ReadFormAsync(ct);
        var operation = form["operation"].ToString();
        var title = form["title"].ToString();
        var area = form["area"].ToString();
        var author = http.User.GetUserId();
        var unfiltered = await capabilities.HasAsync(http.User, Capabilities.HtmlUnfiltered, ct);
        var back = AdminPaths.PatternWorkspaceReturn(form["back"]) ?? AdminPaths.SiteEditorPatterns + "?kind=parts";

        TemplatePartWrite result;
        if (operation == "create")
        {
            result = await parts.CreateAsync(theme, title, area, BlockTree.Empty, author, unfiltered, ct);
        }
        else
        {
            if (operation is not ("duplicate" or "rename" or "delete" or "reset"))
                return Results.BadRequest();
            if (await parts.GetAsync(theme, form["slug"].ToString(), ct) is not { } part)
                return ChangeError(TemplatePartWriteStatus.Missing);

            var expected = long.TryParse(form["expectedId"], out var id) && int.TryParse(form["expectedVersion"], out var version)
                ? new VisualEntityVersion(id, version) : null;
            if (expected != part.Version)
                return ChangeError(TemplatePartWriteStatus.Conflict);

            result = operation switch
            {
                "duplicate" => await parts.CreateAsync(theme, title, area, part.Body ?? BlockTree.Empty, author, unfiltered, ct),
                "rename" => await parts.RenameAsync(theme, part, title, unfiltered, ct),
                "reset" => await parts.ResetAsync(theme, part, ct),
                _ => await parts.DeleteAsync(part, ct),
            };
        }
        if (result.Status != TemplatePartWriteStatus.Saved)
            return ChangeError(result.Status);

        if (operation is "delete" or "reset" &&
            http.Request.GetTypedHeaders().Accept?.Any(static item => item.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)) == true)
        {
            return Results.NoContent();
        }

        return Results.LocalRedirect(result.Part is { } created && operation is "create" or "duplicate"
            ? QueryHelpers.AddQueryString(AdminPaths.SiteEditorPatternParts + "/" + Uri.EscapeDataString(created.Slug), "siteEditorBack", back) : back);

        IResult ChangeError(TemplatePartWriteStatus status)
        {
            if (http.Request.GetTypedHeaders().Accept?.Any(static item => item.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)) != true)
                return PartError(status);
            AdminFlash.Error(http.Response, translator[status is TemplatePartWriteStatus.Conflict or TemplatePartWriteStatus.Missing
                ? "AdminAction.TheFormHasExpiredPleaseTryAgain" : "Actions.SavingFailed"].Value);
            return Results.LocalRedirect(back);
        }
    }

    private static IResult PartError(TemplatePartWriteStatus status) => status switch
    {
        TemplatePartWriteStatus.Missing => Results.NotFound(),
        TemplatePartWriteStatus.Conflict => Results.Conflict(),
        _ => Results.BadRequest(),
    };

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

    private static VisualTemplateDocument WithWrite(VisualTemplateDocument document, BlockTree body, string? description) =>
        document with { Body = body, Description = description is null ? document.Description : description.Trim() };

    private static IResult SaveResult(TemplateSaveResult? result, string? description = null) => result switch
    {
        { Override: { } saved } => Canvas(BlockTree.Parse(saved.Content), new(saved.Id, saved.Version), saved.UpdatedAt, description),
        { Vetoed: true } => Results.UnprocessableEntity(new { message = string.Join("\n", result.Messages) }),
        _ => Results.Conflict(),
    };

    private static IResult Canvas(BlockTree body, VisualEntityVersion? entityVersion, DateTimeOffset? updatedAt = null, string? description = null) =>
        Results.Ok(Snapshot(body, entityVersion, updatedAt, description));

    private static TemplateWorkbenchCanvas Snapshot(BlockTree body, VisualEntityVersion? entityVersion, DateTimeOffset? updatedAt, string? description = null) =>
        new(body, entityVersion, entityVersion?.Version ?? 0, updatedAt, string.IsNullOrEmpty(description) ? null : description);
}

internal class TemplateWorkbenchWrite
{
    public BlockTree? Body { get; set; }
    public VisualEntityVersion? EntityVersion { get; set; }
    public string? Description { get; set; }
    public string? Title { get; set; }
}

internal sealed class TemplateWorkbenchPartWrite : TemplateWorkbenchWrite
{
    public string? Slug { get; set; }
}

internal sealed class TemplateWorkbenchTemplateWrite : TemplateWorkbenchWrite
{
    public string? Path { get; set; }
    public string? DraftQuery { get; set; }
}

internal sealed class TemplateWorkbenchBatch
{
    public TemplateWorkbenchWrite? Template { get; set; }
    public List<TemplateWorkbenchTemplateWrite>? Templates { get; set; }
    public List<TemplateWorkbenchPartWrite>? Parts { get; set; }
}

internal sealed record TemplateWorkbenchCanvas(BlockTree Body, VisualEntityVersion? EntityVersion, long Version, DateTimeOffset? UpdatedAt, string? Description);

internal sealed record ContentTemplateCanvas(BlockTree Body, string Title, string EditUrl, bool CanAssign, bool CanChange, IReadOnlyList<ContentTemplateChoice>? Choices);

internal sealed record ContentTemplateChoice(string Value, string Title, BlockTree Body);

internal sealed record CreatedContentTemplate(long Id, string Slug, string Title, string EditUrl);

internal sealed class ContentTemplateName
{
    public string? Title { get; set; }
}

internal sealed class ContentTemplatePreference
{
    public bool? ShowTemplate { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TemplateWorkbenchWrite))]
[JsonSerializable(typeof(TemplateWorkbenchBatch))]
internal sealed partial class TemplateWorkbenchJsonContext : JsonSerializerContext;
