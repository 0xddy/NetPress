using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>预览站点设置与内容 SEO 数据的迁移，并按预览版本应用。</summary>
internal sealed class SeoTransfer(
    SeoStore store,
    ISiteInfo site,
    IContentStore contents,
    IContentTypeRegistry types,
    ITaxonomyRegistry taxonomies,
    ITermStore terms,
    IContentAuthorizer authorizer,
    ICapabilityChecker capabilities,
    ICurrentUser currentUser,
    IDataProtectionProvider dataProtection)
{
    private const string NativeFormat = "netpress-seo-settings";
    private const string MetaPrefix = "_yoast_wpseo_";
    private const string PrimaryPrefix = "primary_";
    private const int SourceLimit = 4 * 1024 * 1024;
    private const int MaxExamples = 20;

    private static readonly Dictionary<string, string> MetaFields = new(StringComparer.Ordinal)
    {
        ["title"] = SeoFields.Title,
        ["metadesc"] = SeoFields.Description,
        ["metakeywords"] = SeoFields.Keywords,
        ["focuskw"] = SeoFields.Keyphrase,
        ["meta-robots-noindex"] = SeoFields.Index,
        ["meta-robots-nofollow"] = SeoFields.Follow,
        ["meta-robots-adv"] = SeoFields.Robots,
        ["canonical"] = SeoFields.Canonical,
        ["bctitle"] = SeoFields.Breadcrumb,
        ["is_cornerstone"] = SeoFields.Cornerstone,
        ["opengraph-title"] = SeoFields.OpenGraphTitle,
        ["opengraph-description"] = SeoFields.OpenGraphDescription,
        ["opengraph-image"] = SeoFields.OpenGraphImage,
        ["twitter-title"] = SeoFields.TwitterTitle,
        ["twitter-description"] = SeoFields.TwitterDescription,
        ["twitter-image"] = SeoFields.TwitterImage,
        ["schema_page_type"] = SeoFields.PageType,
        ["schema_article_type"] = SeoFields.ArticleType,
    };

    private static readonly Dictionary<string, string> TitleSeparators = new(StringComparer.Ordinal)
    {
        ["sc-dash"] = "-",
        ["sc-ndash"] = "–",
        ["sc-mdash"] = "—",
        ["sc-colon"] = ":",
        ["sc-middot"] = "·",
        ["sc-bull"] = "•",
        ["sc-star"] = "*",
        ["sc-smstar"] = "⋆",
        ["sc-pipe"] = "|",
        ["sc-tilde"] = "~",
        ["sc-laquo"] = "«",
        ["sc-raquo"] = "»",
        ["sc-lt"] = "<",
        ["sc-gt"] = ">",
    };

    private static readonly (string Key, string Host)[] SocialProfiles =
    [
        ("facebook_site", "facebook.com"), ("instagram_url", "instagram.com"), ("linkedin_url", "linkedin.com"),
        ("myspace_url", "myspace.com"), ("pinterest_url", "pinterest.com"), ("youtube_url", "youtube.com"),
        ("wikipedia_url", "wikipedia.org"),
    ];

    /// <summary>预览时只读，应用时使用同一份来源和仍有效的预览令牌。</summary>
    public async Task<JsonObject> RunAsync(string format, string content, string? token, bool preview, CancellationToken ct)
    {
        if (!preview && string.IsNullOrWhiteSpace(token))
            throw new InvalidDataException("Preview the current import before confirming.");
        if (format is not ("settings" or "yoast" or "wxr"))
            throw new InvalidDataException("Choose a supported import format.");
        if (string.IsNullOrWhiteSpace(content) || Encoding.UTF8.GetByteCount(content) > SourceLimit)
            throw new InvalidDataException("Import content must be between 1 byte and 4 MiB.");

        var current = await store.ReadAsync(ct);
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AddFingerprint(fingerprint, format);
        AddFingerprint(fingerprint, site.Current.Url);
        AddFingerprint(fingerprint, currentUser.Id?.ToString(CultureInfo.InvariantCulture) ?? "");
        AddFingerprint(fingerprint, JsonSerializer.Serialize(current, SeoJson.Default.SeoSettings));
        fingerprint.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

        var report = new TransferReport();
        SeoSettings? next = null;
        List<ContentChange> changes = [];
        if (format == "wxr")
        {
            changes = await PlanContentAsync(content, current, report, fingerprint, ct);
        }
        else
        {
            next = format == "settings" ? ReadNative(content, current) : ReadYoast(content, current, report);
            store.Validate(next);
            report.SettingsChanged = !JsonElement.DeepEquals(
                JsonSerializer.SerializeToElement(current, SeoJson.Default.SeoSettings),
                JsonSerializer.SerializeToElement(next, SeoJson.Default.SeoSettings));
            report.Note("Site settings", report.SettingsChanged ? "Site SEO settings will be updated." : "Site SEO settings already match.");
        }

        var version = Convert.ToHexString(fingerprint.GetHashAndReset());
        var protector = dataProtection.CreateProtector("NetPress.SeoTools.Transfer.v1");
        if (preview)
            return report.Result(protector.Protect(version));

        if (!ValidToken(protector, token!, version))
            throw new SeoTransferConflictException("The import source or destination changed. Preview the import again.");

        if (next is not null && report.SettingsChanged)
        {
            if (await store.SaveAsync(next, ct) is null)
                throw new SeoTransferConflictException("Site SEO settings changed. Preview the import again.");
            report.Examples.Clear();
            report.Note("Site settings", "Site SEO settings were updated.");
        }
        if (changes.Count > 0)
        {
            var latest = await store.ReadAsync(ct);
            if (latest.Version != current.Version)
                throw new SeoTransferConflictException("Site SEO settings changed. Preview the import again.");
            await ApplyContentAsync(changes, report, ct);
        }

        return report.Result(null);
    }

    private static SeoSettings ReadNative(string content, SeoSettings current)
    {
        try
        {
            if (JsonNode.Parse(content.TrimStart('\uFEFF')) is not JsonObject root
                || root["format"] is not JsonValue format || !format.TryGetValue<string>(out var name) || name != NativeFormat
                || root["schemaVersion"] is not JsonValue version || !version.TryGetValue<int>(out var number) || number != 1
                || root["settings"] is not JsonObject data)
            {
                throw new InvalidDataException("Choose a Site SEO settings export with schema version 1.");
            }

            // 版本由目标站管理。页面与代表用户的 ID 只在目标站内有效。
            data.Remove("version");
            data.Remove("llmsPages");
            data.Remove("representativeUserId");
            var settings = data.Deserialize(SeoJson.Default.SeoSettings)
                ?? throw new InvalidDataException("The Site SEO settings export is empty.");
            settings.Version = current.Version;
            settings.LlmsPages = [.. current.LlmsPages];
            settings.RepresentativeUserId = current.RepresentativeUserId;
            return settings;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException("The Site SEO settings export is invalid.", error);
        }
    }

    private SeoSettings ReadYoast(string content, SeoSettings current, TransferReport report)
    {
        var ini = YoastIni.Parse(content);
        var next = JsonSerializer.Deserialize(JsonSerializer.Serialize(current, SeoJson.Default.SeoSettings), SeoJson.Default.SeoSettings)!;
        ImportFeatures(ini, next);
        ImportTitles(ini, next);
        ImportSocial(ini, next);
        ImportVerification(ini, next);

        foreach (var type in types.All.Where(static type => type.Field(SeoFields.Title) is not null))
        {
            var rule = next.ForType(type.Name);
            if (ImportRule(ini, rule, type.Name, "display-metabox-pt-" + type.Name))
                next.ContentTypes[type.Name] = rule;
        }
        foreach (var taxonomy in taxonomies.All.Where(static taxonomy => taxonomy.Field(SeoFields.Title) is not null))
        {
            var source = taxonomy.Name switch
            {
                "tag" => "post_tag",
                PostFormats.Taxonomy => "post_format",
                _ => taxonomy.Name,
            };
            var rule = next.ForTaxonomy(taxonomy.Name);
            if (ImportRule(ini, rule, "tax-" + source, "display-metabox-tax-" + source))
                next.Taxonomies[taxonomy.Name] = rule;
        }

        _ = ini.Read("wpseo", "version");
        if (ini.UnusedCount > 0)
            report.Skip("Yoast SEO settings", "Unsupported Yoast settings were skipped.", ini.UnusedCount);
        return next;
    }

    private static void ImportFeatures(YoastIni ini, SeoSettings next)
    {
        const string core = "wpseo";
        const string social = "wpseo_social";
        next.Features.SeoAnalysis = ini.Flag(core, "keyword_analysis_active") ?? next.Features.SeoAnalysis;
        next.Features.Readability = ini.Flag(core, "content_analysis_active") ?? next.Features.Readability;
        next.Features.InclusiveLanguage = ini.Flag(core, "inclusive_language_analysis_active") ?? next.Features.InclusiveLanguage;
        next.Features.Schema = ini.Flag(core, "enable_schema") ?? next.Features.Schema;
        next.Features.Sitemap = ini.Flag(core, "enable_xml_sitemap") ?? next.Features.Sitemap;
        next.Features.MetadataApi = ini.Flag(core, "enable_headless_rest_endpoints") ?? next.Features.MetadataApi;
        next.Features.OpenGraph = ini.Flag(social, "opengraph") ?? next.Features.OpenGraph;
        next.Features.Twitter = ini.Flag(social, "twitter") ?? next.Features.Twitter;
        next.RestrictAdvanced = ini.Flag(core, "disableadvanced_meta") ?? next.RestrictAdvanced;
        next.DisableSearchFeeds = ini.Flag(core, "remove_feed_search") ?? next.DisableSearchFeeds;
        next.NoIndexPaged = ini.Flag("wpseo_titles", "noindex-subpages") ?? next.NoIndexPaged;
        var mode = ini.Read("wpseo_llmstxt", "llms_txt_selection_mode");
        if (mode is not (null or "auto" or "manual"))
        {
            ini.Unread("wpseo_llmstxt", "llms_txt_selection_mode");
            mode = null;
        }
        if (ini.Flag(core, "enable_llms_txt") is { } enabled)
            next.LlmsMode = enabled ? mode == "manual" ? "manual" : "auto" : "off";
        else if (next.LlmsMode != "off" && mode is "auto" or "manual")
            next.LlmsMode = mode;
    }

    private static void ImportTitles(YoastIni ini, SeoSettings next)
    {
        const string titles = "wpseo_titles";
        const string social = "wpseo_social";
        if (ini.Read(titles, "separator") is { } separator)
        {
            if (TitleSeparators.GetValueOrDefault(separator) is { } mapped)
                next.Separator = mapped;
            else
                ini.Unread(titles, "separator");
        }

        next.SiteName = ini.Read(titles, "website_name") ?? next.SiteName;
        next.AlternateName = ini.Read(titles, "alternate_website_name") ?? next.AlternateName;
        if (ini.Read(titles, "company_or_person") is { } representation)
        {
            if (representation is "company" or "person")
                next.Representation = representation == "company" ? "organization" : "person";
            else
                ini.Unread(titles, "company_or_person");
        }
        var person = next.Representation == "person";
        next.DisplayName = ini.Read(titles, person ? "person_name" : "company_name") ?? next.DisplayName;
        next.Logo = ini.Read(titles, person ? "person_logo" : "company_logo") ?? next.Logo;
        next.Features.Breadcrumbs = ini.Flag(titles, "breadcrumbs-enable") ?? next.Features.Breadcrumbs;
        next.BreadcrumbHome = ini.Read(titles, "breadcrumbs-home") ?? next.BreadcrumbHome;
        next.BreadcrumbPrefix = ini.Read(titles, "breadcrumbs-prefix") ?? next.BreadcrumbPrefix;
        next.BreadcrumbArchivePrefix = ini.Read(titles, "breadcrumbs-archiveprefix") ?? next.BreadcrumbArchivePrefix;
        next.BreadcrumbSearchPrefix = ini.Read(titles, "breadcrumbs-searchprefix") ?? next.BreadcrumbSearchPrefix;
        next.BreadcrumbNotFound = ini.Read(titles, "breadcrumbs-404crumb") ?? next.BreadcrumbNotFound;
        if (ini.Read(titles, "breadcrumbs-sep") is { } breadcrumbSeparator)
            next.BreadcrumbSeparator = WebUtility.HtmlDecode(breadcrumbSeparator);
        next.BreadcrumbBoldLast = ini.Flag(titles, "breadcrumbs-boldlast") ?? next.BreadcrumbBoldLast;
        if (ini.Read(titles, "post_types-post-maintax") is { } taxonomy)
            next.BreadcrumbTaxonomy = taxonomy switch { "0" => "", "post_tag" => "tag", _ => taxonomy };

        next.Features.MetaKeywords = ini.Flag(titles, "usemetakeywords") ?? next.Features.MetaKeywords;
        next.RssBefore = ini.Read(titles, "rssbefore") ?? next.RssBefore;
        next.RssAfter = ini.Read(titles, "rssafter") ?? next.RssAfter;
        if (ini.Flag(titles, "disable-author") is { } hideAuthor)
            next.AuthorArchive = !hideAuthor;
        if (ini.Flag(titles, "disable-date") is { } hideDate)
            next.DateArchive = !hideDate;
        if (ini.Flag(titles, "disable-attachment") is { } hideAttachment)
            next.MediaPages = !hideAttachment;
        if (ini.Flag(titles, "disable-post_format") is { } hideFormat)
            next.FormatArchive = !hideFormat;
        if (ini.Flag(titles, "noindex-author-noposts-wpseo") is { } hideEmpty)
            next.IndexEmptyAuthorArchive = !hideEmpty;

        _ = ImportRule(ini, next.Home, "home-wpseo");
        _ = ImportRule(ini, next.Author, "author-wpseo");
        _ = ImportRule(ini, next.Date, "archive-wpseo");
        _ = ImportRule(ini, next.Search, "search-wpseo");
        _ = ImportRule(ini, next.NotFound, "404-wpseo");
        _ = ImportRule(ini, next.Media, "attachment");
        next.Home.SocialTitle = ini.Read(titles, "open_graph_frontpage_title") ?? ini.Read(social, "og_frontpage_title") ?? next.Home.SocialTitle;
        next.Home.SocialDescription = ini.Read(titles, "open_graph_frontpage_desc") ?? ini.Read(social, "og_frontpage_desc") ?? next.Home.SocialDescription;
        next.Home.SocialImage = ini.Read(titles, "open_graph_frontpage_image") ?? ini.Read(social, "og_frontpage_image") ?? next.Home.SocialImage;
    }

    private static bool ImportRule(YoastIni ini, SeoRule rule, string suffix, string? controlsKey = null)
    {
        const string group = "wpseo_titles";
        var title = ini.Read(group, "title-" + suffix);
        var description = ini.Read(group, "metadesc-" + suffix);
        var keywords = ini.Read(group, "metakey-" + suffix);
        var excluded = ini.Flag(group, "noindex-" + suffix);
        var controls = controlsKey is null ? null : ini.Flag(group, controlsKey);
        var pageType = ini.Option(group, "schema-page-type-" + suffix, SeoFields.Pages);
        var articleType = ini.Option(group, "schema-article-type-" + suffix, SeoFields.Articles);
        var socialTitle = ini.Read(group, "social-title-" + suffix);
        var socialDescription = ini.Read(group, "social-description-" + suffix);
        var socialImage = ini.Read(group, "social-image-url-" + suffix);

        rule.Title = title ?? rule.Title;
        rule.Description = description ?? rule.Description;
        rule.Keywords = keywords ?? rule.Keywords;
        rule.Index = excluded is null ? rule.Index : !excluded.Value;
        rule.Controls = controls ?? rule.Controls;
        rule.PageType = pageType ?? rule.PageType;
        rule.ArticleType = articleType ?? rule.ArticleType;
        rule.SocialTitle = socialTitle ?? rule.SocialTitle;
        rule.SocialDescription = socialDescription ?? rule.SocialDescription;
        rule.SocialImage = socialImage ?? rule.SocialImage;

        return title is not null || description is not null || keywords is not null || excluded is not null || controls is not null
            || pageType is not null || articleType is not null || socialTitle is not null || socialDescription is not null || socialImage is not null;
    }

    private static void ImportSocial(YoastIni ini, SeoSettings next)
    {
        const string group = "wpseo_social";
        next.DefaultImage = ini.Read(group, "og_default_image") ?? next.DefaultImage;
        var profiles = next.Profiles.ToList();
        foreach (var (key, host) in SocialProfiles)
        {
            if (ini.Read(group, key) is not { } url)
                continue;
            profiles.RemoveAll(profile => HasHost(profile, host));
            if (url.Length > 0)
                profiles.Add(url);
        }
        if (ini.Read(group, "twitter_site") is { } handle)
        {
            next.TwitterSite = handle.TrimStart('@');
            profiles.RemoveAll(static profile => HasHost(profile, "x.com") || HasHost(profile, "twitter.com"));
            if (next.TwitterSite.Length > 0 && next.TwitterSite.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                profiles.Add("https://x.com/" + next.TwitterSite);
        }
        if (ini.ReadList(group, "other_social_urls[]") is { } others)
            profiles.AddRange(others.Where(static url => url.Length > 0));
        next.Profiles = [.. profiles.Distinct(StringComparer.Ordinal)];
    }

    private static bool HasHost(string url, string host) => Uri.TryCreate(url, UriKind.Absolute, out var parsed)
        && (parsed.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || parsed.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

    private static void ImportVerification(YoastIni ini, SeoSettings next)
    {
        ImportCode("wpseo", "googleverify", "google");
        ImportCode("wpseo", "msverify", "bing");
        ImportCode("wpseo", "yandexverify", "yandex");
        ImportCode("wpseo", "baiduverify", "baidu");
        ImportCode("wpseo", "ahrefsverify", "ahrefs");
        ImportCode("wpseo_social", "pinterestverify", "pinterest");
        return;

        void ImportCode(string group, string key, string provider)
        {
            if (ini.Read(group, key) is not { } code)
                return;
            if (code.Length == 0)
                next.Verification.Remove(provider);
            else
                next.Verification[provider] = code;
        }
    }

    private async Task<List<ContentChange>> PlanContentAsync(string input, SeoSettings settings, TransferReport report,
        IncrementalHash fingerprint, CancellationToken ct)
    {
        var source = ReadWxr(input);
        var rows = source.Items;
        var duplicates = rows.GroupBy(static row => (row.Type, row.Slug)).Where(static group => group.Skip(1).Any())
            .Select(static group => group.Key).ToHashSet();
        var canEditAdvanced = !settings.RestrictAdvanced || await capabilities.HasAsync(currentUser.Principal, SeoToolsPlugin.Advanced, ct);
        var plan = new List<ContentChange>();

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var title = row.Title;
            if (row.Metadata.Count == 0)
            {
                report.Skip(title, "This item has no Yoast post metadata.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(row.Type) || string.IsNullOrWhiteSpace(row.Slug) || types.Find(row.Type) is not { } definition)
            {
                report.Skip(title, "This item's content type or slug is unavailable.");
                continue;
            }
            if (duplicates.Contains((row.Type, row.Slug)))
            {
                report.Skip(title, "More than one source item has the same content type and slug.");
                continue;
            }

            var current = await contents.FindAsync(row.Type, row.Slug, ct);
            if (current is null || current.Type != row.Type || current.Slug != row.Slug)
            {
                AddFingerprint(fingerprint, "missing");
                report.Skip(title, "No content matches this exact type and slug.");
                continue;
            }
            AddFingerprint(fingerprint, current.Id.ToString(CultureInfo.InvariantCulture));
            AddFingerprint(fingerprint, current.Uid.ToString("D", CultureInfo.InvariantCulture));
            AddFingerprint(fingerprint, current.Version.ToString(CultureInfo.InvariantCulture));
            if (!await authorizer.CanAsync(currentUser.Principal, ContentOperation.Edit, current, ct))
            {
                AddFingerprint(fingerprint, "denied");
                report.Skip(title, "You do not have permission to edit this content.");
                continue;
            }

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var unsupported = false;
            var supported = false;
            var invalid = false;
            var hasMappingWarning = false;
            Dictionary<string, string>? primaryFields = null;
            foreach (var (key, value) in row.Metadata)
            {
                if (key.StartsWith(PrimaryPrefix, StringComparison.Ordinal))
                {
                    primaryFields ??= SeoPrimaryTerms.FieldsFor(definition, taxonomies);
                    var taxonomy = key[PrimaryPrefix.Length..];
                    if (!primaryFields.TryGetValue(taxonomy, out var name) || definition.Field(name) is null)
                    {
                        unsupported = true;
                        continue;
                    }
                    if (await MapPrimaryAsync(source.Terms, row, current, taxonomy, value, report, fingerprint, ct) is not { } mapped)
                    {
                        unsupported = true;
                        hasMappingWarning = true;
                        continue;
                    }
                    supported = true;
                    var hasValue = current.Fields.TryGetValue(name, out var prior);
                    if (mapped.ValueKind == JsonValueKind.Null ? hasValue : !hasValue || !JsonElement.DeepEquals(prior, mapped))
                        fields[name] = mapped;
                    continue;
                }

                if (!MetaFields.TryGetValue(key, out var target) || definition.Field(target) is not { } field
                    || !canEditAdvanced && SeoFields.Advanced.Contains(target, StringComparer.Ordinal))
                {
                    unsupported = true;
                    continue;
                }
                if (!TryConvert(field, value, site.Current, out var converted))
                {
                    invalid = true;
                    break;
                }
                supported = true;
                if (!current.Fields.TryGetValue(target, out var previous) || !JsonElement.DeepEquals(previous, converted))
                    fields[target] = converted;
            }
            if (invalid || !supported)
            {
                AddFingerprint(fingerprint, invalid ? "invalid" : "unsupported");
                report.Skip(title, invalid ? "This item has an invalid Yoast metadata value."
                    : hasMappingWarning ? null : "No supported or editable Yoast metadata was found.");
                continue;
            }

            report.MatchCount++;
            AddFingerprint(fingerprint, fields.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var (key, value) in fields)
            {
                AddFingerprint(fingerprint, key);
                AddFingerprint(fingerprint, value.GetRawText());
            }
            if (fields.Count == 0)
            {
                report.Note(title, "The SEO fields already match.");
                continue;
            }

            report.Note(title, unsupported ? "Supported SEO fields will be updated. Other metadata will be skipped." : "SEO fields will be updated.");
            plan.Add(new ContentChange(current.Id, current.Uid, current.Version, current.Type, current.Slug, title, fields));
        }
        return plan;
    }

    private async Task<JsonElement?> MapPrimaryAsync(Dictionary<(string Taxonomy, long Id), string?> definitions,
        SourceItem item, Content current, string taxonomy, string value, TransferReport report, IncrementalHash fingerprint, CancellationToken ct)
    {
        var raw = value.Trim();
        if (raw.Length == 0 || raw == "0")
            return JsonSerializer.SerializeToElement(null, SeoTransferJson.Default.String);
        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
        {
            report.Warn(item.Title, "The WordPress primary term ID is invalid.");
            return null;
        }
        if (definitions.GetValueOrDefault((taxonomy, id)) is not { } sourceSlug)
        {
            report.Warn(item.Title, "This primary term has no unambiguous definition in the WordPress export.");
            return null;
        }
        var decoded = DecodeTermSlug(sourceSlug);
        if (!item.Terms.Contains((taxonomy, decoded)))
        {
            report.Warn(item.Title, "This WordPress primary term is not assigned to the source item.");
            return null;
        }

        var term = await terms.FindAsync(taxonomy, sourceSlug, ct);
        if (term?.Slug != sourceSlug)
            term = decoded != sourceSlug ? await terms.FindAsync(taxonomy, decoded, ct) : null;
        if (term is null || term.Taxonomy != taxonomy || term.Slug != sourceSlug && term.Slug != decoded
            || !current.Terms.TryGetValue(taxonomy, out var assigned) || !assigned.Contains(term.Id))
        {
            report.Warn(item.Title, "The matching primary term is not assigned to the local content.");
            return null;
        }
        AddFingerprint(fingerprint, term.Uid.ToString("D", CultureInfo.InvariantCulture));
        AddFingerprint(fingerprint, term.Version.ToString(CultureInfo.InvariantCulture));
        return JsonSerializer.SerializeToElement(term.Id, SeoTransferJson.Default.Int64);
    }

    /// <summary>整站迁移的新文章借用同一套 Yoast 私有字段转换，直接随正文保存。</summary>
    internal static async ValueTask<IReadOnlyDictionary<string, JsonElement>> ImportSiteFieldsAsync(
        IReadOnlyDictionary<string, JsonElement> fields, WxrContentFieldsContext import, HookContext context)
    {
        var metadata = import.Metadata.Where(static row => row.Key.StartsWith(MetaPrefix, StringComparison.Ordinal))
            .GroupBy(static row => row.Key[MetaPrefix.Length..], StringComparer.Ordinal).ToArray();
        if (metadata.Length == 0 || import.Type.Field(SeoFields.Title) is null)
            return fields;

        var services = context.Services;
        var localizer = services.GetRequiredService<IStringLocalizerFactory>().Create(SeoToolsPlugin.Id, "");
        var settings = await services.GetRequiredService<SeoStore>().GetAsync(context.CancellationToken);
        var advanced = await SeoToolsPlugin.CanEditAdvancedAsync(context, settings);
        var site = services.GetRequiredService<ISiteInfo>().Current;
        var primary = SeoPrimaryTerms.FieldsFor(import.Type, services.GetRequiredService<ITaxonomyRegistry>());
        var converted = new Dictionary<string, JsonElement>(fields, StringComparer.Ordinal);
        foreach (var group in metadata)
        {
            var taxonomy = group.Key.StartsWith(PrimaryPrefix, StringComparison.Ordinal) ? group.Key[PrimaryPrefix.Length..] : null;
            var target = taxonomy is null ? MetaFields.GetValueOrDefault(group.Key) : primary.GetValueOrDefault(taxonomy);
            if (target is null || import.Type.Field(target) is not { } field || converted.ContainsKey(target))
                continue;
            var label = MetaPrefix + group.Key;
            if (!advanced && SeoFields.Advanced.Contains(target, StringComparer.Ordinal))
            {
                import.ReportProblem(localizer["You do not have permission to import this advanced SEO field: {0}.", label].Value);
                continue;
            }
            var values = group.Select(static row => row.Value.Trim()).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            var value = values[0];
            if (values.Length > 1)
            {
                import.ReportProblem(localizer["The WordPress export contains conflicting values for {0}.", label].Value);
                continue;
            }
            if (taxonomy is null)
            {
                if (TryConvert(field, value, site, out var result))
                    converted[target] = result;
                else
                    import.ReportProblem(localizer["The WordPress export contains an invalid value for {0}.", label].Value);
            }
            else if (value.Length > 0 && value != "0")
            {
                if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && import.MapAssignedTermId(taxonomy, id) is { } term)
                    converted[target] = JsonSerializer.SerializeToElement(term, SeoTransferJson.Default.Int64);
                else
                    import.ReportProblem(localizer["The WordPress primary term cannot be mapped to an assigned local term: {0}.", taxonomy].Value);
            }
        }
        return converted;
    }

    private static bool TryConvert(FieldDefinition field, string value, SiteInfo site, out JsonElement result)
    {
        result = default;
        value = value.Trim();
        if (value.Any(static c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            return false;

        switch (field.Name)
        {
            case SeoFields.Index:
                return StringValue(value switch { "" or "0" => "inherit", "1" => "noindex", "2" => "index", _ => null }, out result);
            case SeoFields.Follow:
                return StringValue(value switch { "" or "0" => "follow", "1" => "nofollow", _ => null }, out result);
            case SeoFields.Robots:
                var directives = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (directives.Any(directive => !SeoFields.Directives.Contains(directive, StringComparer.Ordinal)))
                    return false;
                result = JsonSerializer.SerializeToElement(directives.Distinct(StringComparer.Ordinal).ToArray(), SeoTransferJson.Default.StringArray);
                return true;
            case SeoFields.Cornerstone:
                if (ParseFlag(value) is not { } cornerstone)
                    return false;
                result = JsonSerializer.SerializeToElement(cornerstone, SeoTransferJson.Default.Boolean);
                return true;
            case SeoFields.PageType:
                return StringValue(value.Length == 0 ? "inherit" : SeoFields.Pages.Contains(value, StringComparer.Ordinal) ? value : null, out result);
            case SeoFields.ArticleType:
                return StringValue(value.Length == 0 ? "inherit" : SeoFields.Articles.Contains(value, StringComparer.Ordinal) ? value : null, out result);
            case SeoFields.Canonical:
            case SeoFields.OpenGraphImage:
            case SeoFields.TwitterImage:
                if (value.Length > 0 && SeoText.Url(site, value) is null)
                    return false;
                break;
        }
        if (field.Setting("maxLength") is { ValueKind: JsonValueKind.Number } limit && limit.TryGetInt32(out var max) && value.Length > max)
            return false;
        return StringValue(value, out result);
    }

    private static bool StringValue(string? value, out JsonElement result)
    {
        result = value is null ? default : JsonSerializer.SerializeToElement(value, SeoTransferJson.Default.String);
        return value is not null;
    }

    private async Task ApplyContentAsync(List<ContentChange> plan, TransferReport report, CancellationToken ct)
    {
        report.ClearPlannedNotes();
        foreach (var item in plan)
        {
            var current = await contents.GetAsync(item.Id, ct);
            if (current is null || current.Uid != item.Uid || current.Version != item.Version || current.Type != item.Type || current.Slug != item.Slug)
            {
                report.Fail(item.Title, "This content changed after preview. Its SEO fields were left unchanged.");
                continue;
            }
            if (!await authorizer.CanAsync(currentUser.Principal, ContentOperation.Edit, current, ct))
            {
                report.Fail(item.Title, "You do not have permission to edit this content.");
                continue;
            }

            var fields = new Dictionary<string, JsonElement>(current.Fields, StringComparer.Ordinal);
            foreach (var (key, value) in item.Fields)
            {
                if (value.ValueKind == JsonValueKind.Null)
                    fields.Remove(key);
                else
                    fields[key] = value;
            }
            var draft = current.ToDraft() with
            {
                Fields = fields,
                // 只保留已存正文及样式，不读取导出文件中的正文。
                AllowUnfilteredHtml = true,
                AllowCustomCss = true,
            };
            try
            {
                var saved = await contents.SaveAsync(draft, ct);
                if (saved.Vetoed)
                {
                    var reason = saved.Messages.Count > 0 ? SeoText.Plain(saved.Messages[0]) : null;
                    report.Fail(item.Title, reason ?? "The site rejected this metadata update.");
                    continue;
                }
                report.AppliedCount++;
                report.Note(item.Title, "SEO fields were updated.");
            }
            catch (ContentConflictException)
            {
                report.Fail(item.Title, "This content changed after preview. Its SEO fields were left unchanged.");
            }
            catch (ContentNotFoundException)
            {
                report.Fail(item.Title, "The matching content no longer exists.");
            }
            catch (ContentException)
            {
                report.Fail(item.Title, "The site rejected this metadata update.");
            }
        }
    }

    private static WxrSource ReadWxr(string input)
    {
        try
        {
            using var text = new StringReader(input.TrimStart('\uFEFF'));
            using var reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = SourceLimit,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            });
            var root = XDocument.Load(reader).Root;
            if (root is null || root.Name != "rss" || root.Element("channel") is not { } channel)
                throw new InvalidDataException("The file is not a supported WordPress WXR export.");

            var version = channel.Elements().FirstOrDefault(static child => child.Name.LocalName == "wxr_version");
            var ns = version?.Name.Namespace;
            if (version is null || ns is null || version.Value is not ("1.0" or "1.1" or "1.2")
                || ns.NamespaceName != $"http://wordpress.org/export/{version.Value}/" && ns.NamespaceName != $"https://wordpress.org/export/{version.Value}/")
            {
                throw new InvalidDataException("Use a WordPress WXR export with a supported WordPress namespace.");
            }

            var terms = ReadWxrTerms(channel, ns);
            var result = new List<SourceItem>();
            foreach (var item in channel.Elements("item"))
            {
                var type = item.Element(ns + "post_type")?.Value ?? "";
                var slug = item.Element(ns + "post_name")?.Value ?? "";
                var title = SeoText.Plain(item.Element("title")?.Value) ?? SeoText.Plain(slug) ?? "WordPress item";
                if (title.Length > 150)
                    title = title[..150];

                var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var meta in item.Elements(ns + "postmeta"))
                {
                    var key = meta.Element(ns + "meta_key")?.Value;
                    if (key is not null && key.StartsWith(MetaPrefix, StringComparison.Ordinal) && meta.Element(ns + "meta_value") is { } value)
                    {
                        var name = key[MetaPrefix.Length..];
                        if (!metadata.TryAdd(name, value.Value) && name.StartsWith(PrimaryPrefix, StringComparison.Ordinal) && metadata[name] != value.Value)
                            metadata[name] = "?";
                    }
                }
                var assigned = item.Elements("category")
                    .Select(static category => (Taxonomy: (string?)category.Attribute("domain") ?? "", Slug: DecodeTermSlug((string?)category.Attribute("nicename") ?? "")))
                    .Where(static term => term.Taxonomy.Length > 0 && term.Slug.Length > 0).ToHashSet();
                result.Add(new SourceItem(type, slug, title, metadata, assigned));
            }
            return new WxrSource(result, terms);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("The WordPress WXR export is invalid.", error);
        }
    }

    private static Dictionary<(string Taxonomy, long Id), string?> ReadWxrTerms(XElement channel, XNamespace ns)
    {
        var terms = new Dictionary<(string Taxonomy, long Id), string?>();
        foreach (var entry in channel.Elements())
        {
            var (taxonomy, slug) = entry.Name == ns + "category" ? ("category", entry.Element(ns + "category_nicename")?.Value.Trim())
                : entry.Name == ns + "term" ? (entry.Element(ns + "term_taxonomy")?.Value.Trim(), entry.Element(ns + "term_slug")?.Value.Trim())
                : (null, null);
            if (string.IsNullOrEmpty(taxonomy) || string.IsNullOrEmpty(slug)
                || !long.TryParse(entry.Element(ns + "term_id")?.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                continue;
            }
            var key = (taxonomy, id);
            if (!terms.TryAdd(key, slug) && (terms[key] is not { } prior || DecodeTermSlug(prior) != DecodeTermSlug(slug)))
            {
                terms[key] = null;
            }
        }
        return terms;
    }

    private static string DecodeTermSlug(string slug) => Uri.UnescapeDataString(slug.Trim()).Normalize(NormalizationForm.FormC);

    private static bool? ParseFlag(string value) => value.ToLowerInvariant() switch
    {
        "1" or "true" or "on" or "yes" => true,
        "" or "0" or "false" or "off" or "no" => false,
        _ => null,
    };

    private static bool ValidToken(IDataProtector protector, string token, string version)
    {
        if (token.Length > 2048)
            return false;
        try
        {
            return string.Equals(protector.Unprotect(token), version, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return false;
        }
    }

    private static void AddFingerprint(IncrementalHash digest, string value)
    {
        digest.AppendData(Encoding.UTF8.GetBytes(value));
        digest.AppendData([0]);
    }

    private sealed record WxrSource(List<SourceItem> Items, Dictionary<(string Taxonomy, long Id), string?> Terms);
    private sealed record SourceItem(string Type, string Slug, string Title, Dictionary<string, string> Metadata,
        HashSet<(string Taxonomy, string Slug)> Terms);

    private sealed record ContentChange(long Id, Guid Uid, int Version, string Type, string Slug, string Title, Dictionary<string, JsonElement> Fields);

    private sealed class TransferReport
    {
        public bool SettingsChanged { get; set; }
        public int MatchCount { get; set; }
        public int AppliedCount { get; set; }
        public List<(string Title, string Message)> Examples { get; } = [];
        private readonly List<(string Title, string Message)> _problems = [];
        private int _skipped;
        private int _failed;

        public void Note(string title, string message)
        {
            if (Examples.Count < MaxExamples)
                Examples.Add((title, message));
        }

        public void Skip(string title, string? message, int count = 1)
        {
            _skipped += count;
            if (message is not null)
                Problem(title, message);
        }

        public void Fail(string title, string message)
        {
            _failed++;
            Problem(title, message);
        }

        public void Warn(string title, string message) => Problem(title, message);

        private void Problem(string title, string message)
        {
            if (_problems.Count < MaxExamples)
                _problems.Add((title, message));
        }

        public void ClearPlannedNotes() => Examples.Clear();

        public JsonObject Result(string? token)
        {
            var examples = new JsonArray();
            foreach (var (title, message) in _problems.Concat(Examples).Take(MaxExamples))
                examples.Add(new JsonObject { ["title"] = title, ["message"] = message });
            return new JsonObject
            {
                ["settingsChanged"] = SettingsChanged,
                ["matchCount"] = MatchCount,
                ["skippedCount"] = _skipped + _failed,
                ["appliedCount"] = AppliedCount,
                ["failedCount"] = _failed,
                ["examples"] = examples,
                ["token"] = token,
            };
        }
    }

    private sealed class YoastIni
    {
        private readonly Dictionary<(string Group, string Key), List<string>> _values = [];
        private readonly HashSet<(string Group, string Key)> _read = [];

        public int UnusedCount => _values.Count - _read.Count;

        public string? Read(string group, string key) => ReadList(group, key)?[^1];

        public List<string>? ReadList(string group, string key)
        {
            if (!_values.TryGetValue((group, key), out var values))
                return null;

            _read.Add((group, key));
            return values;
        }

        public void Unread(string group, string key) => _read.Remove((group, key));

        public string? Option(string group, string key, string[] supported)
        {
            var value = Read(group, key);
            if (value is null || supported.Contains(value, StringComparer.Ordinal))
                return value;

            Unread(group, key);
            return null;
        }

        public bool? Flag(string group, string key)
        {
            var value = Read(group, key);
            if (value is null)
                return null;
            return ParseFlag(value) ?? throw new InvalidDataException("A Yoast settings switch has an invalid value.");
        }

        public static YoastIni Parse(string content)
        {
            var parsed = new YoastIni();
            var knownGroup = false;
            string? group = null;
            using var input = new StringReader(content.TrimStart('\uFEFF'));
            while (input.ReadLine() is { } raw)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] is ';' or '#')
                    continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    group = line[1..^1].Trim();
                    knownGroup |= group is "wpseo" or "wpseo_titles" or "wpseo_social" or "wpseo_llmstxt";
                    continue;
                }
                var equals = line.IndexOf('=');
                if (group is null || equals < 1)
                    throw new InvalidDataException("Use an INI settings export from Yoast SEO.");

                var key = line[..equals].Trim();
                var value = line[(equals + 1)..].Trim();
                if (value.StartsWith('"'))
                    value = QuotedValue(input, value);
                if (!parsed._values.TryGetValue((group, key), out var values))
                    parsed._values[(group, key)] = values = [];
                values.Add(value);
            }
            if (!knownGroup || parsed._values.Count == 0)
                throw new InvalidDataException("No exported Yoast SEO settings were found.");
            return parsed;
        }

        private static string QuotedValue(StringReader input, string value)
        {
            var joined = new StringBuilder(value[1..]);
            // Yoast 导出直接用双引号包裹字符串，可能包含多行 RSS 模板。
            while (joined.Length == 0 || joined[^1] != '"')
            {
                if (input.ReadLine() is not { } next)
                    throw new InvalidDataException("A quoted Yoast setting is incomplete.");
                joined.Append('\n').Append(next.TrimEnd());
            }
            return joined.ToString(0, joined.Length - 1);
        }
    }
}

/// <summary>预览令牌或保存的版本已经过期。</summary>
internal sealed class SeoTransferConflictException(string message) : Exception(message);

[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(long))]
internal sealed partial class SeoTransferJson : JsonSerializerContext;
