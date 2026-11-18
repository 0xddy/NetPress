using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>通过 SDK 接入后台、内容编辑、站点元数据与公开索引。</summary>
public sealed class SeoToolsPlugin : Plugin
{
    internal const string Id = "netpress.seo-tools";
    internal const string Manage = "seo-tools:manage";
    internal const string Bulk = "seo-tools:bulk";
    internal const string Advanced = "seo-tools:advanced";
    internal const string AdminPath = "/admin/seo";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<SeoStore>();
        services.AddScoped<SeoMetadata>();
        services.AddScoped<SeoBreadcrumbs>();
        services.AddScoped<SeoTransfer>();
        services.AddScoped<SeoContentAdmin>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(Manage, "Manage site SEO", CoreRoles.Administrator);
        shell.Capabilities.Add(Bulk, "Edit SEO in bulk", CoreRoles.Administrator, CoreRoles.Editor);
        shell.Capabilities.Add(Advanced, "Edit advanced SEO metadata", CoreRoles.Administrator, CoreRoles.Editor);

        RegisterPages(shell);
        foreach (var type in shell.ContentTypes.All.Where(IsManagedType).ToArray())
            shell.ContentTypes.Modify(type.Name, static builder => builder.Fields(SeoFields.Declare));
        foreach (var taxonomy in shell.Taxonomies.All.Where(static taxonomy => taxonomy.IsPublic && taxonomy.Archive is not null).ToArray())
            shell.Taxonomies.Modify(taxonomy.Name, static builder => builder.Fields(SeoFields.Declare));

