using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Plugins;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static partial class PatternWorkspaceEndpoints
{
    internal static string AssignPatternCategories => Capabilities.Terms(PatternContent.CategoryTaxonomy, Capabilities.Assign);
    internal static string ManagePatternCategories => Capabilities.Terms(PatternContent.CategoryTaxonomy, Capabilities.Manage);
    private const string PatternCategoryLock = "netpress.admin.pattern-category";

    private static Dictionary<string, IReadOnlyList<long>> CategoryAssignments(IReadOnlyList<long> ids) =>
        ids.Count > 0 ? new Dictionary<string, IReadOnlyList<long>> { [PatternContent.CategoryTaxonomy] = ids }
            : new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);

    private static async Task<(IReadOnlyList<long> Ids, IResult? Error)> ReadCategoryAssignmentsAsync(
        HttpContext http, IFormCollection form, PatternWorkspaceService workspace, ITermStore store, ICapabilityChecker capabilities,
        IDistributedLock categoryLock, CancellationToken ct)
    {
        var ids = new HashSet<long>();
        foreach (var value in form["categoryId"])
        {
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                return ([], Results.BadRequest());
            ids.Add(id);
        }
        var names = form["categoryName"].Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(static name => name!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Count + names.Length > 100 || names.Any(static name => !ValidTitle(name)))
            return ([], Results.BadRequest());
        if (ids.Count + names.Length == 0)
            return ([], null);
        if (!await capabilities.HasAsync(http.User, AssignPatternCategories, ct))
            return ([], Results.StatusCode(StatusCodes.Status403Forbidden));

        if (names.Length == 0)
        {
            var found = await store.QueryAsync(new TermQuery
            {
                Taxonomy = PatternContent.CategoryTaxonomy,
                Ids = [.. ids],
                Unpaged = true,
            }, ct);
            return found.Items.Count == ids.Count ? ([.. ids], null) : ([], Results.BadRequest());
        }

        var canManage = await capabilities.HasAsync(http.User, ManagePatternCategories, ct);
        var registered = await workspace.CategoriesAsync(ct);
        await using var lease = await categoryLock.AcquireAsync(PatternCategoryLock, ct);
        var existing = (await store.QueryAsync(new TermQuery { Taxonomy = PatternContent.CategoryTaxonomy, Unpaged = true }, ct)).Items;
        if (!ids.IsSubsetOf(existing.Select(static item => item.Id)))
            return ([], Results.BadRequest());
        var missing = new List<string>();
        foreach (var name in names)
        {
            if (existing.FirstOrDefault(term => term.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } term)
                ids.Add(term.Id);
            else
                missing.Add(name);
        }
        if (missing.Count > 0 && !canManage)
            return ([], Results.StatusCode(StatusCodes.Status403Forbidden));
        foreach (var name in missing)
        {
            var category = registered.FirstOrDefault(item => item.Label.Equals(name, StringComparison.OrdinalIgnoreCase) && item.Name != "query");
            var current = category is null ? null : await store.FindAsync(PatternContent.CategoryTaxonomy, category.Name, ct);
            var term = current ?? (await store.SaveAsync(new TermDraft(PatternContent.CategoryTaxonomy)
            {
                Name = category?.Label ?? name,
                Slug = category?.Name,
            }, ct)).Term;
            if (term is null)
                return ([], Results.BadRequest());
            ids.Add(term.Id);
        }
        return ([.. ids], null);
    }

    private static async Task<Term?> ReadImportCategoryAsync(HttpContext http, PatternWorkspaceService workspace, ITermStore store,
        ICapabilityChecker capabilities, IDistributedLock categoryLock, CancellationToken ct)
    {
        var slug = http.Request.Query["category"].ToString();
        if (slug.Length == 0 || slug is "my-patterns" or "uncategorized" ||
            !await capabilities.HasAsync(http.User, AssignPatternCategories, ct))
        {
            return null;
        }

        await using var lease = await categoryLock.AcquireAsync(PatternCategoryLock, ct);
        if (await store.FindAsync(PatternContent.CategoryTaxonomy, slug, ct) is { } term)
            return term;
        if (!await capabilities.HasAsync(http.User, ManagePatternCategories, ct) ||
            (await workspace.CategoriesAsync(ct)).FirstOrDefault(category => category.Name == slug) is not { } registered)
        {
            return null;
        }
        return (await store.SaveAsync(new TermDraft(PatternContent.CategoryTaxonomy)
        {
            Name = registered.Label,
            Slug = slug,
        }, ct)).Term;
    }

    private static async Task<IResult> SaveCategoryAsync(HttpContext http, IFormCollection form, string operation, ITermStore store,
        ICapabilityChecker capabilities, IDistributedLock categoryLock, IStringLocalizer translator, CancellationToken ct)
    {
        if (!InSiteEditor(http) || !await capabilities.HasAsync(http.User, Capabilities.SiteThemes, ct) ||
            !await capabilities.HasAsync(http.User, ManagePatternCategories, ct))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        var slug = http.Request.Query["category"].ToString();
        if (!Slugs.IsValid(slug) || slug is "my-patterns" or "uncategorized" ||
            !int.TryParse(form["version"], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            return Results.BadRequest();
        }

        await using var lease = await categoryLock.AcquireAsync(PatternCategoryLock, ct);
        if (await store.FindAsync(PatternContent.CategoryTaxonomy, slug, ct) is not { } term)
            return Results.NotFound();
        if (term.Version != version)
            return Error(http, translator["PatternTools.Conflict"].Value);

        try
        {
            if (operation == "category-delete")
            {
                await store.DeleteAsync(term.Id, ct);
                return Results.Redirect(WorkspaceUrl(http, null, clearCategory: true));
            }
            var name = form["title"].ToString().Trim();
            if (!ValidTitle(name))
                return Error(http, translator["PatternTools.InvalidName"].Value);
            var matches = await store.QueryAsync(new TermQuery { Taxonomy = PatternContent.CategoryTaxonomy, Search = name, Unpaged = true }, ct);
            if (matches.Items.Any(item => item.Id != term.Id && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return Error(http, translator[I18n.Mark("PatternWorkspace.CategoryNameExists")].Value);
            if (await store.SaveAsync(term.ToDraft() with { Name = name }, ct) is not { Term: not null, Vetoed: false })
                return Error(http, translator["PatternTools.SaveFailed"].Value);
            return Results.Redirect(WorkspaceUrl(http, null) + "#np-pattern-category-actions");
        }
        catch (ContentConflictException)
        {
            return Error(http, translator["PatternTools.Conflict"].Value);
        }
        catch (ContentException)
        {
            return Error(http, translator["PatternTools.SaveFailed"].Value);
        }
    }
}
