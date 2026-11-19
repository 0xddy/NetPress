using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Settings;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 「阅读」页上的一组值（<see cref="ReadingSettings"/> 加 Feeds 模块的两行——WordPress options-reading.php 把它们放在同一页）。
/// </summary>
/// <param name="FrontPage">主页显示最新文章还是一个静态页面。</param>
/// <param name="FrontPageId">做主页的页面。</param>
/// <param name="PostsPageId">做文章页的页面。</param>
/// <param name="PostsPerPage">博客页面至多显示几篇。</param>
/// <param name="FeedItems">Feed 中显示最近几项（设置 <c>netpress.feeds</c> 的 <c>itemCount</c>）。</param>
/// <param name="FeedFullText">Feed 里给全文（否则摘要；<c>netpress.feeds</c> 的 <c>fullText</c>）。</param>
/// <param name="SearchEngineVisible">对搜索引擎可见。</param>
public sealed record ReadingInput(
    FrontPageMode FrontPage,
    long? FrontPageId,
    long? PostsPageId,
    int PostsPerPage,
    int FeedItems,
    bool FeedFullText,
    bool SearchEngineVisible);

/// <summary>保存一页设置的结果。</summary>
/// <param name="FieldErrors">按表单字段名的错误整句；空表示已保存。</param>
public sealed record SiteOptionsOutcome(IReadOnlyDictionary<string, string> FieldErrors)
{
    /// <summary>没有错误（已保存）。</summary>
    public bool Saved => FieldErrors.Count == 0;

    /// <summary>没有错误。</summary>
    public static SiteOptionsOutcome Ok { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>
/// 阅读 / 讨论 / 媒体 / 隐私四张设置页（照 WordPress options-reading / discussion / media / privacy.php）的数据：
/// 读当前值、读表单、校验与保存，另给页面下拉的选项与「创建隐私政策页面」。
/// 四组值都在 <see cref="ISiteOptions"/> 里（保存只改自己的属性）；Feed 的两行在 Feeds 模块的设置键里，合并着写。
/// 校验规则与 REST 的 <c>PUT /api/v1/settings/{reading|discussion|media|privacy}</c> 一致。请求作用域。
/// </summary>
/// <param name="options">四组设置的读写。</param>
/// <param name="settings">设置存储（Feeds 模块的 <c>netpress.feeds</c>）。</param>
/// <param name="contents">内容（页面下拉、校验选的页面、建隐私政策页）。</param>
/// <param name="translator">翻译器。</param>
public sealed class SiteOptionsService(ISiteOptions options, ISettingStore settings, IContentStore contents, IStringLocalizer translator)
{
    /// <summary>页面的内容类型名。</summary>
    public const string PageType = "page";

    /// <summary>「— 选择 —」那一项的值（WordPress 的空选项）。</summary>
    public const string NoPage = "0";

    /// <summary>尺寸的上限（像素）。</summary>
    public const int MaxSize = 10000;

    /// <summary>Feed 条数的上下限。</summary>
    private const int MinFeedItems = 1;

    private const int MaxFeedItems = 100;

    /// <summary>当前的「阅读」值。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面上的值。</returns>
    public async Task<ReadingInput> ReadingAsync(CancellationToken cancellationToken = default)
    {
        var reading = await options.ReadingAsync(cancellationToken);
        var (items, fullText) = await FeedAsync(cancellationToken);
        return new ReadingInput(reading.FrontPage, reading.FrontPageId, reading.PostsPageId, reading.PostsPerPage, items, fullText, reading.SearchEngineVisible);
    }

    /// <summary>读「阅读」的表单。</summary>
    /// <param name="form">表单。</param>
    /// <param name="current">当前设置，用于保留未启用的页面选择和读不出的数字。</param>
    /// <returns>用户填的值。</returns>
    public static ReadingInput ReadReading(IFormCollection form, ReadingInput current)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(current);
        var usePages = Text(form, "frontPage") == "page";
        return new ReadingInput(
            usePages ? FrontPageMode.Page : FrontPageMode.Posts,
            usePages ? Id(form, "frontPageId") : current.FrontPageId,
            usePages ? Id(form, "postsPageId") : current.PostsPageId,
            Number(form, "postsPerPage", current.PostsPerPage),
            Number(form, "feedItems", current.FeedItems),
            Text(form, "feedContent") == "full",
            // 复选框是反的（同 WordPress 的「建议搜索引擎不索引本站点」）：勾上就是不可见
            !form.ContainsKey("discourageSearch"));
    }

    /// <summary>校验并保存「阅读」。</summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteOptionsOutcome> SaveReadingAsync(ReadingInput input, CancellationToken cancellationToken = default)
    {
        var errors = await ValidateReadingAsync(input, cancellationToken);
        if (errors.Count > 0)
        {
            return new SiteOptionsOutcome(errors);
        }

        var current = await options.ReadingAsync(cancellationToken);
        await options.SaveReadingAsync(
            current with
            {
                FrontPage = input.FrontPage,
                FrontPageId = input.FrontPageId,
                PostsPageId = input.PostsPageId,
                PostsPerPage = input.PostsPerPage,
                SearchEngineVisible = input.SearchEngineVisible,
            },
            cancellationToken);
        await SaveFeedAsync(input.FeedItems, input.FeedFullText, cancellationToken);
        return SiteOptionsOutcome.Ok;
    }

    /// <summary>「阅读」的校验：静态主页要选一个已发布页面、主页与文章页不能同一个、两个条数在范围内。</summary>
    /// <param name="input">值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按字段名的错误。</returns>
    public async Task<Dictionary<string, string>> ValidateReadingAsync(ReadingInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input.FrontPage == FrontPageMode.Page)
        {
            if (input.FrontPageId is null)
            {
                errors["frontPageId"] = translator["SiteOptions.SelectAPageToUseAsTheHomepage"].Value;
            }
            else if (!await IsPageAsync(input.FrontPageId.Value, draftsToo: false, cancellationToken))
            {
                errors["frontPageId"] = translator["SiteOptions.ThePageYouChoseNoLongerExistsOrIsNot"].Value;
            }

            if (input.PostsPageId is { } postsPage)
            {
                if (!await IsPageAsync(postsPage, draftsToo: false, cancellationToken))
                {
                    errors["postsPageId"] = translator["SiteOptions.ThePageYouChoseNoLongerExistsOrIsNot"].Value;
                }
                else if (postsPage == input.FrontPageId)
                {
                    errors["postsPageId"] = translator["SiteOptions.TheHomepageAndThePostsPageCannotBeTheSame"].Value;
                }
            }
        }

        if (input.PostsPerPage is < 1 or > 200)
        {
            errors["postsPerPage"] = translator["SiteOptions.TheNumberOfPostsPerPageMustBeBetweenAnd"].Value;
        }

        if (input.FeedItems is < MinFeedItems or > MaxFeedItems)
        {
            errors["feedItems"] = translator["SiteOptions.TheNumberOfFeedItemsMustBeBetweenAnd", MinFeedItems, MaxFeedItems].Value;
        }

        return errors;
    }

