using System.Globalization;
using System.Text.Json;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>按站点保存 SEO 配置，并对并发覆盖使用同一把跨实例锁。</summary>
internal sealed class SeoStore(ISettingStore store, ISiteInfo site, IDistributedLock locks, IUserDirectory users)
{
    private Task<SeoSettings>? _read;

    public Task<SeoSettings> GetAsync(CancellationToken cancellationToken) => _read ??= ReadAsync(cancellationToken);

    public async Task<SeoSettings?> SaveAsync(SeoSettings settings, CancellationToken cancellationToken)
    {
        Validate(settings);
        await using var lease = await locks.AcquireAsync(SeoToolsPlugin.Id + ":settings", cancellationToken);
        var current = await ReadAsync(cancellationToken);
        if (current.Version != settings.Version)
            return null;
        if (settings.RepresentativeUserId is { } id && id != current.RepresentativeUserId
            && await users.GetAsync(id, cancellationToken) is null)
        {
            throw new InvalidDataException("Select an existing user as the site representative.");
        }

        settings.Version = checked(current.Version + 1);
        var value = JsonSerializer.SerializeToElement(settings, SeoJson.Default.SeoSettings);
        await store.SaveAsync(SeoToolsPlugin.Id, value, SeoToolsPlugin.Id, cancellationToken);
        _read = Task.FromResult(settings);
        return settings;
    }

    internal async Task<SeoSettings> ReadAsync(CancellationToken cancellationToken)
    {
        if (await store.GetAsync(SeoToolsPlugin.Id, SeoJson.Default.SeoSettings, cancellationToken) is { } settings)
            return settings;

        // 初装沿用已经设置的站点默认值，停用或卸载后内置模块仍可独立工作。
        var initial = new SeoSettings();
        if (await store.GetAsync("netpress.seo", cancellationToken) is { ValueKind: JsonValueKind.Object } previous)
        {
            initial.Features.OpenGraph = ReadBoolean(previous, "openGraph", true);
            initial.Features.Twitter = initial.Features.OpenGraph;
            initial.Features.Schema = ReadBoolean(previous, "structuredData", true);
            initial.DefaultImage = ReadText(previous, "defaultImage");
            initial.TwitterSite = ReadText(previous, "twitterSite");
            initial.NoIndexPaged = ReadBoolean(previous, "noIndexPaged", false);
        }
        return initial;
    }

    public void Validate(SeoSettings settings)
    {
        if (settings.Features is null || settings.Home is null || settings.Author is null || settings.Date is null
            || settings.Search is null || settings.NotFound is null || settings.Media is null || settings.ContentTypes is null
            || settings.Taxonomies is null || settings.Profiles is null || settings.Verification is null || settings.LlmsPages is null)
        {
            throw new InvalidDataException("The settings are incomplete.");
        }

        if (settings.Representation is not ("organization" or "person") || settings.LlmsMode is not ("off" or "auto" or "manual")
            || settings.ContentTypes.Count > 100 || settings.Taxonomies.Count > 100 || settings.Profiles.Length > 20 || settings.LlmsPages.Length > 100
            || settings.RepresentativeUserId is <= 0 || settings.LlmsPages.Any(static id => id <= 0))
        {
            throw new InvalidDataException("One or more SEO settings are invalid.");
        }

        foreach (var rule in new[] { settings.Home, settings.Author, settings.Date, settings.Search, settings.NotFound, settings.Media }
            .Concat(settings.ContentTypes.Values).Concat(settings.Taxonomies.Values))
        {
            if (rule is null || !SeoFields.Pages.Contains(rule.PageType, StringComparer.Ordinal) || !SeoFields.Articles.Contains(rule.ArticleType, StringComparer.Ordinal))
                throw new InvalidDataException("Select a valid schema type.");
            Text(rule.Title, 1000);
            Text(rule.Description, 1000);
            Text(rule.Keywords, 1000);
            Text(rule.SocialTitle, 300);
            Text(rule.SocialDescription, 1000);
            Link(rule.SocialImage);
        }

        Text(settings.SiteName, 150);
        Text(settings.AlternateName, 150);
        Text(settings.DisplayName, 150);
        Text(settings.Separator, 8);
        Text(settings.TwitterSite, 50);
        Text(settings.BreadcrumbHome, 150);
        Text(settings.BreadcrumbPrefix, 150);
        Text(settings.BreadcrumbArchivePrefix, 150);
        Text(settings.BreadcrumbSearchPrefix, 150);
        Text(settings.BreadcrumbNotFound, 150);
        Text(settings.BreadcrumbSeparator, 16);
        Text(settings.BreadcrumbTaxonomy, 60);
        Text(settings.RssBefore, 4000);
        Text(settings.RssAfter, 4000);
        Link(settings.Logo);
        Link(settings.RepresentativeImage);
        Link(settings.DefaultImage);
        foreach (var profile in settings.Profiles)
            Link(profile);
        foreach (var (key, value) in settings.Verification)
        {
            if (!SeoText.VerificationTags.ContainsKey(key) || value is null || value.Any(static c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '=' or '+' or '/' or '.')))
                throw new InvalidDataException("Use the verification code from the provider.");
            Text(value, 500);
        }

        Text(settings.RobotsRules, 10000);
        foreach (var line in settings.RobotsRules.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('#'))
                continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 1 || !ValidRobotsDirective(line[..colon].Trim(), line[(colon + 1)..].Split('#', 2)[0].Trim())
                || line.Any(static c => char.IsControl(c) && c != '\t'))
            {
                throw new InvalidDataException("Enter valid robots.txt directives, one per line.");
            }
        }

        settings.LlmsPages = [.. settings.LlmsPages.Distinct()];
        settings.Search.Index = false;
        settings.NotFound.Index = false;
        settings.Profiles = [.. settings.Profiles.Select(static url => url.Trim()).Where(static url => url.Length > 0).Distinct(StringComparer.Ordinal)];
    }

    private bool ValidRobotsDirective(string directive, string value) => directive.ToLowerInvariant() switch
    {
        "user-agent" => value.Length > 0,
        "allow" or "disallow" => value.Length == 0 || value.StartsWith('/'),
        "sitemap" => SeoText.Url(site.Current, value) is not null,
        "crawl-delay" => decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _),
        _ => false,
    };

    private void Link(string? value)
    {
        Text(value, 2048);
        if (value!.Trim().Length > 0 && SeoText.Url(site.Current, value) is null)
            throw new InvalidDataException("Enter a valid HTTP, HTTPS or site-relative URL.");
    }

    private static void Text(string? text, int maximum)
    {
        if (text is null || text.Length > maximum || text.Any(static c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("One or more SEO settings are invalid.");
    }

    private static bool ReadBoolean(JsonElement data, string name, bool fallback) => data.TryGetProperty(name, out var value) && value.ValueKind is (JsonValueKind.True or JsonValueKind.False) ? value.GetBoolean() : fallback;

    private static string ReadText(JsonElement data, string name) => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
