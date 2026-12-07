using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>账号偏好只向本人读写。作者公开设置由用户管理能力单独授权。</summary>
internal static class SeoAccountEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/preferences", ReadPreferencesAsync);
        api.MapPut("/preferences", SavePreferencesAsync);
        api.MapGet("/author-social", ReadSocialAsync);
        api.MapPut("/author-social", SaveSocialAsync);
        api.MapGet("/representatives", SearchAuthorsAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/representatives/{id:long}", ReadRepresentativeAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/authors", SearchAuthorsAsync).RequireCapability(Capabilities.UsersEdit);
        api.MapGet("/authors/{id:long}", ReadAuthorAsync).RequireCapability(Capabilities.UsersEdit);
        api.MapPut("/authors/{id:long}", SaveAuthorAsync).RequireCapability(Capabilities.UsersEdit);
    }

    private static async Task<IResult> ReadPreferencesAsync(ICurrentUser current, SeoAccounts accounts, SeoStore store, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id || await current.GetUserAsync(cancellationToken) is null)
            return CapabilityEndpointExtensions.Unauthenticated();
        var document = await accounts.ReadAsync(id, cancellationToken);
        var features = (await store.GetAsync(cancellationToken)).Features;
        return Results.Json(new SeoPreferencePage
        {
            Preferences = document.Preferences,
            SeoAnalysis = features.SeoAnalysis,
            Readability = features.Readability,
            InclusiveLanguage = features.InclusiveLanguage,
        }, SeoJson.Default.SeoPreferencePage);
    }

    private static async Task<IResult> SavePreferencesAsync(HttpContext http, ICurrentUser current, SeoAccounts accounts, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id || await current.GetUserAsync(cancellationToken) is null)
            return CapabilityEndpointExtensions.Unauthenticated();
        var request = await SeoApi.ReadAsync(http, SeoJson.Default.SeoAnalysisPreferences, 8 * 1024);
        var saved = await accounts.SavePreferencesAsync(id, request, cancellationToken);
        return saved is null ? Conflict(http) : Results.Json(saved, SeoJson.Default.SeoAnalysisPreferences);
    }

    private static async Task<IResult> SearchAuthorsAsync(string? search, int? page, IUserDirectory users, CancellationToken cancellationToken)
    {
        if (search is { Length: > 150 })
            throw new InvalidDataException("The author search term is too long.");

        var result = await users.QueryAsync(new UserQuery
        {
            PublicNameSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            Page = Math.Clamp(page ?? 1, 1, 1_000_000),
            PageSize = UserQuery.DefaultPageSize,
        }, cancellationToken);
        return Results.Json(new SeoAuthorDirectory
        {
            Items = [.. result.Items.Select(Choice)],
            Page = result.Page,
            TotalPages = Math.Max(1, (int)Math.Ceiling((double)result.Total / result.PageSize)),
        }, SeoJson.Default.SeoAuthorDirectory);
    }

    private static async Task<IResult> ReadRepresentativeAsync(long id, IUserDirectory users, CancellationToken cancellationToken) =>
        await users.GetAsync(id, cancellationToken) is { } user
            ? Results.Json(Choice(user), SeoJson.Default.SeoAuthorChoice) : Results.NotFound();

    private static SeoAuthorChoice Choice(User user) => new() { Id = user.Id, Name = user.DisplayName, Slug = user.Slug };

    private static async Task<IResult> ReadSocialAsync(ICurrentUser current, SeoAccounts accounts, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id || await current.GetUserAsync(cancellationToken) is null)
            return CapabilityEndpointExtensions.Unauthenticated();
        var profile = (await accounts.ReadAsync(id, cancellationToken)).Author;
        return Results.Json(new SeoAuthorSocial { Version = profile.Version, Social = profile.Social ?? [] }, SeoJson.Default.SeoAuthorSocial);
    }

    private static async Task<IResult> SaveSocialAsync(HttpContext http, ICurrentUser current, SeoAccounts accounts,
        ISiteInfo sites, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id || await current.GetUserAsync(cancellationToken) is null)
            return CapabilityEndpointExtensions.Unauthenticated();
        var social = await SeoApi.ReadAsync(http, SeoJson.Default.SeoAuthorSocial, 32 * 1024);
        social.Social = SeoSocial.Normalize(social.Social, sites.Current);
        var saved = await accounts.SaveSocialAsync(id, social, cancellationToken);
        return saved is null ? Conflict(http) : Results.Json(saved, SeoJson.Default.SeoAuthorSocial);
    }

    private static async Task<IResult> ReadAuthorAsync(long id, IUserDirectory users, SeoAccounts accounts, SeoStore store,
        ISiteInfo sites, IPermalinkRouter router, CancellationToken cancellationToken)
    {
        if (await users.GetAsync(id, cancellationToken) is not { } author)
            return Results.NotFound();

        var settings = await store.GetAsync(cancellationToken);
        var document = await accounts.ReadAsync(id, cancellationToken);
        return Results.Json(new SeoAuthorEntry
        {
            Id = author.Id,
            Name = author.DisplayName,
            Slug = author.Slug,
            ArchiveUrl = settings.AuthorArchive ? SeoText.Url(sites.Current, router.AuthorArchiveFor(author.Slug)) : null,
            Settings = document.Author,
        }, SeoJson.Default.SeoAuthorEntry);
    }

    private static async Task<IResult> SaveAuthorAsync(long id, HttpContext http, IUserDirectory users,
        SeoAccounts accounts, ISiteInfo sites, CancellationToken cancellationToken)
    {
        if (await users.GetAsync(id, cancellationToken) is null)
            return Results.NotFound();
        var profile = await SeoApi.ReadAsync(http, SeoJson.Default.SeoAuthorProfile, 48 * 1024);
        if (profile.Title is not { Length: <= 300 } || profile.Description is not { Length: <= 1000 }
            || profile.Keywords is not { Length: <= 300 }
            || profile.Pronouns is not { Length: <= 100 } || profile.Profiles is not { Length: <= 10 })
        {
            throw new InvalidDataException("One or more author SEO settings are invalid.");
        }
        var urls = new List<string>();
        foreach (var value in profile.Profiles)
        {
            if (value is not { Length: <= 2048 } || value.TrimStart().StartsWith('/') || SeoText.Url(sites.Current, value) is not { } url)
                throw new InvalidDataException("Enter valid absolute HTTP or HTTPS author profile URLs.");
            urls.Add(url);
        }
        profile.Title = profile.Title.Trim();
        profile.Description = profile.Description.Trim();
        profile.Keywords = profile.Keywords.Trim();
        profile.Pronouns = SeoText.Plain(profile.Pronouns) ?? "";
        profile.Profiles = [.. urls.Distinct(StringComparer.Ordinal)];
        if (profile.Social is not null)
            profile.Social = SeoSocial.Normalize(profile.Social, sites.Current);
        var saved = await accounts.SaveAuthorAsync(id, profile, cancellationToken);
        return saved is null ? Conflict(http) : Results.Json(saved, SeoJson.Default.SeoAuthorProfile);
    }

    private static IResult Conflict(HttpContext http) =>
        SeoApi.Error(http, StatusCodes.Status409Conflict, "These SEO settings changed elsewhere. Reload the page and try again.");
}
