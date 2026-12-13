using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Documents;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Users;
using NuGet.Versioning;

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
        services.AddScoped<SeoAssessmentStore>();
        services.AddScoped<SeoAccounts>();
        services.AddPluginDbContext<SeoLinkDbContext>(context);
        services.AddScoped<SeoLinkTargets>();
        services.AddScoped<SeoLinkGraph>();
        services.AddScoped<SeoLinkCommit>();
        services.AddScoped<IContentCommitParticipant>(static provider => provider.GetRequiredService<SeoLinkCommit>());
        services.AddDocumentStore(context, SeoJson.Default.SeoAssessment, SeoAssessmentStore.Indexes);
        services.AddDocumentStore(context, SeoJson.Default.SeoAssessmentDependency, SeoAssessmentStore.DependencyIndexes);
        services.AddDocumentStore(context, SeoJson.Default.SeoAccountDocument);
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(Manage, "Manage site SEO", CoreRoles.Administrator);
        shell.Capabilities.Add(Bulk, "Edit SEO in bulk", CoreRoles.Administrator, CoreRoles.Editor);
        shell.Capabilities.Add(Advanced, "Edit advanced SEO metadata", CoreRoles.Administrator, CoreRoles.Editor);

        RegisterPages(shell);

        shell.Hooks.FilterAsync(ContentEditorHooks.Panels, EditorPanelAsync, id: "document");
        shell.Hooks.FilterAsync(WxrHooks.ContentFields, SeoTransfer.ImportSiteFieldsAsync, id: "wxr-private-fields");
        shell.Hooks.FilterAsync(ContentHooks.Normalize, SeoPrimaryTerms.NormalizeAsync, id: "primary-terms");
        shell.Hooks.Filter(PermalinkHooks.PrimaryTerm.For("category"), static (current, content) =>
            SeoPrimaryTerms.Choose(content, "category", current), id: "primary-permalink-term");
        shell.Hooks.On(ContentHooks.Saving, ValidateContentAsync, id: "validate-fields");
        shell.Hooks.On(ContentHooks.Saved, ScoreSavedAsync, id: "score-saved");
        shell.Hooks.On(ContentHooks.Deleted, RemoveScoreAsync, id: "score-deleted");
        shell.Hooks.On(ContentHooks.Saved, static (change, context) =>
            context.Services.GetRequiredService<SeoLinkCommit>().RefreshAsync(change.Content.Ref, context.CancellationToken), id: "text-links-saved");
        shell.Hooks.On(ContentHooks.Deleted, static (content, context) =>
            context.Services.GetRequiredService<SeoLinkCommit>().RefreshAsync(content, context.CancellationToken), id: "text-links-deleted");
        shell.Hooks.On(SettingsHooks.Changed.For(ReadingSettings.Key), QueueLinkRebuildAsync, id: "text-links-reading");
        shell.Hooks.On(SettingsHooks.Changed.For("netpress.permalinks"), QueueLinkRebuildAsync, id: "text-links-permalinks");
        shell.Hooks.On(SettingsHooks.Changed.For(Id), static async (change, context) =>
        {
            if (!LinkCounterEnabled(change.Before) && LinkCounterEnabled(change.After))
                _ = await SeoLinkBackfill.QueueAsync(context.Services, context.CancellationToken);
        }, id: "text-links-enabled");
        shell.Hooks.On(TermHooks.Saved, static async (change, context) =>
        {
            if (change.Before is { } before && (before.Slug != change.Term.Slug || before.ParentId != change.Term.ParentId))
                _ = await SeoLinkBackfill.QueueAsync(context.Services, context.CancellationToken);
        }, id: "text-links-term-address");
        shell.Hooks.On(UserHooks.Deleted, static (change, context) =>
            context.Services.GetRequiredService<SeoAccounts>().DeleteAsync(change.User.Id, context.CancellationToken), id: "remove-account-seo");
        shell.Hooks.On(MediaHooks.Uploaded, static (change, context) => ScoreMediaAsync(change.Item, null, context), id: "score-media-uploaded");
        shell.Hooks.On(MediaHooks.Updated, static (change, context) => ScoreMediaAsync(change.After, change.Before.AttachedTo, context), id: "score-media-updated");
        shell.Hooks.On(MediaHooks.Edited, static (item, context) => ScoreMediaAsync(item, null, context), id: "score-media-edited");
        shell.Hooks.On(MediaHooks.Deleted, static (item, context) => ScoreMediaAsync(item, null, context), id: "score-media-deleted");
        shell.Hooks.On(BlockBindingHooks.Changed, static (change, context) =>
            InvalidateScoresAsync([BlockBindingHooks.TagFor(change.Source, change.Dependency)], context), id: "score-binding-changed");
        shell.Hooks.On(TermHooks.Saving, ValidateTermAsync, id: "validate-term-fields");
        shell.Hooks.On(TermHooks.Saved, static (_, context) => InvalidateScoresAsync([CacheTags.Terms], context, immediate: false), id: "score-term-saved");
        shell.Hooks.On(TermHooks.Deleted, static (_, context) => InvalidateScoresAsync([CacheTags.Terms], context, immediate: false), id: "score-term-deleted");
        shell.Hooks.On(SettingsHooks.Changed.For(ReadingSettings.Key), ScoreReadingSettingsAsync, id: "score-reading-settings");
        shell.Hooks.On(UserHooks.Saved, static (_, context) => InvalidateDiscoveryCache(context), id: "discovery-user-saved");
        shell.Hooks.On(UserHooks.Deleted, static (_, context) => InvalidateDiscoveryCache(context), id: "discovery-user-deleted");
        shell.Hooks.On(SettingsHooks.Changed, static (_, context) => InvalidateDiscoveryCache(context), id: "discovery-settings-changed");
        shell.Hooks.FilterAsync(TermHooks.AdminFields, SelectTermFieldsAsync, id: "term-form");
        SeoTermAdmin.Configure(shell);
        shell.Hooks.Takeover(RenderHooks.Metadata, static async (args, context) => Takeover.Handled(
            await context.Services.GetRequiredService<SeoMetadata>().ForPageAsync(args, context.CancellationToken)), id: "metadata");
        shell.Hooks.Takeover(RequestHooks.Intercept, SeoDiscovery.HandleAsync, priority: 2, id: "discovery");
        shell.Hooks.Takeover(RequestHooks.Intercept, ArchiveRedirectAsync, priority: 3, id: "archive-redirect");
        shell.Hooks.FilterAsync(RequestHooks.AttachmentPages, static async (_, _, context) =>
            (await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken)).MediaPages, id: "attachment-pages");
        shell.Hooks.FilterAsync(FeedHooks.Entry, SeoFeed.ApplyAsync, id: "feed-content");
        shell.Hooks.FilterAsync(FeedHooks.Discovery, static async (advertise, route, context) =>
            advertise && SeoDiscovery.FeedAvailable(route, await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken)), id: "feed-links");
        shell.Hooks.FilterAsync(FeedHooks.Available, static async (available, route, context) =>
            available && SeoDiscovery.FeedAvailable(route, await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken)), id: "feed-available");
        shell.Liquid.Tag("seo_breadcrumbs", SeoBreadcrumbs.TagAsync);
        shell.Jobs.AddRecurring<SeoAssessmentBackfill>(SeoAssessmentBackfill.JobType, "*/5 * * * *");
        shell.Jobs.Add<SeoLinkCommit, long>(SeoLinkCommit.JobType);
        shell.Jobs.Add<SeoLinkBackfill, bool>(SeoLinkBackfill.JobType);
        SeoStructuredBlocks.Configure(shell);
        shell.Api.Map("v1", SeoApi.Map);
    }

    /// <inheritdoc />
    public override void ExtendContentModel(IContentModelExtensionBuilder model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var taxonomies = model.Taxonomies;
        foreach (var type in model.ContentTypes.Where(IsManagedType))
        {
            var primaryFields = SeoPrimaryTerms.CandidatesFor(type, taxonomies);
            model.AddContentFields(type.Name, fields =>
            {
                SeoFields.Declare(fields);
                foreach (var (taxonomy, name) in primaryFields)
                    fields.Add(SeoPrimaryTerms.CreateField(taxonomy.Name, name));
            });
            model.ConfigureAdminList(type.Name, RegisterList);
        }

        foreach (var taxonomy in taxonomies.Where(static taxonomy => taxonomy.IsPublic && taxonomy.Archive is not null))
            model.AddTaxonomyFields(taxonomy.Name, SeoFields.Declare);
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
        _ = await SeoAssessmentBackfill.QueueAsync(context);
        _ = await SeoLinkBackfill.QueueAsync(context.Services, context.CancellationToken);
    }

    /// <inheritdoc />
    public override async Task OnUpgradedAsync(PluginLifecycleContext context, SemanticVersion from, SemanticVersion to)
    {
        _ = await SeoAssessmentBackfill.QueueAsync(context);
        _ = await SeoLinkBackfill.QueueAsync(context.Services, context.CancellationToken);
    }

    /// <inheritdoc />
    public override async Task OnUninstallingAsync(PluginLifecycleContext context, bool deleteData)
    {
        if (!deleteData)
            return;
        await using var lease = await context.Services.GetRequiredService<IDistributedLock>().AcquireAsync(SeoLinkGraph.LockName, context.CancellationToken);
        var jobs = context.Services.GetRequiredService<IJobQueue>();
        while (true)
        {
            var page = await jobs.QueryAsync(new JobQuery { PluginId = Id, Statuses = [JobStatus.Pending, JobStatus.Failed, JobStatus.Dead, JobStatus.Succeeded], PageSize = 500 }, context.CancellationToken);
            if (page.Items.Count == 0)
                break;
            var removed = 0;
            foreach (var job in page.Items)
                removed += await jobs.DeleteAsync(job.Id, context.CancellationToken) ? 1 : 0;
            if (removed == 0)
                break;
        }
        await using var db = new SeoLinkDbContext(context.Services.CreatePluginDbContextOptions<SeoLinkDbContext>(context.Plugin));
        foreach (var table in new[] { db.TablePrefix + "link_edges", db.TablePrefix + "link_sources", PluginDbContext.MigrationsHistoryTableOf(Id) })
        {
#pragma warning disable EF1003 // 表名仅由插件前缀与常量表名构成，不含用户输入。
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + table, context.CancellationToken);
#pragma warning restore EF1003
        }
    }

    private static async ValueTask QueueLinkRebuildAsync(SettingChanged _, HookContext context) =>
        await SeoLinkBackfill.QueueAsync(context.Services, context.CancellationToken);

    private static bool LinkCounterEnabled(JsonElement? settings) =>
        settings is not { ValueKind: JsonValueKind.Object } item || !item.TryGetProperty("features", out var features)
        || features.ValueKind != JsonValueKind.Object || !features.TryGetProperty("textLinkCounter", out var enabled)
        || enabled.ValueKind != JsonValueKind.False;
    internal static bool IsManagedType(ContentTypeDefinition type) => type.IsPublic && type.Permalink is not null && type.ShowInAdmin && type.Name != "attachment";

    private static void RegisterList(AdminListBuilder list)
    {
        list.Column(SeoFields.Title, "SEO title", hidden: true)
            .Column(SeoFields.Keywords, "Meta keywords", hidden: true)
            .Column(SeoFields.Keyphrase, "Focus keyphrase", hidden: true)
            .Computed("seo-score", "SEO score", static cell => ScoreCellAsync(cell, readability: false))
            .Computed("seo-readability", "Readability score", static cell => ScoreCellAsync(cell, readability: true))
            .Computed("seo-images", "Image alt text issues", ImageCellAsync, hidden: true)
            .AddComputed(new AdminListColumn
            {
                Id = "seo-links-out",
                Label = "Outgoing internal links",
                Align = AdminAlign.End,
                Available = LinkColumnsAvailableAsync,
                NumberOrder = SeoLinkGraph.OutgoingOrder,
                Render = static cell => LinkCellAsync(cell, incoming: false),
            })
            .AddComputed(new AdminListColumn
            {
                Id = "seo-links-in",
                Label = "Incoming internal links",
                Align = AdminAlign.End,
                Available = LinkColumnsAvailableAsync,
                NumberOrder = SeoLinkGraph.IncomingOrder,
                Render = static cell => LinkCellAsync(cell, incoming: true),
            })
            .BulkAction("seo-selection", "Edit SEO for selected items", BulkSelectionAsync, Bulk);
        foreach (var level in SeoAssessmentStore.Levels)
        {
            list.FilterInGroup("SEO score", "seo-score-" + level, LevelLabel(level), (query, _) => SeoAssessmentStore.Filter(query, 1, level));
            list.FilterInGroup("Readability score", "seo-readability-" + level, LevelLabel(level), (query, _) => SeoAssessmentStore.Filter(query, 2, level));
        }
        foreach (var issue in SeoAssessmentStore.ImageCodes)
            list.FilterInGroup("Image alt text issues", "seo-" + issue, ImageLabel(issue), (query, _) => SeoAssessmentStore.Filter(query, 3, issue));
    }

    internal static string LevelLabel(string level) => level switch
    {
        "good" => "Good",
        "ok" => "Needs improvement",
        "bad" => "Poor",
        _ => "Not scored",
    };

    internal static string ImageLabel(string code) => code switch
    {
        "alt-length" => "Alt text length",
        "alt-duplicate" => "Duplicate alt text",
        "alt-redundant" => "Redundant phrase",
        "alt-description" => "Non-descriptive alt text",
        _ => "Keyphrase stuffing",
    };

    private static async ValueTask<string?> ScoreCellAsync(AdminCellContext cell, bool readability)
    {
        var score = await cell.Services.GetRequiredService<SeoAssessmentStore>().GetAsync(cell.Content, cell.CancellationToken);
        var localizer = cell.Services.GetRequiredService<IStringLocalizerFactory>().Create(Id, "");
        var value = readability ? score.ReadabilityScore : score.SeoScore;
        var text = localizer[LevelLabel(SeoAssessment.Level(value))].Value;
        return value == 0 ? text : localizer["{0} ({1})", text, value].Value;
    }

    private static async ValueTask<string?> ImageCellAsync(AdminCellContext cell)
    {
        var score = await cell.Services.GetRequiredService<SeoAssessmentStore>().GetAsync(cell.Content, cell.CancellationToken);
        return score.Images.Length == 0 ? null : score.Images.Count(static check => check.Score < 9).ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    private static async ValueTask<string?> LinkCellAsync(AdminCellContext cell, bool incoming)
    {
        var count = await cell.Services.GetRequiredService<SeoLinkGraph>().ReadAsync(cell.Content, cell.CancellationToken);
        return (incoming ? count.Incoming : count.Outgoing)?.ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    private static async ValueTask<bool> LinkColumnsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        (await services.GetRequiredService<SeoStore>().GetAsync(cancellationToken)).Features.TextLinkCounter;

    private static async ValueTask ScoreSavedAsync(ContentSaved change, HookContext context)
    {
        var content = change.Content;
        if (content.Type == MediaContentType.Name)
            return;
        var scores = context.Services.GetRequiredService<SeoAssessmentStore>();
        await scores.InvalidateAsync([CacheTags.Content(content.Id)], content.Id, context.CancellationToken);
        if (context.Services.GetRequiredService<IContentTypeRegistry>().Find(content.Type)?.Field(SeoFields.Title) is not null)
            _ = await scores.GetAsync(content, context.CancellationToken);
    }

    private static async ValueTask RemoveScoreAsync(ContentRef content, HookContext context)
    {
        if (content.Type == MediaContentType.Name)
            return;
        var scores = context.Services.GetRequiredService<SeoAssessmentStore>();
        if (context.Services.GetRequiredService<IContentTypeRegistry>().Find(content.Type)?.Field(SeoFields.Title) is not null)
            await scores.DeleteAsync(content.Id, context.CancellationToken);
        await scores.InvalidateAsync([CacheTags.Content(content.Id)], content.Id, context.CancellationToken);
    }

    private static ValueTask ScoreMediaAsync(MediaItem item, long? previousOwner, HookContext context)
    {
        var tags = new List<string> { FormattableString.Invariant($"media:{item.Id}"), CacheTags.Content(item.Id) };
        if (item.AttachedTo is { } owner)
            tags.Add(MediaHooks.AttachmentCollectionTag(owner));
        if (previousOwner is { } previous && previousOwner != item.AttachedTo)
            tags.Add(MediaHooks.AttachmentCollectionTag(previous));
        return InvalidateScoresAsync(tags, context);
    }

    private static ValueTask ScoreReadingSettingsAsync(SettingChanged change, HookContext context)
    {
        var tags = new List<string>();
        foreach (var value in new[] { change.Before, change.After })
        {
            if (value is not { ValueKind: JsonValueKind.Object } settings)
                continue;
            foreach (var name in new[] { "frontPageId", "postsPageId" })
            {
                if (settings.TryGetProperty(name, out var page) && page.ValueKind == JsonValueKind.Number && page.TryGetInt64(out var id))
                    tags.Add(CacheTags.Content(id));
            }
        }
        return tags.Count == 0 ? ValueTask.CompletedTask : InvalidateScoresAsync(tags, context, immediate: false);
    }

    private static ValueTask InvalidateDiscoveryCache(HookContext context)
    {
        context.Services.GetRequiredService<IObjectCache>().RemoveByTag(Id);
        return ValueTask.CompletedTask;
    }

    private static ValueTask InvalidateScoresAsync(IEnumerable<string> tags, HookContext context, bool immediate = true) =>
        new(context.Services.GetRequiredService<SeoAssessmentStore>().InvalidateAsync(tags, except: null, context.CancellationToken, immediate));

    private static async Task<AdminBulkResult> BulkSelectionAsync(AdminBulkContext context)
    {
        var services = context.Services;
        var settings = await services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        if (!settings.ForType(context.ContentType).Controls || context.Ids.Count > 100)
        {
            var localizer = services.GetRequiredService<IStringLocalizerFactory>().Create(Id, "");
            var message = context.Ids.Count > 100 ? "Select between one and 100 distinct items." : "Select a content type with SEO controls enabled.";
            return new AdminBulkResult(0, context.Ids.Count, localizer[message].Value);
        }
        var contents = services.GetRequiredService<IContentStore>();
        var authorization = services.GetRequiredService<IContentAuthorizer>();
        var selected = new List<string>();
        foreach (var id in context.Ids)
        {
            if (await contents.GetAsync(id, context.CancellationToken) is { Status: not ContentStatus.Trashed } content
                && content.Type == context.ContentType
                && await authorization.CanAsync(context.User, ContentOperation.Edit, content, context.CancellationToken))
            {
                selected.Add(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        return new AdminBulkResult(selected.Count, context.Ids.Count - selected.Count)
        {
            RedirectPath = selected.Count == 0 ? null : QueryHelpers.AddQueryString(AdminPath + "/bulk", new Dictionary<string, string?>
            {
                ["type"] = context.ContentType,
                ["ids"] = string.Join(',', selected),
            }),
        };
    }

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
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/preferences",
            Title = "SEO analysis preferences",
            Module = "admin/account.js",
            Style = "admin/seo.css",
        });
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/author-social",
            Title = "Your social profiles",
            Module = "admin/account.js",
            Style = "admin/seo.css",
        });
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/authors",
            Title = "Author SEO",
            Module = "admin/account.js",
            Style = "admin/seo.css",
            Capabilities = [Capabilities.UsersEdit],
        });

        shell.Admin.Menu.Remove(AdminMenuIds.SettingsPage("netpress.seo"));
        shell.Admin.Menu.Add(Id, "Site SEO", null, icon: "search", order: 85);
        shell.Admin.Menu.AddChild(Id, Id + ":overview", "SEO overview", AdminPath, order: 5, capability: Manage);
        foreach (var (path, title, capability) in pages.Where(static page => page.Item1 is "/settings" or "/tools" or "/bulk" or "/setup"))
        {
            shell.Admin.Menu.AddChild(Id, Id + ":" + path[1..], title, AdminPath + path, order: path == "/settings" ? 10 : 30, capability: capability);
        }
        shell.Admin.Menu.AddChild(Id, Id + ":authors", "Author SEO", AdminPath + "/authors", order: 35, capability: Capabilities.UsersEdit);
        shell.Admin.Menu.AddChild(Id, Id + ":preferences", "SEO analysis preferences", AdminPath + "/preferences", order: 40);
    }

    private static async ValueTask<IReadOnlyList<ContentEditorPanel>> EditorPanelAsync(IReadOnlyList<ContentEditorPanel> panels, ContentTypeDefinition type, HookContext context)
    {
        if (type.Field(SeoFields.Title) is null)
            return panels;
        var settings = await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        var rule = settings.ForType(type.Name);
        var primaryFields = SeoPrimaryTerms.FieldsFor(type, context.Services.GetRequiredService<ITaxonomyRegistry>());
        if (!rule.Controls)
        {
            return [.. panels, new ContentEditorPanel(Id, "metadata", "Search engine optimization", "", [])
            {
                HiddenFields = [.. SeoFields.All, .. primaryFields.Values],
            }];
        }

        var site = context.Services.GetRequiredService<ISiteInfo>().Current;
        var reading = await context.Services.GetRequiredService<ISiteOptions>().ReadingAsync(context.CancellationToken);
        var allowAdvanced = await CanEditAdvancedAsync(context, settings);
        var features = await context.Services.GetRequiredService<SeoAccounts>().VisibleFeaturesAsync(
            settings.Features, context.Services.GetRequiredService<ICurrentUser>(), context.CancellationToken);
        var (recentDefaultTitles, recentDefaultDescriptions) = features.SeoAnalysis && reading.SearchEngineVisible
            ? await RecentDefaultsAsync(context, settings, reading, site) : (false, false);
        var data = JsonSerializer.SerializeToElement(new SeoEditorData
        {
            Features = features,
            Rule = rule,
            SiteName = SeoText.Plain(settings.SiteName) ?? site.Name,
            SiteDescription = site.Description ?? "",
            SiteLocale = site.Locale,
            Separator = settings.Separator,
            DefaultImage = settings.DefaultImage,
            AllowAdvanced = allowAdvanced,
            SiteIndexable = reading.SearchEngineVisible,
            RecentDefaultTitles = recentDefaultTitles,
            RecentDefaultDescriptions = recentDefaultDescriptions,
            PrimaryFields = primaryFields,
        }, SeoJson.Default.SeoEditorData);
        return [.. panels, new ContentEditorPanel(Id, "metadata", "Search engine optimization", "editor/seo.js",
            [.. (allowAdvanced ? SeoFields.All : SeoFields.All.Except(SeoFields.Advanced, StringComparer.Ordinal)), .. primaryFields.Values])
        {
            Style = "editor/seo.css",
            ClassicModule = primaryFields.Count > 0 ? "editor/classic-primary.js" : null,
            PrePublishModule = features.SeoAnalysis || features.Readability ? "editor/pre-publish.js" : null,
            Data = data,
            HiddenFields = allowAdvanced ? [] : SeoFields.Advanced,
        }];
    }

    private static async ValueTask<(bool Titles, bool Descriptions)> RecentDefaultsAsync(HookContext context, SeoSettings settings,
        ReadingSettings reading, SiteInfo site)
    {
        var contents = context.Services.GetRequiredService<IContentStore>();
        var router = context.Services.GetRequiredService<IPermalinkRouter>();
        var query = new ContentQuery
        {
            Types = ["post"],
            Statuses = [ContentStatus.Published],
            Order = ContentOrder.UpdatedDescending,
            PageSize = 30,
        };
        var titles = true;
        var descriptions = true;
        var count = 0;
        for (var pageNumber = 1; ; pageNumber++)
        {
            var page = await contents.QueryAsync(query with { Page = pageNumber }, context.CancellationToken);
            foreach (var content in page.Items)
            {
                if (SeoDiscovery.IndexableContentUrl(content, settings, reading, site, router) is null)
                    continue;
                titles &= string.IsNullOrWhiteSpace(content.Fields.GetText(SeoFields.Title));
                descriptions &= string.IsNullOrWhiteSpace(content.Fields.GetText(SeoFields.Description));
                if (++count == 5)
                    return (titles, descriptions);
                if (!titles && !descriptions)
                    return (false, false);
            }
            if (pageNumber >= page.TotalPages)
                return (false, false);
        }
    }

    private static async ValueTask<IReadOnlyList<FieldDefinition>> SelectTermFieldsAsync(IReadOnlyList<FieldDefinition> fields,
        TaxonomyDefinition taxonomy, HookContext context)
    {
        if (taxonomy.Field(SeoFields.Title) is null)
        {
            return fields;
        }
        var settings = await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        var hidden = !settings.ForTaxonomy(taxonomy.Name).Controls ? SeoFields.All
            : await CanEditAdvancedAsync(context, settings) ? [] : SeoFields.Advanced;
        var localizer = context.Services.GetRequiredService<IStringLocalizerFactory>().Create(Id, "");
        return fields.Where(field => !hidden.Contains(field.Name, StringComparer.Ordinal))
            .Select(field => SeoFields.All.Contains(field.Name, StringComparer.Ordinal)
                ? field with { Label = localizer[field.Label].Value }
                : field)
            .ToArray();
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
        var localizer = services.GetService<IStringLocalizerFactory>()?.Create(Id, "");
        if (SeoFields.Advanced.Any(name => Changed(fields, before, name)) && !await CanEditAdvancedAsync(context, settings))
        {
            const string key = "You do not have permission to edit advanced SEO metadata.";
            result.Veto(localizer is not null && localizer[key] is { ResourceNotFound: false } found ? found.Value : key);
            return;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current;
        foreach (var key in new[] { SeoFields.Canonical, SeoFields.OpenGraphImage, SeoFields.TwitterImage })
        {
            if (Changed(fields, before, key) && fields.GetText(key) is { Length: > 0 } url && SeoText.Url(site, url) is null)
            {
                const string messageKey = "Enter a valid HTTP, HTTPS or site-relative URL in the SEO panel.";
                result.Veto(localizer is not null && localizer[messageKey] is { ResourceNotFound: false } found ? found.Value : messageKey);
            }
        }
    }

    private static bool Changed(IReadOnlyDictionary<string, JsonElement> fields, IReadOnlyDictionary<string, JsonElement>? before, string name)
    {
        var next = fields.TryGetValue(name, out var value) ? value.GetRawText() : null;
        var previous = before?.TryGetValue(name, out var prior) == true ? prior.GetRawText() : null;
        return !string.Equals(next, previous, StringComparison.Ordinal);
    }

    internal static async ValueTask<bool> CanEditAdvancedAsync(HookContext context, SeoSettings settings)
    {
        var principal = context.Services.GetRequiredService<ICurrentUser>().Principal;
        return !settings.RestrictAdvanced || await context.Services.GetRequiredService<ICapabilityChecker>().HasAsync(principal, Advanced, context.CancellationToken);
    }

    private static async ValueTask<Takeover<IResult>> ArchiveRedirectAsync(RequestResolved resolved, HookContext context)
    {
        var request = resolved.Request;
        if (!request.IsAuthorArchive && !request.IsDateArchive && request.Route.Taxonomy != PostFormats.Taxonomy)
            return Takeover.Unhandled<IResult>();
        var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request;
        if (http is null || (!HttpMethods.IsGet(http.Method) && !HttpMethods.IsHead(http.Method)))
            return Takeover.Unhandled<IResult>();

        var settings = await context.Services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        if (SeoDiscovery.ArchiveUnavailable(request.Route, settings))
            return Takeover.Handled(Results.Redirect(context.Services.GetRequiredService<IPermalinkRouter>().FrontPage(), permanent: true));
        return Takeover.Unhandled<IResult>();
    }
}
