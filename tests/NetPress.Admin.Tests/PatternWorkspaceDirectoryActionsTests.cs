using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

public sealed partial class PatternWorkspaceTests
{
    /// <summary>覆盖目录内样板与分类的保存、返回地址、选中导出及权限。</summary>
    [Fact]
    public async Task 样板目录操作保留视图与分类关系并保护选中导出()
    {
        const string actionPath = "/admin/_actions/pattern";
        const string directoryPath = "/admin/site-editor/patterns";
        const string selectionPath = "/admin/_actions/pattern-selection";
        const string tokenField = "__RequestVerificationToken";
        const string userPrefix = "#np-pattern-user-";
        const string categoryName = "Directory campaign";
        const string categorySlug = "directory-campaign";
        const string otherCategoryName = "Directory followup";
        const string otherCategorySlug = "directory-followup";
        const string importedTitle = "Directory imported pattern";
        const string renamedTitle = "Directory renamed pattern";
        const string copyTitle = "Directory independent copy";
        const string markup = "<!-- wp:paragraph --><p>Directory pattern content</p><!-- /wp:paragraph -->";
        const string wordPressJson = $$"""
            {"__file":"wp_block","title":"{{importedTitle}}","content":"{{markup}}","syncStatus":""}
            """;
        const string view = "kind=patterns&category=" + categorySlug + "&view=grid&previewWidth=290&titleField=hide&statusField=show";
        var directory = directoryPath + "?" + view;
        var action = actionPath + "?workspace=site-editor&" + view;
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);
        var (token, headers) = Antiforgery(await site.GetAsync(directory, site.Admin, ct));
        var category = await SeedCategoryAsync();

        var created = await SubmitAsync("create", new("title", "Directory draft"), new("categoryChoices", "1"),
            new("categoryName", "  DIRECTORY CAMPAIGN  "), new("categoryName", categoryName), new("categoryName", otherCategoryName));
        var editor = RedirectLocation(created);
        var draftId = long.Parse(editor.Segments[^1], CultureInfo.InvariantCulture);
        Assert.Equal(AdminPaths.ContentEdit(PatternContent.Type, draftId), editor.AbsolutePath);
        var back = QueryHelpers.ParseQuery(editor.Query)["siteEditorBack"].ToString();
        AssertDirectory(new Uri("http://localhost" + back), categorySlug);
        var draft = await ReadContentAsync(draftId);
        var otherCategory = await ReadCategoryAsync(otherCategorySlug);
        Assert.NotNull(otherCategory);
        Assert.Equal(ContentStatus.Draft, draft.Status);
        Assert.Equal([category.Id, otherCategory.Id], draft.Terms[PatternContent.CategoryTaxonomy].Order());

        var imported = await ReadReturnedPatternAsync(await site.MultipartAsync(action,
            [("file", "pattern.json", Encoding.UTF8.GetBytes(wordPressJson), "application/json")],
            [new(tokenField, token), new("operation", "import"), new("fromDirectory", "1")], site.Admin, headers, ct));
        Assert.Equal(importedTitle, imported.Title);
        Assert.Equal([category.Id], imported.Terms[PatternContent.CategoryTaxonomy]);
        var originalName = PatternContent.UserNamespace + "/" + imported.Id.ToString(CultureInfo.InvariantCulture);

        var renamed = await ReadReturnedPatternAsync(await SubmitAsync("rename", new("name", originalName), new("title", renamedTitle),
            new("version", imported.Version.ToString(CultureInfo.InvariantCulture)), new("fromDirectory", "1")));
        Assert.Equal(imported.Id, renamed.Id);
        Assert.Equal(renamedTitle, renamed.Title);
        var copy = await ReadReturnedPatternAsync(await SubmitAsync("duplicate", new("name", originalName), new("title", copyTitle),
            new("sync", PatternContent.Unsynced), new("categoryChoices", "1"), new("categoryName", otherCategoryName), new("fromDirectory", "1")));
        Assert.NotEqual(imported.Id, copy.Id);
        Assert.Equal([otherCategory.Id], copy.Terms[PatternContent.CategoryTaxonomy]);
        Assert.Equal(ContentStatus.Published, renamed.Status);
        Assert.Equal(ContentStatus.Published, copy.Status);

        var archivePath = FormattableString.Invariant($"{selectionPath}?id={renamed.Id}&id={copy.Id}");
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(archivePath, cancellationToken: ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(archivePath, site.Subscriber, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(FormattableString.Invariant($"{archivePath}&id={draft.Id}"), site.Admin, ct)).StatusCode);
        var archive = await site.GetAsync(archivePath, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, archive.StatusCode);
        Assert.Equal("application/zip", archive.Headers.ContentType.ToString());
        Assert.Contains("patterns-export.zip", archive.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);

