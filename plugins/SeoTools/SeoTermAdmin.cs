using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>给标准术语表单和列表提供 SEO 预览及评分。</summary>
internal static class SeoTermAdmin
{
    public static void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(TermHooks.AdminCreateFields, static (fields, taxonomy) =>
            taxonomy is { IsPublic: true, Archive: not null }
                ? [.. fields.Where(static field => !SeoFields.All.Contains(field.Name, StringComparer.Ordinal))]
                : fields, id: "term-create-fields");
        shell.Hooks.FilterAsync(TermHooks.AdminPanels, PanelsAsync, id: "term-seo-panel");
        shell.Hooks.FilterAsync(TermHooks.AdminColumns, ColumnsAsync, id: "term-seo-columns");
    }

    private static async ValueTask<IReadOnlyList<TermAdminPanel>> PanelsAsync(IReadOnlyList<TermAdminPanel> panels,
        Term term, HookContext context)
    {
        var services = context.Services;
        var taxonomy = services.GetRequiredService<ITaxonomyRegistry>().Find(term.Taxonomy);
        var settings = await services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        if (!HasControls(taxonomy, settings))
            return panels;

        var site = services.GetRequiredService<ISiteInfo>().Current;
        var metadata = services.GetRequiredService<SeoMetadata>();
        var visible = (await services.GetRequiredService<ISiteOptions>().ReadingAsync(context.CancellationToken)).SearchEngineVisible;
        var features = await services.GetRequiredService<SeoAccounts>().VisibleFeaturesAsync(
            settings.Features, services.GetRequiredService<ICurrentUser>(), context.CancellationToken);
        var url = $"/api/{SeoToolsPlugin.Id}/v1/terms/{Uri.EscapeDataString(term.Taxonomy)}/{term.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/assessment";
        var data = JsonSerializer.SerializeToElement(new SeoTermEditorData
        {
            AssessmentUrl = url,
            Features = features,
            Locale = site.Locale,
            SiteName = SeoText.Plain(settings.SiteName) ?? site.Name,
            Initial = Evaluate(term, settings, site, metadata, visible),
        }, SeoJson.Default.SeoTermEditorData);
        return [.. panels, new TermAdminPanel(SeoToolsPlugin.Id, "metadata", "Search engine optimization", SeoFields.All)
        {
            Module = "admin/term.js", Style = "admin/term.css", Data = data,
        }];
    }

    private static async ValueTask<IReadOnlyList<TermAdminColumn>> ColumnsAsync(IReadOnlyList<TermAdminColumn> columns,
        TermAdminList list, HookContext context)
    {
        var services = context.Services;
        var settings = await services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        if (!HasControls(list.Taxonomy, settings) || (!settings.Features.SeoAnalysis && !settings.Features.Readability))
            return columns;

        var site = services.GetRequiredService<ISiteInfo>().Current;
        var metadata = services.GetRequiredService<SeoMetadata>();
        var visible = (await services.GetRequiredService<ISiteOptions>().ReadingAsync(context.CancellationToken)).SearchEngineVisible;
        var localizer = services.GetRequiredService<IStringLocalizerFactory>().Create(SeoToolsPlugin.Id, "");
        var seo = new Dictionary<long, string>();
        var readability = new Dictionary<long, string>();
        foreach (var term in list.Terms)
        {
            var result = Evaluate(term, settings, site, metadata, visible);
            seo.Add(term.Id, result.Indexable ? ScoreText(result.Assessment.SeoScore, localizer) : localizer["Not indexed"].Value);
            readability.Add(term.Id, ScoreText(result.Assessment.ReadabilityScore, localizer));
        }

        List<TermAdminColumn> resultColumns = [.. columns];
        if (settings.Features.SeoAnalysis)
            resultColumns.Add(new TermAdminColumn(SeoToolsPlugin.Id, "seo-score", "SEO score", seo));
        if (settings.Features.Readability)
            resultColumns.Add(new TermAdminColumn(SeoToolsPlugin.Id, "seo-readability", "Readability score", readability));
        return resultColumns;
    }

    public static async Task<IResult> PreviewAsync(string taxonomy, long id, HttpContext http, ITaxonomyRegistry taxonomies,
        ITermStore terms, ICapabilityChecker checker, SeoStore store, ISiteInfo site, SeoMetadata metadata,
        ISiteOptions options, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return CapabilityEndpointExtensions.Unauthenticated();
        var definition = taxonomies.Find(taxonomy);
        if (definition is not { ShowInAdmin: true, IsPublic: true, Archive: not null } || definition.Field(SeoFields.Title) is null || id <= 0)
            return Results.NotFound();
        var capability = Capabilities.Terms(definition.Name, Capabilities.Manage);
        if (!await checker.HasAsync(http.User, capability, cancellationToken))
            return CapabilityEndpointExtensions.Forbidden([capability]);

        var settings = await store.GetAsync(cancellationToken);
        if (!HasControls(definition, settings) || await terms.GetAsync(id, cancellationToken) is not { } term || term.Taxonomy != definition.Name)
            return Results.NotFound();

        var draft = await SeoApi.ReadAsync(http, SeoJson.Default.SeoTermAssessmentInput, 32 * 1024);
        if (draft.Name is not { Length: <= 200 } || draft.Slug is not { Length: <= 200 } || draft.Description is not { Length: <= 1000 } ||
            draft.SeoTitle is not { Length: <= 300 } || draft.SeoDescription is not { Length: <= 1000 } || draft.Keyphrase is not { Length: <= 120 } ||
            draft.Index is not (null or "" or "inherit" or "index" or "noindex"))
        {
            throw new InvalidDataException("The analysis draft is invalid.");
        }

        var fields = new Dictionary<string, JsonElement>(term.Fields, StringComparer.Ordinal)
        {
            [SeoFields.Title] = Text(draft.SeoTitle),
            [SeoFields.Description] = Text(draft.SeoDescription),
            [SeoFields.Keyphrase] = Text(draft.Keyphrase),
        };
        if (draft.Index is not null && (!settings.RestrictAdvanced || await checker.HasAsync(http.User, SeoToolsPlugin.Advanced, cancellationToken)))
            fields[SeoFields.Index] = Text(draft.Index);
        var slug = draft.Slug.Trim();
        var working = term with
        {
            Name = draft.Name.Trim(),
            Slug = Slugs.IsValid(slug) ? slug : term.Slug,
            Description = draft.Description.Trim(),
            Fields = fields,
        };
        var visible = (await options.ReadingAsync(cancellationToken)).SearchEngineVisible;
        return Results.Json(Evaluate(working, settings, site.Current, metadata, visible), SeoJson.Default.SeoTermAssessment);
    }

    private static bool HasControls(TaxonomyDefinition? taxonomy, SeoSettings settings) =>
        taxonomy is { ShowInAdmin: true, IsPublic: true, Archive: not null } && taxonomy.Field(SeoFields.Title) is not null && settings.ForTaxonomy(taxonomy.Name).Controls;

    private static SeoTermAssessment Evaluate(Term term, SeoSettings settings, SiteInfo site, SeoMetadata metadata, bool visible)
    {
        var (title, description, url) = metadata.TermSearch(term, settings, site);
        return new SeoTermAssessment
        {
            Title = title,
            Description = description,
            Url = url,
            Indexable = url is not null && visible && SeoFields.Indexable(term.Fields, settings.ForTaxonomy(term.Taxonomy)),
            Assessment = SeoAssessmentRules.AnalyzeTerm(term, title, description, settings.Features, site.Locale),
        };
    }

    private static JsonElement Text(string text) => JsonSerializer.SerializeToElement(text.Trim(), SeoJson.Default.String);

    private static string ScoreText(int value, IStringLocalizer localizer)
    {
        var label = localizer[SeoToolsPlugin.LevelLabel(SeoAssessment.Level(value))].Value;
        return value == 0 ? label : localizer["{0} ({1})", label, value].Value;
    }
}
