using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using NetPress.Contents.Fields;
using NetPress.Documents;
using NetPress.Plugins;

namespace NetPress.Admin.Services;

/// <summary>按账号及目录保存站点编辑器视图。当前地址的显式参数优先。</summary>
internal sealed class DirectoryViewPreferences(AdminContext admin, IDocumentStoreFactory documents, IDistributedLock writeLock)
{
    internal const string Pages = "pages";
    internal const string Templates = "templates";
    internal const string Patterns = "patterns";
    internal const string Parts = "parts";

    private const string Collection = "site-directory-views";
    private readonly IDocumentStore<string> _store = documents.Create("netpress.admin", FieldJsonContext.Default.String, new DocumentIndexes<string>());

    internal static bool Supports(string directory) => directory is Pages or Templates or Patterns or Parts;

    internal async Task<(ListQuery Query, bool IsModified)> ResolveAsync(string directory, Uri uri, CancellationToken cancellationToken)
    {
        var path = uri.AbsolutePath.TrimEnd('/');
        if (admin.UserId is not { } id || await _store.GetAsync(Collection, Key(directory, id), cancellationToken) is not { } saved)
            return (ListQuery.Parse(path + uri.Query), false);

        var query = QueryHelpers.ParseQuery(uri.Query);
        var legacyOrder = directory == Pages && query.ContainsKey("order");
        var preferences = QueryHelpers.ParseQuery(saved);
        var savedView = TemplateView(preferences.GetValueOrDefault("view"));
        var view = query.TryGetValue("view", out var requested) ? TemplateView(requested) : savedView;
        var unusedPreviewField = view == "grid" ? "showPreview" : "hidePreview";
        var explicitTemplateFilter = directory == Templates && query.Keys.Any(IsTemplateAuthorField);
        foreach (var (key, values) in preferences)
        {
            if (legacyOrder && key is "sortBy" or "direction" ||
                directory == Templates && (key == unusedPreviewField || view != savedView && IsTemplateLayoutField(key) ||
                    explicitTemplateFilter && IsTemplateAuthorField(key)))
            {
                continue;
            }
            query.TryAdd(key, values);
        }
        if (directory == Pages && !legacyOrder && query.ContainsKey("direction"))
            query.TryAdd("sortBy", "title");
        return (ListQuery.Parse(path + QueryString.Create(query)), true);
    }

    internal async Task<bool> SaveAsync(string directory, IFormCollection form, CancellationToken cancellationToken)
    {
        if (admin.UserId is not { } id)
            return false;

        var key = Key(directory, id);
        if (form["reset"] == "1")
        {
            await using var lease = await writeLock.AcquireAsync("netpress.admin." + Collection, cancellationToken);
            await _store.DeleteAsync(Collection, key, cancellationToken);
            return true;
        }

        var changes = new Dictionary<string, StringValues>(StringComparer.Ordinal);
        foreach (var field in form["field"].OfType<string>())
        {
            if (!Allows(directory, field) || !TryNormalize(directory, field, form[field], out var values))
                return false;
            changes[field] = values;
        }
        if (changes.Count == 0)
            return false;

        await using (await writeLock.AcquireAsync("netpress.admin." + Collection, cancellationToken))
        {
            var current = await _store.GetAsync(Collection, key, cancellationToken);
            var saved = QueryHelpers.ParseQuery(current);
            foreach (var (field, values) in changes)
            {
                if (values.Count == 0)
                    saved.Remove(field);
                else
                    saved[field] = values;
            }

            if (saved.Count == 0)
                await _store.DeleteAsync(Collection, key, cancellationToken);
            else if (QueryString.Create(saved).Value is { } next && next != current)
                await _store.SaveAsync(Collection, key, next, cancellationToken);
        }
        return true;
    }

    private static string Key(string directory, long userId) => directory + "-" + userId.ToString(CultureInfo.InvariantCulture);

    private static string TemplateView(StringValues value) => value.Count > 0 && value[^1] is "table" or "list" ? value[^1]! : "grid";

    private static bool IsTemplateLayoutField(string field) => field is "density" or "previewWidth" or "hidePreview" or "showPreview";

    private static bool IsTemplateAuthorField(string field) => field is "authorFilter" or "author" or "authorOperator";

    private static bool Allows(string directory, string field) => field is "view" or "density" || directory switch
    {
        Pages => field is "pageSize" or "sortBy" or "direction" or "property" or "author" or "authorOperator" or "pageStatus" or "dateFrom" or "dateTo",
        Templates => field is "pageSize" or "sort" or "dir" or "previewWidth" or "hidePreview" or "showPreview" or "hideAuthor" or "hideDescription" || IsTemplateAuthorField(field),
        Patterns => field is "size" or "dir" or "previewWidth" or "preview" or "titleField" or "statusField" or "sync",
        Parts => field is "size" or "dir" or "previewWidth" or "preview",
        _ => false,
    };

    private static bool TryNormalize(string directory, string field, StringValues submitted, out StringValues values)
    {
        values = StringValues.Empty;
        var multiple = field is "property" or "pageStatus" || field == "author" && directory == Pages;
        if (submitted.Count > (multiple ? 100 : 1))
            return false;
        var candidates = submitted.OfType<string>().Where(static value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (candidates.Any(value => !IsValid(directory, field, value)))
            return false;

        if (candidates.Length > 0 && (multiple || candidates[0] != Default(directory, field)))
            values = new StringValues(candidates);
        return true;
    }

    private static bool IsValid(string directory, string field, string value) => field switch
    {
        "view" => value is "grid" or "table" || value == "list" && directory is Pages or Templates,
        "density" => value is "comfortable" or "balanced" or "compact",
        "size" => value is "10" or "20" or "50" or "100",
        "pageSize" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size is > 0 and <= 200,
        "sort" => value is "title" or "source",
        "sortBy" => value is "author" or "published" or "updated" or "slug" or "parent" or "discussion" or "title",
        "dir" or "direction" => value is "asc" or "desc",
        "previewWidth" => value is "120" or "170" or "200" or "290" or "350" or "430" || directory is Templates or Patterns && value == "230",
        "hidePreview" or "showPreview" or "hideAuthor" or "hideDescription" => value == "1",
        "preview" or "titleField" or "statusField" => value == "hide",
        "sync" => value is "all" or "synced" or "unsynced",
        "property" => value is "custom" or "image" or "author" or "status" or "date" or "slug" or "parent" or "discussion" or "template" or "notes",
        "authorFilter" => value == "1",
        "author" => directory == Templates ? TemplateWorkspaceService.IsAuthorKey(value) : long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0,
        "authorOperator" => value is "include" or "exclude",
        "dateFrom" or "dateTo" => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        "pageStatus" => value.Length <= 80 && value.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'),
        _ => false,
    };

    private static string? Default(string directory, string field) => field switch
    {
        "view" => directory == Pages ? "list" : "grid",
        "density" => "balanced",
        "pageSize" or "size" => "20",
        "sort" or "sortBy" => "title",
        "dir" when directory == Patterns => null,
        "dir" or "direction" => "asc",
        "previewWidth" => directory is Templates or Patterns ? "230" : "200",
        "sync" => "all",
        "authorOperator" => "include",
        _ => null,
    };
}