        var latestCategory = await ReadCategoryAsync(categorySlug);
        Assert.NotNull(latestCategory);
        var version = latestCategory.Version.ToString(CultureInfo.InvariantCulture);
        var (subscriberToken, subscriberHeaders) = Antiforgery(await site.GetAsync("/admin/account", site.Subscriber, ct));
        var forbiddenDelete = await site.FormAsync(action, [new(tokenField, subscriberToken), new("operation", "category-delete"), new("version", version)],
            site.Subscriber, subscriberHeaders, ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenDelete.StatusCode);
        var categoryRenamed = RedirectLocation(await SubmitAsync("category-rename", new("version", version), new("title", "Directory campaign renamed")));
        AssertDirectory(categoryRenamed, categorySlug);
        latestCategory = await ReadCategoryAsync(categorySlug);
        Assert.NotNull(latestCategory);
        Assert.Equal(category.Id, latestCategory.Id);
        Assert.Equal("Directory campaign renamed", latestCategory.Name);
        Assert.Equal([category.Id], (await ReadContentAsync(renamed.Id)).Terms[PatternContent.CategoryTaxonomy]);

        AssertErrorRedirect(await SubmitAsync("category-delete", [new("version", version)]), categoryRenamed.PathAndQuery);
        var deleted = RedirectLocation(await SubmitAsync("category-delete", [new("version", latestCategory.Version.ToString(CultureInfo.InvariantCulture))]));
        AssertDirectory(deleted, null);
        Assert.Null(await ReadCategoryAsync(categorySlug));
        Assert.Empty((await ReadContentAsync(renamed.Id)).Terms.GetValueOrDefault(PatternContent.CategoryTaxonomy) ?? []);
        Assert.Equal([otherCategory.Id], (await ReadContentAsync(copy.Id)).Terms[PatternContent.CategoryTaxonomy]);
        Assert.Equal((renamedTitle, markup, ""), ReadPattern(await ReadSingleExportAsync(renamed.Id)));
        Assert.Equal((copyTitle, markup, PatternContent.Unsynced), ReadPattern(await ReadSingleExportAsync(copy.Id)));

        async Task<Term> SeedCategoryAsync()
        {
            await using var scope = site.Site.CreateScope();
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var saved = await terms.SaveAsync(new TermDraft(PatternContent.CategoryTaxonomy) { Name = categoryName, Slug = categorySlug }, ct);
            Assert.NotNull(saved.Term);
            return saved.Term;
        }

        async Task<Term?> ReadCategoryAsync(string slug)
        {
            await using var scope = site.Site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ITermStore>().FindAsync(PatternContent.CategoryTaxonomy, slug, ct);
        }

        async Task<Content> ReadContentAsync(long id)
        {
            await using var scope = site.Site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, ct);
            Assert.NotNull(saved);
            return saved;
        }

        Task<TestResponse> SubmitAsync(string operation, params KeyValuePair<string, string>[] fields) =>
            site.FormAsync(action, [new(tokenField, token), new("operation", operation), .. fields], site.Admin, headers, ct);

        async Task<Content> ReadReturnedPatternAsync(TestResponse response)
        {
            var destination = RedirectLocation(response);
            AssertDirectory(destination, categorySlug);
            Assert.StartsWith(userPrefix, destination.Fragment, StringComparison.Ordinal);
            return await ReadContentAsync(long.Parse(destination.Fragment.AsSpan(userPrefix.Length), CultureInfo.InvariantCulture));
        }

        Task<TestResponse> ReadSingleExportAsync(long id) =>
            site.GetAsync(FormattableString.Invariant($"{selectionPath}?id={id}"), site.Admin, ct);

        static Uri RedirectLocation(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
            var location = response.Headers.Location.ToString();
            Assert.StartsWith("/", location, StringComparison.Ordinal);
            return new Uri("http://localhost" + location);
        }

        static void AssertDirectory(Uri location, string? category)
        {
            Assert.Equal(directoryPath, location.AbsolutePath);
            var query = QueryHelpers.ParseQuery(location.Query);
            Assert.Equal("patterns", query["kind"].ToString());
            Assert.Equal("grid", query["view"].ToString());
            Assert.Equal("290", query["previewWidth"].ToString());
            Assert.Equal("hide", query["titleField"].ToString());
            Assert.Equal("show", query["statusField"].ToString());
            Assert.Equal(category, query.TryGetValue("category", out var actual) ? actual.ToString() : null);
            Assert.False(query.ContainsKey("name"));
        }
    }
}
