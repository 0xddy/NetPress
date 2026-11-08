using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static partial class PatternWorkspaceEndpoints
{
    public const string ActionPath = "/admin/_actions/pattern";
    public const string DownloadPath = "/admin/_actions/pattern-json";
    private const int FileLimit = 2 * 1024 * 1024;
    private static readonly string[] WorkspaceFilters = ["q", "category", "source", "sync", "page", "view", "dir", "density", "size", "preview"];

    private static async Task<IResult> DownloadAsync(
        HttpContext http, PatternWorkspaceService workspace, ICapabilityChecker capabilities, CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!await CanBrowseAsync(http, workspace, capabilities, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var name = http.Request.Query["name"].ToString();
        if (workspace.Writer is not { } writer || name.Length is 0 or > 240 || await workspace.FindAsync(name, ct) is not { } pattern)
            return Results.NotFound();
        var document = new JsonObject
        {
            ["__file"] = "wp_block",
            ["title"] = pattern.Title,
            ["content"] = await writer.WriteAsync(pattern.Content, ct),
            ["syncStatus"] = pattern.Synced ? "" : PatternContent.Unsynced,
        };
        http.Response.Headers.CacheControl = "no-store";
        var stem = string.Concat(pattern.Title.ToLowerInvariant().Take(100).Select(static c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
        return Results.File(Encoding.UTF8.GetBytes(document.ToJsonString()), "application/json", (stem.Length == 0 ? "pattern" : stem) + ".json");
    }

    private static async Task<IResult> SaveAsync(
        HttpContext http, IAntiforgery antiforgery, PatternWorkspaceService workspace, IContentStore contents,
        IContentAuthorizer authorizer, ICapabilityChecker capabilities, ITermStore termsStore, IStringLocalizer translator, CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!http.Request.HasFormContentType)
            return Results.BadRequest();
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = FileLimit + 64 * 1024;

        IFormCollection form;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            form = await http.Request.ReadFormAsync(ct);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest();
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest();
        }

        var operation = form["operation"].ToString();
        if (operation is not ("rename" or "duplicate" or "import" or "create" or "trash"))
            return Results.BadRequest();
        var name = form["name"].ToString();
        var title = form["title"].ToString().Trim();
        var editing = operation is "rename" or "trash";
        var canCreate = editing || await authorizer.CanCreateAsync(http.User, PatternContent.Type, ct);
        if (!canCreate)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        ContentDraft draft;
        if (operation == "create")
        {
            if (!ValidTitle(title))
                return Error(http, translator["PatternTools.InvalidName"].Value);
            var ids = new HashSet<long>();
            foreach (var value in form["categoryId"])
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                    return Results.BadRequest();
                ids.Add(id);
            }
            if (ids.Count > 100)
                return Results.BadRequest();
            if (ids.Count > 0 && !await capabilities.HasAsync(http.User, Capabilities.Terms(PatternContent.CategoryTaxonomy, Capabilities.Assign), ct))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            long[] assigned = ids.Count == 0 ? [] : (await termsStore.QueryAsync(new TermQuery
            { Taxonomy = PatternContent.CategoryTaxonomy, Ids = [.. ids], Unpaged = true }, ct)).Items.Select(static term => term.Id).ToArray();
            if (assigned.Length != ids.Count)
                return Results.BadRequest();
            draft = NewDraft(title, new BlockTree(), form["sync"].ToString() == PatternContent.Synced);
            if (assigned.Length > 0)
                draft = draft with { Terms = new Dictionary<string, IReadOnlyList<long>> { [PatternContent.CategoryTaxonomy] = assigned } };
        }
        else if (operation == "import")
        {
            if (workspace.Reader is not { } reader)
                return Results.NotFound();
            var uploaded = await ReadPatternAsync(form.Files.GetFile("file"), reader, ct);
            if (uploaded is null)
                return Error(http, translator["PatternTools.InvalidFile"].Value);
            draft = uploaded;
        }
        else
        {
            if (name.Length is 0 or > 240 || await workspace.FindAsync(name, ct) is not { } pattern)
                return Results.NotFound();
            if (operation != "trash" && !ValidTitle(title))
                return Error(http, translator["PatternTools.InvalidName"].Value, name);

            if (editing)
            {
                if (pattern.ContentId is not { } id || await contents.GetAsync(id, ct) is not { Type: PatternContent.Type } current ||
                    !await authorizer.CanAsync(http.User, operation == "trash" ? ContentOperation.Delete : ContentOperation.Edit, current, ct))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }
                if (!int.TryParse(form["version"], NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version != current.Version)
                    return Error(http, translator["PatternTools.Conflict"].Value, name);
                draft = operation == "trash" ? current.ToDraft() with { Status = ContentStatus.Trashed, AllowUnfilteredHtml = true, AllowCustomCss = true }
                    : current.ToDraft() with { Title = title, AllowUnfilteredHtml = true, AllowCustomCss = true };
            }
            else
            {
                var terms = await capabilities.HasAsync(http.User, Capabilities.Terms(PatternContent.CategoryTaxonomy, Capabilities.Assign), ct)
                    ? await workspace.CopyCategoriesAsync(pattern, ct) : new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
                draft = NewDraft(title, pattern.Content, form["sync"].ToString() == PatternContent.Synced) with
                {
                    Excerpt = pattern.Description,
                    Terms = terms,
                };
            }
        }

        if (!editing)
        {
            var publish = authorizer.RequiredCapabilities(http.User, ContentOperation.Publish, PatternContent.Type, null);
            var status = operation != "create" && await capabilities.HasAllAsync(http.User, publish, ct) ? ContentStatus.Published : ContentStatus.Draft;
            draft = draft with
            {
                AuthorId = http.User.GetUserId(),
                Status = status,
                AllowUnfilteredHtml = await capabilities.HasAsync(http.User, Capabilities.HtmlUnfiltered, ct),
            };
        }
        try
        {
            var result = await contents.SaveAsync(draft, ct);
            if (result.Content is not { } saved || result.Vetoed)
                return Error(http, translator["PatternTools.SaveFailed"].Value, name);
            AdminFlash.Success(http.Response, translator["Mediapicker.Saved"].Value);
            if (operation == "trash")
                return Results.Redirect(WorkspaceUrl(http, null));
            return Results.Redirect(saved.IsPublished
                ? WorkspaceUrl(http, PatternContent.UserNamespace + "/" + saved.Id.ToString(CultureInfo.InvariantCulture))
                : EditorUrl(http, saved.Id));
        }
        catch (ContentConflictException)
        {
            return Error(http, translator["PatternTools.Conflict"].Value, name);
        }
        catch (ContentException)
        {
            return Error(http, translator["PatternTools.SaveFailed"].Value, name);
        }
    }

    private static bool ValidTitle(string title) => title.Length is > 0 and <= 200;

    private static ContentDraft NewDraft(string title, BlockTree body, bool synced) => new(PatternContent.Type)
    {
        Title = title,
        Body = body,
        AllowCustomCss = true,
        Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [PatternContent.SyncStatusField] = JsonSerializer.SerializeToElement(synced ? PatternContent.Synced : PatternContent.Unsynced, BlockTreeJsonContext.Default.String),
        },
    };

    private static async Task<ContentDraft?> ReadPatternAsync(IFormFile? file, IWordPressBlockReader reader, CancellationToken ct)
    {
        if (file is null || file.Length is 0 or > FileLimit)
            return null;
        try
        {
            await using var stream = file.OpenReadStream();
            using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 16 }, ct);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Read(root, "__file") != "wp_block" ||
                Read(root, "title")?.Trim() is not { } title || !ValidTitle(title) || Read(root, "content") is not { } markup)
            {
                return null;
            }
            return NewDraft(title, reader.Read(markup), Read(root, "syncStatus") != PatternContent.Unsynced);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Read(JsonElement root, string key) =>
        root.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static IResult Error(HttpContext http, string message, string? name = null)
    {
        AdminFlash.Error(http.Response, message);
        return Results.Redirect(WorkspaceUrl(http, name));
    }

    private static string WorkspaceUrl(HttpContext http, string? name)
    {
        var query = string.IsNullOrEmpty(name) ? QueryString.Empty : QueryString.Create("name", name);
        foreach (var key in WorkspaceFilters)
        {
            if (http.Request.Query[key].ToString() is { Length: > 0 and <= 512 } value)
                query = query.Add(key, value);
        }
        return InSiteEditor(http) ? AdminPaths.SiteEditorPatterns + QueryString.Create("kind", "patterns").Add(query) : AdminPaths.PatternWorkspace + query;
    }

    private static bool InSiteEditor(HttpContext http) => http.Request.Query["workspace"] == "site-editor";

    private static string EditorUrl(HttpContext http, long id)
    {
        var edit = AdminPaths.ContentEdit(PatternContent.Type, id) + "?editor=block";
        return InSiteEditor(http) ? QueryHelpers.AddQueryString(edit, "siteEditorBack", WorkspaceUrl(http, null)) : edit;
    }
}
