using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Data;

/// <summary><see cref="ISiteOptions"/>：四组设置各占一个设置键的 JSON 对象；读时缺的属性取缺省，存时只改已知属性。</summary>
public sealed class SiteOptionsStore : ISiteOptions
{
    private readonly ISettingStore _settings;

    /// <summary>创建。</summary>
    /// <param name="settings">设置存储。</param>
    public SiteOptionsStore(ISettingStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<ReadingSettings> ReadingAsync(CancellationToken cancellationToken = default)
    {
        var json = await ReadAsync(ReadingSettings.Key, SiteOptionsJsonContext.Default.ReadingJson, cancellationToken);
        var defaults = new ReadingSettings();
        return json is null ? defaults : new ReadingSettings
        {
            FrontPage = string.Equals(json.FrontPage, "page", StringComparison.OrdinalIgnoreCase) ? FrontPageMode.Page : FrontPageMode.Posts,
            FrontPageId = json.FrontPageId is > 0 ? json.FrontPageId : null,
            PostsPageId = json.PostsPageId is > 0 ? json.PostsPageId : null,
            PostsPerPage = json.PostsPerPage is >= 1 and <= 200 ? json.PostsPerPage.Value : defaults.PostsPerPage,
            SearchEngineVisible = json.SearchEngineVisible ?? defaults.SearchEngineVisible,
        };
    }

    /// <inheritdoc />
    public Task SaveReadingAsync(ReadingSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return WriteAsync(ReadingSettings.Key, node =>
        {
            node["frontPage"] = settings.FrontPage == FrontPageMode.Page ? "page" : "posts";
            node["frontPageId"] = settings.FrontPageId;
            node["postsPageId"] = settings.PostsPageId;
            node["postsPerPage"] = settings.PostsPerPage;
            node["searchEngineVisible"] = settings.SearchEngineVisible;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DiscussionSettings> DiscussionAsync(CancellationToken cancellationToken = default)
    {
        var json = await ReadAsync(DiscussionSettings.Key, SiteOptionsJsonContext.Default.DiscussionJson, cancellationToken);
        var d = new DiscussionSettings();
        return json is null ? d : new DiscussionSettings
        {
            AllowComments = json.AllowComments ?? d.AllowComments,
            RequireNameEmail = json.RequireNameEmail ?? d.RequireNameEmail,
            RequireLogin = json.RequireLogin ?? d.RequireLogin,
            ShowCommentCookiesOptIn = json.ShowCommentCookiesOptIn ?? d.ShowCommentCookiesOptIn,
            AutoCloseDays = json.AutoCloseDays is >= 0 ? json.AutoCloseDays.Value : d.AutoCloseDays,
            ThreadDepth = json.ThreadDepth is >= 1 and <= 10 ? json.ThreadDepth.Value : d.ThreadDepth,
            Threaded = json.Threaded ?? d.Threaded,
            Paginate = json.Paginate ?? d.Paginate,
            CommentsPerPage = json.CommentsPerPage is >= 1 and <= 500 ? json.CommentsPerPage.Value : d.CommentsPerPage,
            DefaultLastPage = json.DefaultLastPage ?? d.DefaultLastPage,
            NewestFirst = json.NewestFirst ?? d.NewestFirst,
            ModerateAll = json.ModerateAll ?? d.ModerateAll,
            ApproveKnown = json.ApproveKnown ?? d.ApproveKnown,
            MaxLinks = json.MaxLinks is >= 0 ? json.MaxLinks.Value : d.MaxLinks,
            ModerationKeys = Clean(json.ModerationKeys),
            Blocklist = Clean(json.Blocklist),
            ShowAvatars = json.ShowAvatars ?? d.ShowAvatars,
            AvatarRating = json.AvatarRating is { } rating && GravatarUrl.IsRating(rating) ? rating : d.AvatarRating,
            AvatarDefault = json.AvatarDefault is { } avatar && GravatarUrl.IsDefault(avatar) ? avatar : d.AvatarDefault,
            NotifyAuthor = json.NotifyAuthor ?? d.NotifyAuthor,
            NotifyModeration = json.NotifyModeration ?? d.NotifyModeration,
        };
    }

    /// <inheritdoc />
    public Task SaveDiscussionAsync(DiscussionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return WriteAsync(DiscussionSettings.Key, node =>
        {
            node["allowComments"] = settings.AllowComments;
            node["requireNameEmail"] = settings.RequireNameEmail;
            node["requireLogin"] = settings.RequireLogin;
            node["showCommentCookiesOptIn"] = settings.ShowCommentCookiesOptIn;
            node["autoCloseDays"] = settings.AutoCloseDays;
            node["threadDepth"] = settings.ThreadDepth;
            node["threaded"] = settings.Threaded;
            node["paginate"] = settings.Paginate;
            node["commentsPerPage"] = settings.CommentsPerPage;
            node["defaultLastPage"] = settings.DefaultLastPage;
            node["newestFirst"] = settings.NewestFirst;
            node["moderateAll"] = settings.ModerateAll;
            node["approveKnown"] = settings.ApproveKnown;
            node["maxLinks"] = settings.MaxLinks;
            node["moderationKeys"] = new JsonArray([.. Clean(settings.ModerationKeys).Select(static k => JsonValue.Create(k))]);
            node["blocklist"] = new JsonArray([.. Clean(settings.Blocklist).Select(static k => JsonValue.Create(k))]);
            node["showAvatars"] = settings.ShowAvatars;
            node["avatarRating"] = settings.AvatarRating;
            node["avatarDefault"] = settings.AvatarDefault;
            node["notifyAuthor"] = settings.NotifyAuthor;
            node["notifyModeration"] = settings.NotifyModeration;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<MediaSettings> MediaAsync(CancellationToken cancellationToken = default)
    {
        var json = await ReadAsync(MediaSettings.Key, SiteOptionsJsonContext.Default.MediaJson, cancellationToken);
        var d = new MediaSettings();
        return json is null ? d : new MediaSettings
        {
            ThumbnailWidth = Size(json.ThumbnailWidth, d.ThumbnailWidth),
            ThumbnailHeight = Size(json.ThumbnailHeight, d.ThumbnailHeight),
            ThumbnailCrop = json.ThumbnailCrop ?? d.ThumbnailCrop,
            MediumWidth = Size(json.MediumWidth, d.MediumWidth),
            MediumHeight = Size(json.MediumHeight, d.MediumHeight),
            LargeWidth = Size(json.LargeWidth, d.LargeWidth),
            LargeHeight = Size(json.LargeHeight, d.LargeHeight),
            OrganizeByDate = json.OrganizeByDate ?? d.OrganizeByDate,
            AttachmentPagesEnabled = json.AttachmentPagesEnabled ?? d.AttachmentPagesEnabled,
            ImageDefaultAlign = string.IsNullOrWhiteSpace(json.ImageDefaultAlign) ? d.ImageDefaultAlign : json.ImageDefaultAlign,
            ImageDefaultLink = string.IsNullOrWhiteSpace(json.ImageDefaultLink) ? d.ImageDefaultLink : json.ImageDefaultLink,
            ImageDefaultSize = string.IsNullOrWhiteSpace(json.ImageDefaultSize) ? d.ImageDefaultSize : json.ImageDefaultSize,
        };
    }

    /// <inheritdoc />
    public Task SaveMediaAsync(MediaSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return WriteAsync(MediaSettings.Key, node =>
        {
            node["thumbnailWidth"] = settings.ThumbnailWidth;
            node["thumbnailHeight"] = settings.ThumbnailHeight;
            node["thumbnailCrop"] = settings.ThumbnailCrop;
            node["mediumWidth"] = settings.MediumWidth;
            node["mediumHeight"] = settings.MediumHeight;
            node["largeWidth"] = settings.LargeWidth;
            node["largeHeight"] = settings.LargeHeight;
            node["organizeByDate"] = settings.OrganizeByDate;
            node["attachmentPagesEnabled"] = settings.AttachmentPagesEnabled;
            node["imageDefaultAlign"] = settings.ImageDefaultAlign;
            node["imageDefaultLink"] = settings.ImageDefaultLink;
            node["imageDefaultSize"] = settings.ImageDefaultSize;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PrivacySettings> PrivacyAsync(CancellationToken cancellationToken = default)
    {
        var json = await ReadAsync(PrivacySettings.Key, SiteOptionsJsonContext.Default.PrivacyJson, cancellationToken);
        return json is null ? new PrivacySettings() : new PrivacySettings { PolicyPageId = json.PolicyPageId is > 0 ? json.PolicyPageId : null };
    }

    /// <inheritdoc />
    public Task SavePrivacyAsync(PrivacySettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return WriteAsync(PrivacySettings.Key, node => node["policyPageId"] = settings.PolicyPageId, cancellationToken);
    }

    private static int Size(int? value, int fallback) => value is >= 0 and <= 10000 ? value.Value : fallback;

    private static IReadOnlyList<string> Clean(IEnumerable<string?>? values) =>
        values is null ? [] : [.. values.Where(static v => !string.IsNullOrWhiteSpace(v)).Select(static v => v!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    private async Task<T?> ReadAsync<T>(string key, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
        where T : class
    {
        var element = await _settings.GetAsync(key, cancellationToken);
        if (element is not { ValueKind: JsonValueKind.Object } value)
        {
            return null;
        }

        try
        {
            return value.Deserialize(typeInfo);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task WriteAsync(string key, Action<JsonObject> apply, CancellationToken cancellationToken)
    {
        var existing = await _settings.GetAsync(key, cancellationToken);
        var node = existing is { ValueKind: JsonValueKind.Object } value ? JsonNode.Parse(value.GetRawText()) as JsonObject ?? new JsonObject() : new JsonObject();
        apply(node);
        using var document = JsonDocument.Parse(node.ToJsonString());
        await _settings.SaveAsync(key, document.RootElement.Clone(), owner: null, cancellationToken);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ReadingJson))]
[JsonSerializable(typeof(DiscussionJson))]
[JsonSerializable(typeof(MediaJson))]
[JsonSerializable(typeof(PrivacyJson))]
internal sealed partial class SiteOptionsJsonContext : JsonSerializerContext;

internal sealed class ReadingJson
{
    public string? FrontPage { get; set; }

    public long? FrontPageId { get; set; }

    public long? PostsPageId { get; set; }

    public int? PostsPerPage { get; set; }

    public bool? SearchEngineVisible { get; set; }
}

internal sealed class DiscussionJson
{
    public bool? AllowComments { get; set; }

    public bool? RequireNameEmail { get; set; }

    public bool? RequireLogin { get; set; }
    public bool? ShowCommentCookiesOptIn { get; set; }

    public int? AutoCloseDays { get; set; }

    public int? ThreadDepth { get; set; }

    public bool? Threaded { get; set; }

    public bool? DefaultLastPage { get; set; }

    public bool? Paginate { get; set; }

    public int? CommentsPerPage { get; set; }

    public bool? NewestFirst { get; set; }

    public bool? ModerateAll { get; set; }

    public bool? ApproveKnown { get; set; }

    public int? MaxLinks { get; set; }

    public List<string?>? ModerationKeys { get; set; }

    public List<string?>? Blocklist { get; set; }

    public bool? ShowAvatars { get; set; }

    /// <summary>头像最高分级。</summary>
    public string? AvatarRating { get; set; }

    /// <summary>默认头像。</summary>
    public string? AvatarDefault { get; set; }

    public bool? NotifyAuthor { get; set; }

    public bool? NotifyModeration { get; set; }
}

internal sealed class MediaJson
{
    public bool? AttachmentPagesEnabled { get; set; }
    public int? ThumbnailWidth { get; set; }

    public int? ThumbnailHeight { get; set; }

    public bool? ThumbnailCrop { get; set; }

    public int? MediumWidth { get; set; }

    public int? MediumHeight { get; set; }

    public int? LargeWidth { get; set; }

    public int? LargeHeight { get; set; }

    public bool? OrganizeByDate { get; set; }

    public string? ImageDefaultAlign { get; set; }

    public string? ImageDefaultLink { get; set; }

    public string? ImageDefaultSize { get; set; }
}

internal sealed class PrivacyJson
{
    public long? PolicyPageId { get; set; }
}
