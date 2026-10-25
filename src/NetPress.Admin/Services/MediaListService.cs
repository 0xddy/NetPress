using System.Globalization;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>媒体库的类型筛选：一项。</summary>
/// <param name="Key">查询串 <c>mime</c> 的值；「全部」为空。</param>
/// <param name="Label">显示名。</param>
/// <param name="Prefix">对应的 MIME 前缀；「全部」为 <see langword="null"/>。</param>
public sealed record MediaTypeFilter(string Key, string Label, string? Prefix);

/// <summary>媒体库里的一项（网格项与表格行共用）。</summary>
public sealed record MediaRow
{
    /// <summary>媒体。</summary>
    public required MediaItem Item { get; init; }

    /// <summary>打开详情抽屉的地址。</summary>
    public required string OpenUrl { get; init; }

    /// <summary>缩略图地址；不是图片为 <see langword="null"/>（画类型图标）。</summary>
    public string? ThumbnailUrl { get; init; }

    /// <summary>类型图标名（不是图片时用）。</summary>
    public required string Icon { get; init; }

    /// <summary>类型短名，如 <c>JPEG</c>。</summary>
    public required string Kind { get; init; }

    /// <summary>可读大小，如 <c>2.4 MB</c>。</summary>
    public required string Size { get; init; }

    /// <summary>上传者显示名；查不到为 <see langword="null"/>。</summary>
    public string? AuthorName { get; init; }
}

/// <summary>详情抽屉里的一项。</summary>
public sealed record MediaDetail
{
    /// <summary>媒体。</summary>
    public required MediaItem Item { get; init; }

    /// <summary>原件地址。</summary>
    public required string Url { get; init; }

    /// <summary>预览地址（图片用大图，取不到退回原件）；不是图片为 <see langword="null"/>。</summary>
    public string? PreviewUrl { get; init; }

    /// <summary>类型图标名。</summary>
    public required string Icon { get; init; }

    /// <summary>可读大小。</summary>
    public required string Size { get; init; }

    /// <summary>尺寸「宽 × 高」；不是图片为 <see langword="null"/>。</summary>
    public string? Dimensions { get; init; }

    /// <summary>上传者显示名；查不到为 <see langword="null"/>。</summary>
    public string? AuthorName { get; init; }

    /// <summary>能否改元数据。</summary>
    public bool CanEdit { get; init; }

    /// <summary>能否删除。</summary>
    public bool CanDelete { get; init; }
}

/// <summary>媒体库页（35 P10）的数据。</summary>
public sealed record MediaListModel
{
    /// <summary>当前地址状态（已去掉抽屉与上传对话框的开关）。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>结果页。</summary>
    public required MediaPage Page { get; init; }

    /// <summary>本页的项。</summary>
    public required IReadOnlyList<MediaRow> Rows { get; init; }

    /// <summary>类型筛选的全部选项。</summary>
    public required IReadOnlyList<MediaTypeFilter> Types { get; init; }

    /// <summary>当前类型筛选的键；「全部」为空串。</summary>
    public required string Type { get; init; }

    /// <summary>视图：<c>grid</c>（缺省）或 <c>list</c>（查询串 <c>mode</c>，同 WordPress 的 <c>upload.php?mode=list</c>；旧的 <c>view</c> 也认）。</summary>
    public required string View { get; init; }

    /// <summary>网格的「批量选择」模式（查询串 <c>select=1</c>）：缩略图变成复选框，工具条换成「永久删除 / 取消」。</summary>
    public bool Selecting { get; init; }

    /// <summary>上传者下拉的候选（只有能管别人的媒体时才给）。</summary>
    public IReadOnlyList<User> Authors { get; init; } = [];

    /// <summary>已选的筛选（芯片）。</summary>
    public required IReadOnlyList<ContentListChip> Chips { get; init; }

    /// <summary>清除全部筛选后的地址。</summary>
    public required string ClearUrl { get; init; }

    /// <summary>能否上传。</summary>
    public bool CanUpload { get; init; }

    /// <summary>当前打开的详情项；没开为 <see langword="null"/>。</summary>
    public MediaDetail? Detail { get; init; }

    /// <summary>是否要显示上传对话框。</summary>
    public bool Uploading { get; init; }

    /// <summary>是否有任何筛选在生效。</summary>
    public bool IsFiltered => Chips.Count > 0;
}

