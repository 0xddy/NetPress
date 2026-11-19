using System.Text.Json;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Services;

internal sealed record SiteTemplatePart(
    string Slug, string Title, string Area, bool FromTheme, string? Author, VisualEntityVersion? Version,
    BlockTree? Body = null, DateTimeOffset? UpdatedAt = null, Content? Content = null);

internal enum TemplatePartWriteStatus { Saved, Missing, Conflict, Invalid }

internal sealed record TemplatePartWrite(TemplatePartWriteStatus Status, SiteTemplatePart? Part = null);

internal sealed record PartRevisionDocument(string Title, BlockTree Body);

internal sealed record PartRevision(long Version, DateTimeOffset SavedAt, PartRevisionDocument Document, long? AuthorId = null, string? AuthorName = null);

/// <summary>在同一目录中管理主题默认部件、独立部件和导航覆盖层。</summary>
internal sealed class SiteTemplatePartsService(
    RegionAdminService regions, IRegionStore regionStore, IContentStore contents, IUserDirectory users,
    IStringLocalizer translator, INavigationOverlayFiles? overlays = null)
{
    internal const string OverlayArea = "navigation-overlay";

    internal static bool ValidArea(string? area) => area is "general" or "header" or "footer" or OverlayArea;

    internal async Task<IReadOnlyList<SiteTemplatePart>> ListAsync(string theme, CancellationToken ct)
    {
        var savedRegions = (await regionStore.ListAsync(theme, ct)).ToDictionary(static part => part.Region, StringComparer.Ordinal);
        var items = regions.Declared(theme).ToDictionary(static part => part.Name, part =>
        {
            var saved = savedRegions.GetValueOrDefault(part.Name);
            return new SiteTemplatePart(part.Name, translator[part.Label].Value, DeclaredArea(part.Name), true, null,
                saved is null ? null : new(saved.Id, saved.Version), UpdatedAt: saved?.UpdatedAt);
        }, StringComparer.Ordinal);
        var overlayFiles = overlays is null ? null : await overlays.ListAsync(theme, ct);
        if (overlayFiles is not null)
        {
            foreach (var (slug, title) in overlayFiles)
                items.TryAdd(slug, new(slug, title, OverlayArea, true, null, null));
        }

        var authors = new Dictionary<long, string?>();
        foreach (var type in new[] { TemplatePartContent.Type, NavigationOverlayTemplate.Type })
        {
            var query = new ContentQuery { Types = [type], Statuses = [ContentStatus.Published], PageSize = ContentQuery.MaxPageSize }
                .WhereField(type == TemplatePartContent.Type ? TemplatePartContent.ThemeField : NavigationOverlayTemplate.ThemeField, FieldOp.Equal, theme);
            ContentPage page;
            do
            {
                page = await contents.QueryAsync(query, ct);
                foreach (var content in page.Items)
                {
                    if (Describe(content, theme, overlayFiles) is not { } item || items.TryGetValue(item.Slug, out var existing) && existing.Area != OverlayArea)
                        continue;
                    if (!item.FromTheme && content.AuthorId is { } id)
                    {
                        if (!authors.TryGetValue(id, out var author))
                            authors[id] = author = (await users.GetAsync(id, ct))?.DisplayName;
                        item = item with { Author = author };
                    }
                    items[item.Slug] = item;
                }
                query = query with { Page = query.Page + 1 };
            }
            while (page.HasNext);
        }
        return [.. items.Values];
    }

    internal async Task<SiteTemplatePart?> GetAsync(string theme, string slug, CancellationToken ct)
    {
        if (NavigationOverlayTemplate.ResolveSlug(slug, theme) != slug)
            return null;
        if (await regions.LoadAsync(theme, slug, ct) is { } model)
        {
            var saved = model.Saved;
            return new(slug, translator[model.Label].Value, DeclaredArea(slug), true, null,
                saved is null ? null : new(saved.Id, saved.Version), saved?.Body ?? model.Default ?? BlockTree.Empty, saved?.UpdatedAt);
        }

        var content = await contents.FindAsync(TemplatePartContent.Type, TemplatePartContent.StorageSlug(theme, slug), ct);
        if (content is not null)
            return Describe(content, theme, null);

        var files = overlays is null ? null : await overlays.ListAsync(theme, ct);
        content = await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug(theme, slug), ct);
        if (content is not null)
            return Describe(content, theme, files);
        return overlays is not null && files?.TryGetValue(slug, out var title) == true && await overlays.ReadAsync(theme, slug, ct) is { } body
            ? new(slug, title, OverlayArea, true, null, null, body) : null;
    }

    internal async Task<TemplatePartWrite> CreateAsync(string theme, string title, string area, BlockTree body, long? author, bool unfiltered, CancellationToken ct)
    {
        if (title.Trim().Length is 0 or > 200 || !ValidArea(area))
            return new(TemplatePartWriteStatus.Invalid);

        var slug = "wp-custom-part-" + Guid.NewGuid().ToString("N");
        return await CreateRecordAsync(theme, slug, title.Trim(), area, body, author, unfiltered, ct);
    }

    internal async Task<TemplatePartWrite> SaveAsync(string theme, SiteTemplatePart part, BlockTree body, bool unfiltered, long? author, CancellationToken ct)
    {
        if (part.Content is { } content)
            return await WriteContentAsync(content.ToDraft() with { Body = body, AllowUnfilteredHtml = unfiltered }, theme, part, ct);
        if (part.Area == OverlayArea)
            return await CreateRecordAsync(theme, part.Slug, part.Title, OverlayArea, body, author, unfiltered, ct);

        return await regionStore.TrySaveAsync(theme, part.Slug, body, part.Version, ct) is { } saved
            ? new(TemplatePartWriteStatus.Saved, part with { Body = saved.Body, Version = new(saved.Id, saved.Version), UpdatedAt = saved.UpdatedAt })
            : new(TemplatePartWriteStatus.Conflict);
    }

    internal async Task<IReadOnlyList<PartRevision>> HistoryAsync(string theme, SiteTemplatePart part, CancellationToken ct)
    {
        if (part.Content is not { } content)
        {
            var history = await regionStore.HistoryAsync(theme, part.Slug, ct);
            return [.. history.Select(item => new PartRevision(item.Version, item.UpdatedAt, new(part.Title, item.Body)))];
        }

        var revisions = await contents.RevisionsAsync(content.Id, cancellationToken: ct);
        var authors = new Dictionary<long, string?>();
        var result = new List<PartRevision>(revisions.Count);
        foreach (var revision in revisions)
        {
            string? name = null;
            if (revision.AuthorId is { } id && !authors.TryGetValue(id, out name))
                authors[id] = name = (await users.GetAsync(id, ct))?.DisplayName;
            result.Add(new(revision.Id, revision.CreatedAt, new(revision.Title, revision.Body), revision.AuthorId, name));
        }
        return result;
    }

    internal async Task<TemplatePartWrite> RestoreAsync(string theme, SiteTemplatePart part, long revisionId, bool unfiltered, long? author, CancellationToken ct)
    {
        if (part.Version is null)
            return new(TemplatePartWriteStatus.Conflict);
        if (part.Content is { } content)
        {
            if (await contents.GetRevisionAsync(revisionId, ct) is not { } revision ||
                revision.ContentId != content.Id || revision.Kind == RevisionKind.Autosave)
            {
                return new(TemplatePartWriteStatus.Missing);
            }
            try
            {
                var result = await contents.RestoreAsync(content.Id, revisionId, content.Version, ct);
                return result.Content is { } restored && Describe(restored, theme, null) is { } updated
                    ? new(TemplatePartWriteStatus.Saved, updated with { FromTheme = part.FromTheme }) : new(TemplatePartWriteStatus.Invalid);
            }
            catch (ContentNotFoundException)
            {
                return new(TemplatePartWriteStatus.Missing);
            }
            catch (ContentConflictException)
            {
                return new(TemplatePartWriteStatus.Conflict);
            }
        }

        var history = await regionStore.HistoryAsync(theme, part.Slug, ct);
        if (history.Count == 0 || part.Version != new VisualEntityVersion(history[0].Id, history[0].Version))
            return new(TemplatePartWriteStatus.Conflict);
        var snapshot = history.FirstOrDefault(item => item.Version == revisionId);
        return snapshot is null ? new(TemplatePartWriteStatus.Missing) :
            await SaveAsync(theme, part, snapshot.Body, unfiltered, author, ct);
    }

    internal Task<TemplatePartWrite> RenameAsync(string theme, SiteTemplatePart part, string title, bool unfiltered, CancellationToken ct) =>
        part is { FromTheme: false, Content: { } content } && title.Trim().Length is > 0 and <= 200
            ? WriteContentAsync(content.ToDraft() with { Title = title.Trim(), AllowUnfilteredHtml = unfiltered }, theme, part, ct)
            : Task.FromResult(new TemplatePartWrite(TemplatePartWriteStatus.Invalid));

    internal Task<TemplatePartWrite> DeleteAsync(SiteTemplatePart part, CancellationToken ct) =>
        part is { FromTheme: false, Content: { } content }
            ? DeleteRecordAsync(content, ct)
            : Task.FromResult(new TemplatePartWrite(TemplatePartWriteStatus.Invalid));

    internal async Task<TemplatePartWrite> ResetAsync(string theme, SiteTemplatePart part, CancellationToken ct)
    {
        if (part is not { FromTheme: true, Version: { } version })
            return new(TemplatePartWriteStatus.Invalid);
        if (part.Content is { } content)
            return await DeleteRecordAsync(content, ct);

        return new(await regionStore.TryDeleteAsync(theme, part.Slug, version, ct)
            ? TemplatePartWriteStatus.Saved : TemplatePartWriteStatus.Conflict);
    }

    private async Task<TemplatePartWrite> DeleteRecordAsync(Content content, CancellationToken ct)
    {
        if (contents is not IVersionedContentDeletion deletion)
            return new(TemplatePartWriteStatus.Invalid);
        try
        {
            return new(await deletion.DeleteVersionAsync(content.Id, content.Version, ct) ? TemplatePartWriteStatus.Saved : TemplatePartWriteStatus.Missing);
        }
        catch (ContentConflictException)
        {
            return new(TemplatePartWriteStatus.Conflict);
        }
    }

    private async Task<TemplatePartWrite> CreateRecordAsync(string theme, string slug, string title, string area, BlockTree body, long? author, bool unfiltered, CancellationToken ct)
    {
        var overlay = area == OverlayArea;
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [overlay ? NavigationOverlayTemplate.ThemeField : TemplatePartContent.ThemeField] = JsonSerializer.SerializeToElement(theme),
            [overlay ? NavigationOverlayTemplate.SlugField : TemplatePartContent.SlugField] = JsonSerializer.SerializeToElement(slug),
        };
        if (!overlay)
            fields.Add(TemplatePartContent.AreaField, JsonSerializer.SerializeToElement(area));
        var draft = new ContentDraft(overlay ? NavigationOverlayTemplate.Type : TemplatePartContent.Type)
        {
            Slug = overlay ? NavigationOverlayTemplate.StorageSlug(theme, slug) : TemplatePartContent.StorageSlug(theme, slug),
            Title = title,
            Status = ContentStatus.Published,
            Body = body,
            Fields = fields,
            AuthorId = author,
            AllowUnfilteredHtml = unfiltered,
        };
        try
        {
            var result = await contents.SaveAsync(draft, ct);
            if (result.Content is { } saved && Describe(saved, theme, null) is { } part)
                return new(TemplatePartWriteStatus.Saved, part);
        }
        catch (ContentConflictException)
        {
            return new(TemplatePartWriteStatus.Conflict);
        }
        catch (ContentException)
        {
            return new(await contents.FindAsync(draft.Type, draft.Slug, ct) is null ? TemplatePartWriteStatus.Invalid : TemplatePartWriteStatus.Conflict);
        }
        return new(await contents.FindAsync(draft.Type, draft.Slug, ct) is null ? TemplatePartWriteStatus.Invalid : TemplatePartWriteStatus.Conflict);
    }

    private async Task<TemplatePartWrite> WriteContentAsync(ContentDraft draft, string theme, SiteTemplatePart part, CancellationToken ct)
    {
        try
        {
            var result = await contents.SaveAsync(draft, ct);
            return result.Content is { } saved && Describe(saved, theme, null) is { } updated
                ? new(TemplatePartWriteStatus.Saved, updated with { FromTheme = part.FromTheme }) : new(TemplatePartWriteStatus.Invalid);
        }
        catch (ContentNotFoundException)
        {
            return new(TemplatePartWriteStatus.Missing);
        }
        catch (ContentConflictException)
        {
            return new(TemplatePartWriteStatus.Conflict);
        }
    }

    private static SiteTemplatePart? Describe(Content content, string theme, IReadOnlyDictionary<string, string>? files)
    {
        if (TemplatePartContent.Identify(content, theme) is { } part)
            return new(part.Slug, content.Title, part.Area, false, null, new(content.Id, content.Version), content.Body, content.UpdatedAt, content);
        if (content is not { Type: NavigationOverlayTemplate.Type, Status: ContentStatus.Published, Password: null or "" } ||
            !content.Fields.TryGetValue(NavigationOverlayTemplate.ThemeField, out var owner) || owner.ValueKind != JsonValueKind.String || owner.GetString() != theme ||
            !content.Fields.TryGetValue(NavigationOverlayTemplate.SlugField, out var field) || field.ValueKind != JsonValueKind.String ||
            NavigationOverlayTemplate.ResolveSlug(field.GetString(), theme) is not { } slug || content.Slug != NavigationOverlayTemplate.StorageSlug(theme, slug))
        {
            return null;
        }
        return new(slug, content.Title, OverlayArea, files?.ContainsKey(slug) == true, null, new(content.Id, content.Version), content.Body, content.UpdatedAt, content);
    }

    private static string DeclaredArea(string slug) => slug.StartsWith("header", StringComparison.Ordinal) || slug.EndsWith("-header", StringComparison.Ordinal) ? "header"
        : slug.StartsWith("footer", StringComparison.Ordinal) ? "footer" : "general";
}
