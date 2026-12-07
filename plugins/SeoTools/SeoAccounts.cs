using System.Globalization;
using NetPress.Documents;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>本站用户的私人分析偏好和单独授权编辑的公开作者设置。</summary>
internal sealed class SeoAccounts(IDocumentStore<SeoAccountDocument> documents, IUserDirectory users, IDistributedLock locks,
    TimeProvider clock)
{
    private const string Collection = "accounts";

    public async Task<SeoAccountDocument> ReadAsync(long id, CancellationToken cancellationToken) =>
        await documents.GetAsync(Collection, Key(id), cancellationToken) ?? new SeoAccountDocument();

    public async ValueTask<SeoFeatures> VisibleFeaturesAsync(SeoFeatures features, ICurrentUser user, CancellationToken cancellationToken) =>
        user.Id is { } id ? features.WithPreferences((await ReadAsync(id, cancellationToken)).Preferences) : features;

    public async Task<SeoAnalysisPreferences?> SavePreferencesAsync(long id, SeoAnalysisPreferences preferences, CancellationToken cancellationToken)
    {
        await using var lease = await locks.AcquireAsync(Lock(id), cancellationToken);
        var current = await ReadAsync(id, cancellationToken);
        if (current.Preferences.Version != preferences.Version || await users.GetAsync(id, cancellationToken) is null)
            return null;
        preferences.Version = checked(current.Preferences.Version + 1);
        current.Preferences = preferences;
        await documents.SaveAsync(Collection, Key(id), current, cancellationToken);
        return preferences;
    }

    public async Task<SeoAuthorProfile?> SaveAuthorAsync(long id, SeoAuthorProfile profile, CancellationToken cancellationToken)
    {
        await using var lease = await locks.AcquireAsync(Lock(id), cancellationToken);
        var current = await ReadAsync(id, cancellationToken);
        if (current.Author.Version != profile.Version || await users.GetAsync(id, cancellationToken) is null)
            return null;
        profile.Version = checked(current.Author.Version + 1);
        profile.UpdatedAt = clock.GetUtcNow();
        profile.Social ??= current.Author.Social;
        current.Author = profile;
        await documents.SaveAsync(Collection, Key(id), current, cancellationToken);
        return profile;
    }

    public async Task<SeoAuthorSocial?> SaveSocialAsync(long id, SeoAuthorSocial social, CancellationToken cancellationToken)
    {
        await using var lease = await locks.AcquireAsync(Lock(id), cancellationToken);
        var current = await ReadAsync(id, cancellationToken);
        if (current.Author.Version != social.Version || await users.GetAsync(id, cancellationToken) is null)
            return null;
        social.Version = checked(current.Author.Version + 1);
        current.Author.Version = social.Version;
        current.Author.Social = social.Social;
        current.Author.UpdatedAt = clock.GetUtcNow();
        await documents.SaveAsync(Collection, Key(id), current, cancellationToken);
        return social;
    }

    public async ValueTask DeleteAsync(long id, CancellationToken cancellationToken)
    {
        await using var lease = await locks.AcquireAsync(Lock(id), cancellationToken);
        await documents.DeleteAsync(Collection, Key(id), cancellationToken);
    }

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static string Lock(long id) => $"{SeoToolsPlugin.Id}:{Collection}:{Key(id)}";
}

internal sealed class SeoAccountDocument
{
    public SeoAnalysisPreferences Preferences { get; set; } = new();
    public SeoAuthorProfile Author { get; set; } = new();
}

internal sealed class SeoAnalysisPreferences
{
    public int Version { get; set; }
    public bool DisableSeo { get; set; }
    public bool DisableReadability { get; set; }
    public bool DisableInclusiveLanguage { get; set; }
}

internal sealed class SeoPreferencePage
{
    public SeoAnalysisPreferences Preferences { get; set; } = new();
    public bool SeoAnalysis { get; set; }
    public bool Readability { get; set; }
    public bool InclusiveLanguage { get; set; }
}

internal sealed class SeoAuthorProfile
{
    public int Version { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Keywords { get; set; } = "";
    public bool NoIndex { get; set; }
    public string Pronouns { get; set; } = "";
    public string[] Profiles { get; set; } = [];
    public Dictionary<string, string>? Social { get; set; }
}

internal sealed class SeoAuthorSocial
{
    public int Version { get; set; }
    public Dictionary<string, string> Social { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class SeoAuthorEntry
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? ArchiveUrl { get; set; }
    public SeoAuthorProfile Settings { get; set; } = new();
}

internal sealed class SeoAuthorDirectory
{
    public SeoAuthorChoice[] Items { get; set; } = [];
    public int Page { get; set; }
    public int TotalPages { get; set; }
}

internal sealed class SeoAuthorChoice
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
}