/// <summary>
/// 组装媒体库页（35 P10）：类型 / 上传者 / 搜索筛选、网格与列表两种视图、详情抽屉与上传对话框的开关。请求作用域。
/// 没有 <c>content:media:edit_others</c> 的人只看得到自己上传的（照 P04 的范围规则）。
/// </summary>
public sealed class MediaListService(
    AdminContext admin,
    IMediaLibrary media,
    IContentStore contents,
    IContentAuthorizer authorizer,
    IUserDirectory users)
{
    /// <summary>附件详情、上传页与批量选择的开关：只在地址里，不跟着筛选、翻页与回跳走。</summary>
    public static readonly string[] PanelKeys = ["media", "upload", "select"];

    /// <summary>筛选参数（「清除全部」要去掉的）。</summary>
    private static readonly string[] FilterKeys = ["q", "mime", "author"];

    /// <summary>网格一页几项（WordPress 媒体网格每次取 80 项）。</summary>
    public const int GridPageSize = 80;

    /// <summary>「我的」：只看自己上传的（WordPress 类型下拉里的同名项），不是 MIME 前缀。</summary>
    public const string MineKey = "mine";

    /// <summary>类型筛选（顺序与说法照 WordPress 的「所有多媒体项目」下拉）：<c>MediaQuery</c> 只认一个 MIME 前缀，
    /// 所以「文档」映射成 <c>application/</c>（核心允许的非图片 / 视频 / 音频类型都在这个前缀下）。</summary>
    private static readonly MediaTypeFilter[] TypeFilters =
    [
        new("", "所有多媒体项目", null),
        new("image", "图片", "image/"),
        new("audio", "音频", "audio/"),
        new("video", "视频", "video/"),
        new("doc", "文档", "application/"),
        new(MineKey, "我的", null),
    ];

    /// <summary>组装。</summary>
    /// <param name="query">当前地址状态（含抽屉与对话框的开关）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；没有查看能力为 <see langword="null"/>。</returns>
    public async Task<MediaListModel?> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var editOthers = owned.Contains(Capabilities.Content(MediaContentType.Name, Capabilities.EditOthers));
        if (!editOthers && !owned.Contains(Capabilities.Content(MediaContentType.Name, Capabilities.Edit)))
        {
            return null;
        }

        // Without 会顺手去掉页码：翻页（与网格往下滚动取下一页）要把它留着
        var withoutPanels = query.Without(PanelKeys);
        var listQuery = ListQuery.Parse(query.Page > 1 ? ListQuery.Parse(withoutPanels).With("page", query.Page.ToString(CultureInfo.InvariantCulture), resetPage: false) : withoutPanels);
        var view = (listQuery.Text("mode") ?? listQuery.Text("view")) == "list" ? "list" : "grid";
        if (view == "grid")
        {
            // 网格一页 80 项（WordPress 媒体网格 Query 的 posts_per_page），往下滚动再一页页接上
            listQuery = listQuery.WithDefaultPageSize(GridPageSize);
        }

        var type = listQuery.Text("mime") is { } raw && TypeFilters.Any(t => t.Key.Length > 0 && t.Key == raw) ? raw : "";
        var selected = TypeFilters.First(t => t.Key == type);
        var author = editOthers ? (type == MineKey ? admin.UserId ?? -1 : listQuery.Author) : admin.UserId ?? -1;
        var page = await media.QueryAsync(
            new MediaQuery { Search = listQuery.Search, MimePrefix = selected.Prefix, AuthorId = author }.Paged(listQuery.Page, listQuery.PageSize),
            cancellationToken);

        var authorIds = page.Items.Where(static m => m.AuthorId is not null).Select(static m => m.AuthorId!.Value).Distinct().ToList();
        var authorsById = authorIds.Count == 0 ? new Dictionary<long, User>() : await users.ForIdsAsync(authorIds, cancellationToken);
        var rows = page.Items.Select(item => new MediaRow
        {
            Item = item,
            OpenUrl = listQuery.With("media", item.Id.ToString(CultureInfo.InvariantCulture), resetPage: false),
            ThumbnailUrl = item.IsImage ? media.UrlFor(item, ImageSizes.Thumbnail) : null,
            Icon = IconFor(item.MimeType),
            Kind = KindOf(item.MimeType),
            Size = FormatSize(item.Size),
            AuthorName = item.AuthorId is { } id && authorsById.TryGetValue(id, out var user) ? user.DisplayName : null,
        }).ToList();

        IReadOnlyList<User> authorOptions = editOthers
            ? (await users.QueryAsync(new UserQuery { PageSize = 100, Order = UserOrder.DisplayName }, cancellationToken)).Items
            : [];

        var chips = new List<ContentListChip>();
        if (listQuery.Search is { } search)
        {
            chips.Add(new ContentListChip("搜索", search, listQuery.With("q", null)));
        }

        if (type.Length > 0)
        {
            chips.Add(new ContentListChip("类型", selected.Label, listQuery.With("mime", null)));
        }

        if (editOthers && listQuery.Author is { } picked)
        {
            var name = authorsById.TryGetValue(picked, out var user)
                ? user.DisplayName
                : authorOptions.FirstOrDefault(u => u.Id == picked)?.DisplayName ?? picked.ToString(CultureInfo.InvariantCulture);
            chips.Add(new ContentListChip("上传者", name, listQuery.With("author", null)));
        }

        var canUpload = owned.Contains(Capabilities.MediaUpload);
        return new MediaListModel
        {
            Query = listQuery,
            Page = page,
            Rows = rows,
            Types = TypeFilters,
            Type = type,
            View = view,
            Selecting = query.Text("select") is not null,
            Authors = authorOptions,
            Chips = chips,
            ClearUrl = listQuery.Without(FilterKeys),
            CanUpload = canUpload,
            Detail = await DetailAsync(query, authorsById, cancellationToken),
            Uploading = canUpload && query.Text("upload") is not null,
        };
    }

    /// <summary>按字节数给可读大小：1 KB 以下按字节，其余保留一位小数。</summary>
    /// <param name="bytes">字节数。</param>
    /// <returns>如 <c>2.4 MB</c>。</returns>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        string[] units = ["KB", "MB", "GB", "TB"];
        var value = bytes / 1024d;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var text = value >= 100 ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.#", CultureInfo.InvariantCulture);
        return text + " " + units[unit];
    }

    /// <summary>类型的短名：子类型大写，<c>image/jpeg</c> → <c>JPEG</c>。</summary>
    /// <param name="mimeType">MIME 类型。</param>
    /// <returns>短名。</returns>
    public static string KindOf(string mimeType)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        var i = mimeType.IndexOf('/', StringComparison.Ordinal);
        var sub = i < 0 ? mimeType : mimeType[(i + 1)..];
        if (sub.StartsWith("x-", StringComparison.Ordinal))
        {
            sub = sub[2..];
        }

        var plus = sub.IndexOf('+', StringComparison.Ordinal);
        if (plus > 0)
        {
            sub = sub[..plus];
        }

        return sub.ToUpperInvariant();
    }

    /// <summary>不是图片时画的类型图标。</summary>
    /// <param name="mimeType">MIME 类型。</param>
    /// <returns>图标名。</returns>
    public static string IconFor(string mimeType)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        if (mimeType.StartsWith("video/", StringComparison.Ordinal))
        {
            return "monitor";
        }

        if (mimeType.StartsWith("audio/", StringComparison.Ordinal))
        {
            return "feed";
        }

        return mimeType.StartsWith("image/", StringComparison.Ordinal) ? "media" : "pages";
    }

    private async Task<MediaDetail?> DetailAsync(ListQuery query, IReadOnlyDictionary<long, User> authorsById, CancellationToken cancellationToken)
    {
        if (!long.TryParse(query.Text("media"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
        {
            return null;
        }

        var item = await media.GetAsync(id, cancellationToken);
        if (item is null)
        {
            return null;
        }

        // 能力按这一条判（作者只能管自己上传的），和 /api/v1/media 一致
        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != MediaContentType.Name)
        {
            return null;
        }

        var canEdit = await authorizer.CanAsync(admin.Principal, ContentOperation.Edit, content, cancellationToken);
        if (!canEdit && !await authorizer.CanAsync(admin.Principal, ContentOperation.Read, content, cancellationToken))
        {
            return null;
        }

        string? name = null;
        if (item.AuthorId is { } authorId)
        {
            name = authorsById.TryGetValue(authorId, out var cached)
                ? cached.DisplayName
                : (await users.ForIdsAsync([authorId], cancellationToken)).Values.FirstOrDefault()?.DisplayName;
        }

        return new MediaDetail
        {
            Item = item,
            Url = media.UrlFor(item),
            PreviewUrl = item.IsImage ? media.UrlFor(item, ImageSizes.Large) : null,
            Icon = IconFor(item.MimeType),
            Size = FormatSize(item.Size),
            Dimensions = item is { Width: { } width, Height: { } height } ? width.ToString(CultureInfo.InvariantCulture) + " × " + height.ToString(CultureInfo.InvariantCulture) : null,
            AuthorName = name,
            CanEdit = canEdit,
            CanDelete = await authorizer.CanAsync(admin.Principal, ContentOperation.Delete, content, cancellationToken),
        };
    }
}
