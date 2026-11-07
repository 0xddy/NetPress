using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Themes;

namespace NetPress.Admin.Services;

internal sealed record WorkspaceTemplate(ThemeFile File, string Name, string Title, string? SampleKind);

internal sealed class TemplateWorkspaceService(
    IThemeCatalog themes,
    IThemeFileCatalog files,
    IContentStore content,
    IPermalinkRouter router,
    IStringLocalizer translator,
    ISiteOptions? options = null)
{
    private const string Prefix = "templates/";

    internal static string PreviewUrl(string path) => Endpoints.TemplateWorkspacePreviewPipeline.Path + QueryString.Create("path", path);

    public async Task<IReadOnlyList<WorkspaceTemplate>?> ListAsync(string theme, CancellationToken ct)
    {
        if (themes.Find(theme) is not { } manifest)
            return null;

        var available = await files.ListAsync(theme, ct);
        return [.. available.Where(IsPageTemplate).Select(file => Describe(file, manifest))
            .OrderBy(static entry => entry.File.Layer).ThenBy(static entry => entry.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<(PathString Path, QueryString Query, Content? Content)?> SampleAsync(WorkspaceTemplate template, CancellationToken ct)
    {
        var kind = template.SampleKind;
        if (kind is null)
            return null;
        if (kind == "index")
            return (router.FrontPage(), QueryString.Empty, null);
        if (kind == "home")
        {
            var reading = options is null ? null : await options.ReadingAsync(ct);
            if (reading?.FrontPage == FrontPageMode.Page)
            {
                var postsPage = reading.PostsPageId is { } id ? await content.GetAsync(id, ct) : null;
                var archive = postsPage is { IsPublished: true, IsProtected: false } ? router.PermalinkFor(postsPage) : router.ArchiveFor("post");
                if (archive is not null)
                    return (PathString.FromUriComponent(archive), QueryString.Empty, null);
            }
            return (router.FrontPage(), QueryString.Empty, null);
        }
        if (kind == "archive" && router.ArchiveFor("post") is { } archivePath)
            return (PathString.FromUriComponent(archivePath), QueryString.Empty, null);
        if (kind == "404")
            return ("/.np-template-preview-missing", QueryString.Empty, null);

        var examples = await content.QueryAsync(new ContentQuery
        {
            Types = [kind is "search" or "archive" ? "post" : kind],
            Statuses = [ContentStatus.Published],
            PageSize = 20,
        }, ct);
        var candidates = examples.Items.Where(static item => !item.IsProtected).OrderByDescending(item => item.Template == template.Name);
        if (kind == "archive")
        {
            return candidates.FirstOrDefault()?.PublishedAt is { } published
                ? (PathString.FromUriComponent(router.DateArchiveFor(new DateArchive(published.Year))), QueryString.Empty, null)
                : null;
        }
        if (kind == "search")
        {
            var title = candidates.FirstOrDefault()?.Title;
            var term = title?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return ("/search", term is null ? QueryString.Empty : QueryString.Create("q", term), null);
        }
        foreach (var sample in candidates)
        {
            if (router.PermalinkFor(sample) is { } url)
                return (PathString.FromUriComponent(url), QueryString.Empty, sample);
        }
        return null;
    }

    private static bool IsPageTemplate(ThemeFile file) =>
        file.Path.StartsWith(Prefix, StringComparison.Ordinal) && !file.Path.AsSpan(Prefix.Length).Contains('/') &&
        (file.Path.EndsWith(".liquid", StringComparison.Ordinal) || file.Path.EndsWith(".json", StringComparison.Ordinal));

    private WorkspaceTemplate Describe(ThemeFile file, ThemeManifest manifest)
    {
        var name = Path.GetFileNameWithoutExtension(file.Path);
        var declared = manifest.Templates?.Custom.FirstOrDefault(template => template.Name == name);
        var (label, kind) = name switch
        {
            "home" => (I18n.Mark("TemplateWorkspace.BlogHome"), "home"),
            "front-page" => (I18n.Mark("ThemeDesign.Home"), "index"),
            "index" => (I18n.Mark("TemplateWorkspace.Index"), "index"),
            "archive" or "archive-post" => (I18n.Mark("TemplateWorkspace.Archives"), "archive"),
            "search" => (I18n.Mark("TemplateWorkspace.SearchResults"), "search"),
            "404" => (I18n.Mark("TemplateWorkspace.NotFound"), "404"),
            "single" or "single-post" => (I18n.Mark("TemplateWorkspace.SinglePosts"), "post"),
            "page" or "single-page" => (I18n.Mark("ContentList.Pages"), "page"),
            _ => (null, declared is null ? null : declared.For.FirstOrDefault(static type => type == "page") ?? (declared.For.Count > 0 ? declared.For[0] : "page")),
        };
        var title = declared?.Title is { Length: > 0 } custom ? translator[custom].Value : label is null ? name : translator[label].Value;
        return new WorkspaceTemplate(file, name, title, kind);
    }
}