    /// <summary>当前的「讨论」值。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    public Task<DiscussionSettings> DiscussionAsync(CancellationToken cancellationToken = default) => options.DiscussionAsync(cancellationToken);

    /// <summary>读「讨论」的表单（关键词按行拆、去空白）。</summary>
    /// <param name="form">表单。</param>
    /// <param name="current">当前值（读不出数字时兜底）。</param>
    /// <returns>用户填的值。</returns>
    public static DiscussionSettings ReadDiscussion(IFormCollection form, DiscussionSettings current)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(current);
        return current with
        {
            AllowComments = form.ContainsKey("allowComments"),
            RequireNameEmail = form.ContainsKey("requireNameEmail"),
            RequireLogin = form.ContainsKey("requireLogin"),
            ShowCommentCookiesOptIn = form.ContainsKey("showCommentsCookiesOptIn"),
            AutoCloseDays = form.ContainsKey("autoClose") ? Number(form, "autoCloseDays", current.AutoCloseDays) : 0,
            ThreadDepth = Number(form, "threadDepth", current.ThreadDepth),
            Threaded = form.ContainsKey("threaded"),
            DefaultLastPage = form.ContainsKey("defaultPage") ? Text(form, "defaultPage") != "oldest" : current.DefaultLastPage,
            Paginate = form.ContainsKey("paginate"),
            CommentsPerPage = Number(form, "commentsPerPage", current.CommentsPerPage),
            NewestFirst = Text(form, "order") == "newest",
            ModerateAll = form.ContainsKey("moderateAll"),
            ApproveKnown = form.ContainsKey("approveKnown"),
            MaxLinks = Number(form, "maxLinks", current.MaxLinks),
            ModerationKeys = Lines(form["moderationKeys"].ToString()),
            Blocklist = Lines(form["blocklist"].ToString()),
            ShowAvatars = form.ContainsKey("showAvatars"),
            AvatarRating = form.ContainsKey("avatarRating") ? Text(form, "avatarRating") : current.AvatarRating,
            AvatarDefault = form.ContainsKey("avatarDefault") ? Text(form, "avatarDefault") : current.AvatarDefault,
            NotifyAuthor = form.ContainsKey("notifyAuthor"),
            NotifyModeration = form.ContainsKey("notifyModeration"),
        };
    }

    /// <summary>校验并保存「讨论」。</summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteOptionsOutcome> SaveDiscussionAsync(DiscussionSettings input, CancellationToken cancellationToken = default)
    {
        var errors = ValidateDiscussion(input, translator);
        if (errors.Count > 0)
        {
            return new SiteOptionsOutcome(errors);
        }

        await options.SaveDiscussionAsync(input, cancellationToken);
        return SiteOptionsOutcome.Ok;
    }

    /// <summary>「讨论」的校验：天数与链接数不能是负的，嵌套 1–10 层，每页 1–500 条。</summary>
    /// <param name="input">值。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>按字段名的错误。</returns>
    public static Dictionary<string, string> ValidateDiscussion(DiscussionSettings input, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input.AutoCloseDays < 0)
        {
            errors["autoCloseDays"] = translator["SiteOptions.TheNumberOfDaysCannotBeNegative"].Value;
        }

        if (input.ThreadDepth is < 1 or > 10)
        {
            errors["threadDepth"] = translator["SiteOptions.TheNumberOfNestingLevelsMustBeBetweenAnd"].Value;
        }

        if (input.CommentsPerPage is < 1 or > 500)
        {
            errors["commentsPerPage"] = translator["SiteOptions.TheNumberOfItemsPerPageMustBeBetweenAnd"].Value;
        }

        if (input.MaxLinks < 0)
        {
            errors["maxLinks"] = translator["SiteOptions.TheNumberOfLinksCannotBeNegative"].Value;
        }

        if (!GravatarUrl.IsRating(input.AvatarRating))
        {
            errors["avatarRating"] = translator["Discussion.InvalidAvatarRating"].Value;
        }

        if (!GravatarUrl.IsDefault(input.AvatarDefault))
        {
            errors["avatarDefault"] = translator["Discussion.InvalidAvatarDefault"].Value;
        }

        return errors;
    }

    /// <summary>当前的「媒体」值。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    public Task<MediaSettings> MediaAsync(CancellationToken cancellationToken = default) => options.MediaAsync(cancellationToken);

    /// <summary>读「媒体」的表单。</summary>
    /// <param name="form">表单。</param>
    /// <param name="current">当前值（读不出数字时兜底）。</param>
    /// <returns>用户填的值。</returns>
    public static MediaSettings ReadMedia(IFormCollection form, MediaSettings current)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(current);
        return current with
        {
            ThumbnailWidth = Number(form, "thumbnailWidth", current.ThumbnailWidth),
            ThumbnailHeight = Number(form, "thumbnailHeight", current.ThumbnailHeight),
            ThumbnailCrop = form.ContainsKey("thumbnailCrop"),
            MediumWidth = Number(form, "mediumWidth", current.MediumWidth),
            MediumHeight = Number(form, "mediumHeight", current.MediumHeight),
            LargeWidth = Number(form, "largeWidth", current.LargeWidth),
            LargeHeight = Number(form, "largeHeight", current.LargeHeight),
            OrganizeByDate = form.ContainsKey("organizeByDate"),
            AttachmentPagesEnabled = form.ContainsKey("attachmentPagesEnabled"),
        };
    }

    /// <summary>校验并保存「媒体」。</summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteOptionsOutcome> SaveMediaAsync(MediaSettings input, CancellationToken cancellationToken = default)
    {
        var errors = ValidateMedia(input, translator);
        if (errors.Count > 0)
        {
            return new SiteOptionsOutcome(errors);
        }

        await options.SaveMediaAsync(input, cancellationToken);
        return SiteOptionsOutcome.Ok;
    }

    /// <summary>「媒体」的校验：七个尺寸都在 0 到 <see cref="MaxSize"/> 之间。</summary>
    /// <param name="input">值。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>按字段名的错误。</returns>
    public static Dictionary<string, string> ValidateMedia(MediaSettings input, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        Check(errors, "thumbnailWidth", input.ThumbnailWidth);
        Check(errors, "thumbnailHeight", input.ThumbnailHeight);
        Check(errors, "mediumWidth", input.MediumWidth);
        Check(errors, "mediumHeight", input.MediumHeight);
        Check(errors, "largeWidth", input.LargeWidth);
        Check(errors, "largeHeight", input.LargeHeight);
        return errors;

        void Check(Dictionary<string, string> into, string field, int value)
        {
            if (value is < 0 or > MaxSize)
            {
                into[field] = translator["SiteOptions.TheSizeMustBeBetweenAnd", MaxSize].Value;
            }
        }
    }

    /// <summary>当前的「隐私」值。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    public Task<PrivacySettings> PrivacyAsync(CancellationToken cancellationToken = default) => options.PrivacyAsync(cancellationToken);

    /// <summary>选一个页面做隐私政策（草稿也行，同 WordPress）；<paramref name="pageId"/> 为 <see langword="null"/> 表示不设。</summary>
    /// <param name="pageId">页面 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteOptionsOutcome> SavePrivacyAsync(long? pageId, CancellationToken cancellationToken = default)
    {
        if (pageId is { } id && !await IsPageAsync(id, draftsToo: true, cancellationToken))
        {
            return new SiteOptionsOutcome(new Dictionary<string, string>(StringComparer.Ordinal) { ["policyPageId"] = translator["SiteOptions.ThePageYouChoseNoLongerExists"].Value });
        }

        var current = await options.PrivacyAsync(cancellationToken);
        await options.SavePrivacyAsync(current with { PolicyPageId = pageId }, cancellationToken);
        return SiteOptionsOutcome.Ok;
    }

    /// <summary>
    /// 新建一个「隐私政策」草稿页（正文是 WordPress 那份模板的中文大意），建好就选中它。
    /// 照 WordPress：建完跳到这个页面的编辑页，由作者自己改。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>建好的页面；类型没注册（没装文章模块）为 <see langword="null"/>。</returns>
    public async Task<Content?> CreatePolicyPageAsync(CancellationToken cancellationToken = default)
    {
        var draft = new ContentDraft(PageType)
        {
            Title = translator["SiteOptions.PrivacyPolicy"].Value,
            Status = ContentStatus.Draft,
            Body = BlockTree.FromText(PolicyTemplate(translator)),
        };
        ContentSaveResult result;
        try
        {
            result = await contents.SaveAsync(draft, cancellationToken);
        }
        catch (ContentException)
        {
            // 站点上没有「页面」这个类型（没装文章模块）：页面上报一句，不是 500
            return null;
        }

        if (result.Vetoed || result.Content is null)
        {
            return null;
        }

        await SavePrivacyAsync(result.Content.Id, cancellationToken);
        return result.Content;
    }

    /// <summary>页面下拉的选项：第一项是「— 选择 —」，其余是页面（按标题）。</summary>
    /// <param name="draftsToo">连草稿一起列（隐私政策页用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>选项。</returns>
    public async Task<IReadOnlyList<NpOption>> PagesAsync(bool draftsToo = false, CancellationToken cancellationToken = default)
    {
        var statuses = draftsToo ? new[] { ContentStatus.Published, ContentStatus.Draft } : [ContentStatus.Published];
        var page = await contents.QueryAsync(
            new ContentQuery
            {
                Types = [PageType],
                Statuses = statuses,
                PageSize = ContentQuery.MaxPageSize,
                Order = ContentOrder.TitleAscending,
            },
            cancellationToken);
        var items = new List<NpOption>(page.Items.Count + 1) { new(NoPage, translator["SiteOptions.Select"].Value) };
        items.AddRange(page.Items.Select(content => new NpOption(
            content.Id.ToString(CultureInfo.InvariantCulture),
            content.Status == ContentStatus.Published ? Title(content, translator) : translator["SiteOptions.Draft", Title(content, translator)].Value)));
        return items;
    }

    /// <summary>某个 ID 的下拉值（没选为「0」）。</summary>
    /// <param name="id">内容 ID。</param>
    /// <returns>下拉值。</returns>
    public static string Selected(long? id) => id?.ToString(CultureInfo.InvariantCulture) ?? NoPage;

    /// <summary>某个数字的输入框值。</summary>
    /// <param name="value">数字。</param>
    /// <returns>文字。</returns>
    public static string Str(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>多行文本框里的一行一个词。</summary>
    /// <param name="keys">词。</param>
    /// <returns>文本。</returns>
    public static string Text(IReadOnlyList<string> keys) => string.Join("\n", keys ?? []);

    /// <summary>按行拆、去空白、去空行、去重复。</summary>
    /// <param name="text">多行文本。</param>
    /// <returns>词。</returns>
    public static IReadOnlyList<string> Lines(string? text) =>
        text is null
            ? []
            : [.. text.Split('\n').Select(static line => line.Trim()).Where(static line => line.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>这个 ID 是不是一个页面（<paramref name="draftsToo"/> 为假时还要已发布）。</summary>
    private async Task<bool> IsPageAsync(long id, bool draftsToo, CancellationToken cancellationToken)
    {
        if (await contents.GetAsync(id, cancellationToken) is not { } content || content.Type != PageType)
        {
            return false;
        }

        return draftsToo || content.Status == ContentStatus.Published;
    }

    /// <summary>Feeds 模块的两项（设置键 <c>netpress.feeds</c>）。</summary>
    private async Task<(int Items, bool FullText)> FeedAsync(CancellationToken cancellationToken)
    {
        var value = await settings.GetAsync(FeedKey, cancellationToken);
        var items = 20;
        var fullText = false;
        if (value is { ValueKind: JsonValueKind.Object } root)
        {
            if (root.TryGetProperty("itemCount", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var parsed))
            {
                items = parsed;
            }

            if (root.TryGetProperty("fullText", out var full) && full.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                fullText = full.GetBoolean();
            }
        }

        return (items, fullText);
    }

    /// <summary>只改 Feeds 模块那两个属性，模块自己放进去的别的属性原样保留。</summary>
    private async Task SaveFeedAsync(int items, bool fullText, CancellationToken cancellationToken)
    {
        var existing = await settings.GetAsync(FeedKey, cancellationToken);
        var node = existing is { ValueKind: JsonValueKind.Object } root ? JsonNode.Parse(root.GetRawText())!.AsObject() : [];
        node["itemCount"] = items;
        node["fullText"] = fullText;
        using var document = JsonDocument.Parse(node.ToJsonString());
        await settings.SaveAsync(FeedKey, document.RootElement.Clone(), owner: null, cancellationToken);
    }

    /// <summary>Feeds 模块的设置键（模块在 <c>FeedSettings.Key</c> 里定义，后台不引用模块，所以这里写一份）。</summary>
    private const string FeedKey = "netpress.feeds";

    private static string Title(Content content, IStringLocalizer translator) => content.Title is { Length: > 0 } title ? title : translator["PublishPanel.NoTitle"].Value;

    private static string Text(IFormCollection form, string name) => form[name].ToString().Trim();

    private static long? Id(IFormCollection form, string name) =>
        long.TryParse(Text(form, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static int Number(IFormCollection form, string name, int fallback) =>
        int.TryParse(Text(form, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>隐私政策页的初稿（WordPress 那份模板的中文大意，短一些；作者自己按站点情况改）：按建站时的语言翻好再存。</summary>
    private static string PolicyTemplate(IStringLocalizer translator)
    {
        string[] paragraphs =
        [
            translator["SiteOptions.ThisIsADraftPrivacyPolicyEditItToMatch"].Value,
            translator["SiteOptions.WhatWeCollect"].Value + "\n" + translator["SiteOptions.CommentsLeftByVisitorsStoreTheNameEmailURLAnd"].Value,
            translator["SiteOptions.WhyWeCollectIt"].Value + "\n" + translator["SiteOptions.ToDisplayCommentsPreventSpamAndContactYouWhenYou"].Value,
            translator["SiteOptions.HowLongToKeep"].Value + "\n" + translator["SiteOptions.CommentsAndTheirMetadataAreRetainedIndefinitelySoThatFollow"].Value,
            translator["SiteOptions.YourRights"].Value + "\n" + translator["SiteOptions.YouCanAskUsToExportOrDeleteThePersonal"].Value,
            translator["SiteOptions.WhereDataIsSent"].Value + "\n" + translator["SiteOptions.VisitorCommentsMayBeCheckedThroughAnAutomatedSpamDetection"].Value,
        ];
        return string.Join("\n\n", paragraphs);
    }
}
