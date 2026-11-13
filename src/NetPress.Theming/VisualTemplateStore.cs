using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Theming.Liquid;
using NetPress.Users;

namespace NetPress.Theming;

internal sealed class VisualTemplateStore(
    ThemeRuntime runtime, IVisualTemplateSource source, TemplateOverrideStore overrides, IServiceProvider services,
    ICapabilityChecker capabilities, ICurrentUser currentUser) : IVisualTemplateStore
{
    public Task<VisualTemplateSnapshot?> OpenFrontPageAsync(CancellationToken cancellationToken = default) =>
        runtime.Resolver.Resolve(TemplateResolver.FrontPageCandidates) is { } path
            ? OpenAsync(path, cancellationToken) : Task.FromResult<VisualTemplateSnapshot?>(null);

    public Task<VisualTemplateSnapshot?> OpenPostsPageAsync(CancellationToken cancellationToken = default) =>
        runtime.Resolver.Resolve(TemplateResolver.PostsPageCandidates) is { } path
            ? OpenAsync(path, cancellationToken) : Task.FromResult<VisualTemplateSnapshot?>(null);

    public async Task<VisualTemplateSnapshot?> OpenForContentAsync(Content content, bool staticFrontPage, CancellationToken cancellationToken = default)
    {
        var privacyPolicy = content.Type == "page" && services.GetService<ISiteOptions>() is { } options &&
            (await options.PrivacyAsync(cancellationToken)).PolicyPageId == content.Id;
        return runtime.Resolver.Resolve(TemplateResolver.ContentCandidates(content, staticFrontPage, privacyPolicy: privacyPolicy,
            assignedPageTemplates: runtime.Resolver.AssignedPageTemplates)) is { } path
            ? await OpenAsync(path, cancellationToken) : null;
    }

    public async Task<VisualTemplateSnapshot?> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        if (runtime.Theme?.Id is not { } theme || !VisualTemplateSource.IsTopLevelTemplate(path))
            return null;
        var target = BlockPath(path);
        if (await overrides.GetAsync(theme, target, cancellationToken) is { } saved)
            return new(target, VisualTemplateFormat.Read(saved.Content), new(saved.Id, saved.Version));

        var effective = runtime.Resolver.Resolve([Path.GetFileNameWithoutExtension(path)]);
        if (effective is null || await source.ReadAsync(effective, cancellationToken) is not { } document)
            return null;
        return new(target, document, null);
    }

    public async Task<TemplateSaveResult?> SaveAsync(string path, VisualTemplateDocument document, VisualEntityVersion? expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (runtime.Theme?.Id is not { } theme || !TemplateOverrideStore.IsVisualPath(path) ||
            document.Frame is not null && (document.Frame != VisualTemplateFormat.TwentyTwentyFiveFrame || document.Frame != theme) ||
            document.Title is { Length: > 200 } || document.Description is { Length: > 1000 } || document.ContentTypes.Count > 2 ||
            document.ContentTypes.Any(static type => type is not ("post" or "page")) ||
            document.ContentTypes.Count > 0 && string.IsNullOrWhiteSpace(document.Title))
        {
            return TemplateSaveResult.Rejected(["Invalid visual template."]);
        }

        if (services.GetService<IBlockSanitizer>() is not { } sanitizer)
            return TemplateSaveResult.Rejected(["The block editor is unavailable."]);
        var unfiltered = await capabilities.HasAsync(currentUser.Principal, Capabilities.HtmlUnfiltered, cancellationToken);
        var author = expected is null ? currentUser.Principal.GetUserId()
            : await overrides.GetAsync(theme, path, cancellationToken) is { } saved ? VisualTemplateFormat.ReadAuthorId(saved.Content) : null;
        var clean = document with
        {
            Body = sanitizer.Sanitize(document.Body, new SanitizeContext(unfiltered) { AllowCustomCss = true }),
            Title = document.Title?.Trim(),
            Description = string.IsNullOrWhiteSpace(document.Description) ? null : document.Description.Trim(),
            AuthorId = author,
            ContentTypes = [.. document.ContentTypes.Distinct(StringComparer.Ordinal)],
        };
        var payload = VisualTemplateFormat.Write(clean);
        if (payload.Length > 2 * 1024 * 1024)
            return TemplateSaveResult.Rejected(["The visual template is too large."]);
        return await overrides.SaveVisualAsync(theme, path, payload, expected, cancellationToken);
    }

    public async Task<IReadOnlyList<VisualTemplateRevision>> HistoryAsync(string path, CancellationToken cancellationToken = default)
    {
        if (runtime.Theme?.Id is not { } theme || !TemplateOverrideStore.IsVisualPath(path) ||
            await overrides.GetAsync(theme, path, cancellationToken) is not { } current)
        {
            return [];
        }
        var prior = await overrides.ReadHistoryAsync(current.Id, cancellationToken);
        return [new(current.Version, current.UpdatedAt, VisualTemplateFormat.Read(current.Content)),
            .. prior.Where(revision => revision.Version < current.Version)
                .Select(static revision => new VisualTemplateRevision(revision.Version, revision.SavedAt, VisualTemplateFormat.Read(revision.Source)))];
    }

    public async Task<TemplateSaveResult?> RestoreAsync(string path, int revision, VisualEntityVersion expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (runtime.Theme?.Id is not { } theme || !TemplateOverrideStore.IsVisualPath(path) ||
            await overrides.GetAsync(theme, path, cancellationToken) is not { } current ||
            expected != new VisualEntityVersion(current.Id, current.Version))
        {
            return null;
        }
        if (revision == current.Version)
            return TemplateSaveResult.Saved(current);
        var history = await overrides.ReadHistoryAsync(current.Id, cancellationToken);
        return history.FirstOrDefault(item => item.Version == revision) is { } entry
            ? await SaveAsync(path, VisualTemplateFormat.Read(entry.Source), expected, cancellationToken) : null;
    }

    public Task<bool> ResetAsync(string path, VisualEntityVersion expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return runtime.Theme?.Id is { } theme && TemplateOverrideStore.IsVisualPath(path)
            ? overrides.DeleteCoreAsync(theme, path, expected, cancellationToken) : Task.FromResult(false);
    }

    private static string BlockPath(string path) => Path.ChangeExtension(path, ".json");
}