        shell.Hooks.FilterAsync(ContentEditorHooks.Panels, EditorPanelAsync, id: "document");
        shell.Hooks.On(ContentHooks.Saving, ValidateContentAsync, id: "validate-fields");
        shell.Hooks.On(TermHooks.Saving, ValidateTermAsync, id: "validate-term-fields");
        shell.Hooks.Takeover(RenderHooks.Metadata, static async (args, context) => Takeover.Handled(
            await context.Services.GetRequiredService<SeoMetadata>().ForPageAsync(args, context.CancellationToken)), id: "metadata");
        shell.Hooks.Takeover(RequestHooks.Intercept, SeoDiscovery.HandleAsync, priority: 2, id: "discovery");
        shell.Hooks.Takeover(RequestHooks.Intercept, ArchiveRedirectAsync, priority: 3, id: "archive-redirect");
        shell.Hooks.FilterAsync(RequestHooks.AttachmentPages, static async (_, _, context) =>
            (await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken)).MediaPages, id: "attachment-pages");
        shell.Hooks.FilterAsync(FeedHooks.Entry, SeoFeed.ApplyAsync, id: "feed-content");
        shell.Liquid.Tag("seo_breadcrumbs", SeoBreadcrumbs.TagAsync);
        SeoStructuredBlocks.Configure(shell);
        shell.Api.Map("v1", SeoApi.Map);
    }

    /// <inheritdoc />
    public override async Task OnActivatedAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsFirstActivation)
        {
            _ = await context.Services.GetRequiredService<IRoleDirectory>()
                .GrantAsync(CoreRoles.Editor, [Bulk, Advanced], context.CancellationToken);
        }
    }

    internal static bool IsManagedType(ContentTypeDefinition type) => type.IsPublic && type.Permalink is not null && type.ShowInAdmin && type.Name != "attachment";

    private static void RegisterPages(IShellBuilder shell)
    {
        var pages = new[]
        {
            ("", "Site SEO", Manage), ("/tasks", "SEO tasks", Manage), ("/alerts", "SEO alerts", Manage),
            ("/setup", "First-time SEO configuration", Manage), ("/settings", "SEO settings", Manage),
            ("/tools", "SEO tools", Manage), ("/bulk", "Bulk SEO editor", Bulk),
            ("/transfer", "SEO import and export", Manage), ("/robots", "robots.txt editor", Manage),
        };
        foreach (var (path, title, capability) in pages)
        {
            shell.Admin.Pages.Module(new AdminModulePage
            {
                Url = AdminPath + path,
                Title = title,
                Capabilities = [capability],
                Module = "admin/seo.js",
                Style = "admin/seo.css",
                IsPluginSettings = path == "/settings",
            });
        }

        shell.Admin.Menu.Remove(AdminMenuIds.SettingsPage("netpress.seo"));
        shell.Admin.Menu.Add(Id, "Site SEO", null, icon: "search", order: 85, capability: [Manage, Bulk]);
        shell.Admin.Menu.AddChild(Id, Id + ":overview", "SEO overview", AdminPath, order: 5, capability: Manage);
        foreach (var (path, title, capability) in pages.Where(static page => page.Item1 is "/settings" or "/tools" or "/bulk" or "/setup"))
        {
            shell.Admin.Menu.AddChild(Id, Id + ":" + path[1..], title, AdminPath + path, order: path == "/settings" ? 10 : 30, capability: capability);
        }
    }

    private static async ValueTask<IReadOnlyList<ContentEditorPanel>> EditorPanelAsync(IReadOnlyList<ContentEditorPanel> panels, ContentTypeDefinition type, HookContext context)
    {
        if (type.Field(SeoFields.Title) is null)
            return panels;
        var settings = await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        var rule = settings.ForType(type.Name);
        if (!rule.Controls)
            return [.. panels, new ContentEditorPanel(Id, "metadata", "Search engine optimization", "", []) { HiddenFields = SeoFields.All }];

        var site = context.Services.GetRequiredService<ISiteInfo>().Current;
        var reading = await context.Services.GetRequiredService<ISiteOptions>().ReadingAsync(context.CancellationToken);
        var allowAdvanced = await CanEditAdvancedAsync(context, settings);
        var data = JsonSerializer.SerializeToElement(new SeoEditorData
        {
            Features = settings.Features,
            Rule = rule,
            SiteName = SeoText.Plain(settings.SiteName) ?? site.Name,
            SiteDescription = site.Description ?? "",
            Separator = settings.Separator,
            DefaultImage = settings.DefaultImage,
            AllowAdvanced = allowAdvanced,
            SiteIndexable = reading.SearchEngineVisible,
        }, SeoJson.Default.SeoEditorData);
        return [.. panels, new ContentEditorPanel(Id, "metadata", "Search engine optimization", "editor/seo.js",
            allowAdvanced ? SeoFields.All : [.. SeoFields.All.Except(SeoFields.Advanced, StringComparer.Ordinal)])
        {
            Style = "editor/seo.css", Data = data, HiddenFields = allowAdvanced ? [] : SeoFields.Advanced,
        }];
    }

    private static ValueTask ValidateContentAsync(ContentSaving change, HookContext context) =>
        ValidateFieldsAsync(change.Draft.Fields, change.Before?.Fields, change, context);

    private static ValueTask ValidateTermAsync(TermSaving change, HookContext context) =>
        ValidateFieldsAsync(change.Draft.Fields, change.Before?.Fields, change, context);

    private static async ValueTask ValidateFieldsAsync(IReadOnlyDictionary<string, JsonElement> fields, IReadOnlyDictionary<string, JsonElement>? before,
        VetoableArgs result, HookContext context)
    {
        if (!SeoFields.All.Any(fields.ContainsKey) && (before is null || !SeoFields.All.Any(before.ContainsKey)))
            return;

        var services = context.Services;
        var settings = await services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        if (SeoFields.Advanced.Any(name => Changed(fields, before, name)) && !await CanEditAdvancedAsync(context, settings))
        {
            result.Veto("You do not have permission to edit advanced SEO metadata.");
            return;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current;
        foreach (var key in new[] { SeoFields.Canonical, SeoFields.OpenGraphImage, SeoFields.TwitterImage })
        {
            if (Changed(fields, before, key) && fields.GetText(key) is { Length: > 0 } url && SeoText.Url(site, url) is null)
                result.Veto("Enter a valid HTTP, HTTPS or site-relative URL in the SEO panel.");
        }
    }

    private static bool Changed(IReadOnlyDictionary<string, JsonElement> fields, IReadOnlyDictionary<string, JsonElement>? before, string name)
    {
        var next = fields.TryGetValue(name, out var value) ? value.GetRawText() : null;
        var previous = before?.TryGetValue(name, out var prior) == true ? prior.GetRawText() : null;
        return !string.Equals(next, previous, StringComparison.Ordinal);
    }

    private static async ValueTask<bool> CanEditAdvancedAsync(HookContext context, SeoSettings settings)
    {
        var principal = context.Services.GetRequiredService<ICurrentUser>().Principal;
        return !settings.RestrictAdvanced || await context.Services.GetRequiredService<ICapabilityChecker>().HasAsync(principal, Advanced, context.CancellationToken);
    }

    private static async ValueTask<Takeover<IResult>> ArchiveRedirectAsync(RequestResolved resolved, HookContext context)
    {
        var request = resolved.Request;
        if (!request.IsAuthorArchive && !request.IsDateArchive)
            return Takeover.Unhandled<IResult>();
        var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request;
        if (http is null || (!HttpMethods.IsGet(http.Method) && !HttpMethods.IsHead(http.Method)))
            return Takeover.Unhandled<IResult>();

        var settings = await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        if ((request.IsAuthorArchive && !settings.AuthorArchive) || (request.IsDateArchive && !settings.DateArchive))
            return Takeover.Handled(Results.Redirect(context.Services.GetRequiredService<IPermalinkRouter>().FrontPage(), permanent: true));
        return Takeover.Unhandled<IResult>();
    }
}
