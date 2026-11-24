using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>媒体库的类型筛选：一项。</summary>
/// <param name="Key">查询串 <c>mime</c> 的值；「全部」为空。</param>
/// <param name="Label">显示名。</param>
/// <param name="Prefix">对应的 MIME 前缀；「全部」为 <see langword="null"/>。</param>
public sealed record MediaTypeFilter(string Key, string Label, string? Prefix);

/// <summary>媒体库「全部日期」下拉的一项（照 WordPress 列表模式的 <c>months_dropdown</c> 与网格的 <c>media-attachment-date-filters</c>）。</summary>
/// <param name="Key">查询串 <c>m</c> 的值（<c>yyyymm</c>）。</param>
/// <param name="Label">显示名，如「2026 年 10 月」（zh_CN 的「%2$d 年 %1$s」配月名「10 月」）。</param>
/// <param name="Count">这个月有几项。</param>
public sealed record MediaMonthFilter(string Key, string Label, int Count);

/// <summary>「上传至」：媒体挂着的那条内容（照 WordPress 的 <c>column_parent</c>）。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="Title">标题；空标题为「（无标题）」。</param>
/// <param name="EditUrl">编辑那条内容的地址；没权限编辑、或类型不在后台出现为 <see langword="null"/>。</param>
/// <param name="Readable">能不能看到标题；不能时只写「（私密文章）」。</param>
public sealed record MediaParent(long Id, string Title, string? EditUrl, bool Readable = true);

/// <summary>查找浮层（find_posts_div）里的一条候选内容。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="Title">标题；空标题为「（无标题）」。</param>
/// <param name="TypeLabel">类型显示名。</param>
/// <param name="Date">日期（站点格式）。</param>
/// <param name="Status">状态显示名。</param>
public sealed record MediaFindRow(long Id, string Title, string TypeLabel, string Date, string Status);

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

    /// <summary>「上传至」的那条内容；没挂为 <see langword="null"/>。只在列表模式查。</summary>
    public MediaParent? Parent { get; init; }

    /// <summary>当前用户能不能改这一条（「分离」/「现在附加到文章或页面」出不出）。只在列表模式查。</summary>
    public bool CanEdit { get; init; }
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

    /// <summary>「上传至」的那条内容；没挂为 <see langword="null"/>（这一行就不出，同 WordPress 的 <c>uploaded-to</c>）。</summary>
    public MediaParent? Parent { get; init; }

    /// <summary>能否改元数据。</summary>
    public bool CanEdit { get; init; }

    /// <summary>能否删除。</summary>
    public bool CanDelete { get; init; }

    /// <summary>作者明确打开引用查询后的结果；普通详情与媒体列表不扫描引用。</summary>
    public MediaUsagePage? Usage { get; init; }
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

    /// <summary>「全部日期」下拉的全部选项（有上传记录的月份，最近的在前）；一个月都没有就不出这个下拉。</summary>
    public required IReadOnlyList<MediaMonthFilter> Months { get; init; }

    /// <summary>当前按月筛选的键（<c>yyyymm</c>）；「全部日期」为空串。</summary>
    public required string Month { get; init; }

    /// <summary>查找浮层开着时要附加的媒体 ID（查询串 <c>attach</c>）；没开为空。</summary>
    public IReadOnlyList<long> Attaching { get; init; } = [];

    /// <summary>查找浮层里的候选内容；浮层没开为空。</summary>
    public IReadOnlyList<MediaFindRow> Finding { get; init; } = [];

    /// <summary>查找浮层里的搜索词（查询串 <c>ps</c>）。</summary>
    public string? FindSearch { get; init; }

    /// <summary>本页有没有能改的项（决定「附加 / 分离」与查找浮层出不出）。</summary>
    public bool CanAttach { get; init; }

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
/// 组装媒体库页（35 P10）：类型（含「孤立」）/ 上传者 / 按月 / 搜索筛选、网格与列表两种视图、详情抽屉与上传对话框的开关、
/// 列表的「上传至」列与查找浮层的候选内容。请求作用域。
/// 没有 <c>content:media:edit_others</c> 的人只看得到自己上传的（照 P04 的范围规则）。
/// </summary>
public sealed class MediaListService(
    AdminContext admin,
    IMediaLibrary media,
    IMediaUsageQuery usage,
    IContentStore contents,
    IContentAuthorizer authorizer,
    IContentTypeRegistry types,
    IContentStatusRegistry statuses,
    IUserDirectory users,
    AdminClock clock,
    IStringLocalizer translator)
{
    /// <summary>附件详情、上传页、批量选择与查找浮层的开关：只在地址里，不跟着筛选、翻页与回跳走。</summary>
    public static readonly string[] PanelKeys = ["media", "upload", "select", "attach", "ps", "usage", "usageAfter"];

    /// <summary>筛选参数（「清除全部」要去掉的）。</summary>
    private static readonly string[] FilterKeys = ["q", "mime", "author", "m"];

    /// <summary>空标题的写法（WordPress 的 <c>_draft_or_post_title</c>）。</summary>
    private string Untitled => translator["PublishPanel.NoTitle"].Value;

    /// <summary>查找浮层一次列几条（同 wp_ajax_find_posts 的 <c>posts_per_page</c>）。</summary>
    public const int FindPageSize = 50;

    /// <summary>网格一页几项（WordPress 媒体网格每次取 80 项）。</summary>
    public const int GridPageSize = 80;

    /// <summary>「我的」：只看自己上传的（WordPress 类型下拉里的同名项），不是 MIME 前缀。</summary>
    public const string MineKey = "mine";

    /// <summary>「孤立」：只看没挂在任何内容下的（WordPress 下拉里的 <c>detached</c>），不是 MIME 前缀。</summary>
    public const string DetachedKey = "detached";

    /// <summary>类型筛选（顺序与说法照 WordPress 的「所有多媒体项目」下拉）：<c>MediaQuery</c> 只认一个 MIME 前缀，
    /// 所以「文档」映射成 <c>application/</c>（核心允许的非图片 / 视频 / 音频类型都在这个前缀下）。</summary>
    private MediaTypeFilter[] TypeFilters =>
    [
        new("", translator["Mediapicker.AllMediaItems"].Value, null),
        new("image", translator["Image.Image"].Value, "image/"),
        new("audio", translator["Media.Audio"].Value, "audio/"),
        new("video", translator["Video.Video"].Value, "video/"),
        new("doc", translator["Inspector.Documents"].Value, "application/"),
        new(DetachedKey, translator["MediaList.Orphaned"].Value, null),
        new(MineKey, translator["MediaList.Mine"].Value, null),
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
        var month = ParseMonth(listQuery.Text("m"));
        var page = await media.QueryAsync(
            new MediaQuery
            {
                Search = listQuery.Search,
                MimePrefix = selected.Prefix,
                AuthorId = author,
                Unattached = type == DetachedKey,
                Year = month?.Year,
                Month = month?.Month,
            }.Paged(listQuery.Page, listQuery.PageSize),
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

        // 「上传至」列只在列表模式出（照 WordPress：网格模式没有这一列），所以也只在列表模式查父内容与逐条的编辑权限
        if (view == "list")
        {
            rows = await WithParentsAsync(rows, cancellationToken);
        }

        IReadOnlyList<User> authorOptions = editOthers
            ? (await users.QueryAsync(new UserQuery { PageSize = 100, Order = UserOrder.DisplayName }, cancellationToken)).Items
            : [];

        var chips = new List<ContentListChip>();
        if (listQuery.Search is { } search)
        {
            chips.Add(new ContentListChip(translator["Common.Search"].Value, search, listQuery.With("q", null)));
        }

        if (type.Length > 0)
        {
            chips.Add(new ContentListChip(translator["PatternsPanel.Type"].Value, selected.Label, listQuery.With("mime", null)));
        }

        if (editOthers && listQuery.Author is { } picked)
        {
            var name = authorsById.TryGetValue(picked, out var user)
                ? user.DisplayName
                : authorOptions.FirstOrDefault(u => u.Id == picked)?.DisplayName ?? picked.ToString(CultureInfo.InvariantCulture);
            chips.Add(new ContentListChip(translator["MediaList.UploadedBy"].Value, name, listQuery.With("author", null)));
        }

        var months = (await media.MonthsAsync(cancellationToken)).Select(m => new MediaMonthFilter(MonthKey(m.Year, m.Month), MonthLabel(translator, m.Year, m.Month), m.Count)).ToList();
        if (month is { } pickedMonth)
        {
            chips.Add(new ContentListChip(translator["DateTimePicker.Date"].Value, MonthLabel(translator, pickedMonth.Year, pickedMonth.Month), listQuery.With("m", null)));
        }

        // 查找浮层：地址里带 attach={逗号分隔的媒体 ID} 时开着（行里的「现在附加到文章或页面」、批量「附加」都跳到这个地址，没有脚本也能用）
        var attaching = view == "list" ? ParseIds(query.Text("attach")) : [];
        var findSearch = query.Text("ps");
        var canUpload = owned.Contains(Capabilities.MediaUpload);
        return new MediaListModel
        {
            Query = listQuery,
            Page = page,
            Rows = rows,
            Types = TypeFilters,
            Type = type,
            Months = months,
            Month = month is { } m ? MonthKey(m.Year, m.Month) : "",
            Attaching = attaching,
            Finding = attaching.Count > 0 ? await FindAsync(findSearch, cancellationToken) : [],
            FindSearch = findSearch,
            CanAttach = rows.Any(static r => r.CanEdit),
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

    /// <summary>
    /// 查找浮层的候选（照 <c>wp_ajax_find_posts</c>）：公开类型（不含媒体）里除回收站之外任何状态的内容，最近的前 50 条；
    /// 给了关键词就按标题搜。查找浮层与动作端点 <c>GET /admin/_actions/media/find-posts</c> 共用。
    /// </summary>
    /// <param name="search">关键词；空为列最近的 50 条。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>候选内容。</returns>
    public async Task<IReadOnlyList<MediaFindRow>> FindAsync(string? search, CancellationToken cancellationToken = default)
    {
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var names = types.All
            .Where(t => t.IsPublic && t.Name != MediaContentType.Name && CanQueryType(owned, t))
            .Select(static t => t.Name)
            .ToList();
        if (names.Count == 0)
        {
            return [];
        }

        var canEditOthersAny = types.All
            .Where(t => names.Contains(t.Name, StringComparer.Ordinal))
            .Any(t => owned.Contains(Capabilities.Content(t.CapabilityType ?? t.Name, Capabilities.EditOthers)));

        var page = await contents.QueryAsync(
            new ContentQuery
            {
                Types = names,
                Statuses = [.. statuses.All.Select(static s => s.Name).Where(static s => s != ContentStatus.Trashed)],
                AuthorId = !canEditOthersAny ? admin.Principal.GetUserId() : null,
                Search = search,
                PageSize = FindPageSize,
                NoCache = true,
            },
            cancellationToken);
        var visible = new List<MediaFindRow>(page.Items.Count);
        foreach (var content in page.Items)
        {
            if (!await authorizer.CanAsync(admin.Principal, ContentOperation.Edit, content, cancellationToken))
            {
                continue;
            }

            visible.Add(new MediaFindRow(
                content.Id,
                content.Title.Length > 0 ? content.Title : Untitled,
                types.Find(content.Type) is { } type ? admin.Localize(type.PluginId, type.Label) : content.Type,
                clock.Date(content.PublishedAt ?? content.CreatedAt),
                statuses.Find(content.Status) is { } status ? admin.Localize(status.PluginId, status.Label) : content.Status));
        }

        return visible;
    }

    private static bool CanQueryType(IReadOnlySet<string> owned, ContentTypeDefinition type)
    {
        var capabilityType = type.CapabilityType ?? type.Name;
        return owned.Contains(Capabilities.Content(capabilityType, Capabilities.Edit))
            || owned.Contains(Capabilities.Content(capabilityType, Capabilities.EditOthers));
    }

    /// <summary>「全部日期」下拉的值与查询串 <c>m</c> 用的键：<c>yyyymm</c>。</summary>
    /// <param name="year">年。</param>
    /// <param name="month">月。</param>
    /// <returns>键。</returns>
    public static string MonthKey(int year, int month) => ((year * 100) + month).ToString(CultureInfo.InvariantCulture);

    /// <summary>「全部日期」下拉的显示名：zh_CN 的「%2$d 年 %1$s」配月名「10 月」，合起来「2026 年 10 月」。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="year">年。</param>
    /// <param name="month">月。</param>
    /// <returns>显示名。</returns>
    public static string MonthLabel(IStringLocalizer translator, int year, int month)
    {
        ArgumentNullException.ThrowIfNull(translator);
        return translator["Datepicker.Label", year, month].Value;
    }

    /// <summary>查询串 <c>attach</c>：逗号分隔的媒体 ID（批量附加时好几个）。</summary>
    /// <param name="raw">原文。</param>
    /// <returns>ID；一个都解不出为空。</returns>
    public static IReadOnlyList<long> ParseIds(string? raw)
    {
        if (raw is null)
        {
            return [];
        }

        var ids = new List<long>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 && !ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>查询串 <c>m</c>（<c>yyyymm</c>）→ 年月；<c>0</c>、空与不合法的都当「全部日期」。</summary>
    private static (int Year, int Month)? ParseMonth(string? raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        var year = value / 100;
        var month = value % 100;
        return year is >= 1000 and <= 9999 && month is >= 1 and <= 12 ? (year, month) : null;
    }

    /// <summary>列表模式的「上传至」列：这一页的媒体与它们挂着的内容一次查出来，再逐条按资源授权判能不能改。</summary>
    private async Task<List<MediaRow>> WithParentsAsync(List<MediaRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(static r => r.Item.Id)
            .Concat(rows.Select(static r => r.Item.AttachedTo).OfType<long>())
            .Distinct()
            .ToList();
        if (ids.Count == 0)
        {
            return rows;
        }

        var found = await contents.QueryAsync(
            new ContentQuery { Ids = ids, PageSize = Math.Min(ContentQuery.MaxPageSize, ids.Count), NoCache = true },
            cancellationToken);
        var byId = found.Items.ToDictionary(static c => c.Id);
        var parents = new Dictionary<long, MediaParent>();
        var result = new List<MediaRow>(rows.Count);
        foreach (var row in rows)
        {
            var canEdit = byId.TryGetValue(row.Item.Id, out var self)
                && await authorizer.CanAsync(admin.Principal, ContentOperation.Edit, self, cancellationToken);
            MediaParent? parent = null;
            if (row.Item.AttachedTo is { } parentId)
            {
                if (!parents.TryGetValue(parentId, out var cached))
                {
                    cached = await ParentAsync(parentId, byId.GetValueOrDefault(parentId), cancellationToken);
                    parents[parentId] = cached;
                }

                parent = cached;
            }

            result.Add(row with { Parent = parent, CanEdit = canEdit });
        }

        return result;
    }

    /// <summary>一条「上传至」的内容（照 <c>column_parent</c>）：能编辑且类型在后台出现时给编辑地址，只能读时只出标题，连读都不行时「（私密文章）」。</summary>
    private async Task<MediaParent> ParentAsync(long id, Content? content, CancellationToken cancellationToken)
    {
        if (content is null)
        {
            return new MediaParent(id, Untitled, null, false);
        }

        var title = content.Title.Length > 0 ? content.Title : Untitled;
        if (types.Find(content.Type) is { ShowInAdmin: true }
            && await authorizer.CanAsync(admin.Principal, ContentOperation.Edit, content, cancellationToken))
        {
            return new MediaParent(id, title, AdminPaths.ContentEdit(content.Type, id));
        }

        return await authorizer.CanAsync(admin.Principal, ContentOperation.Read, content, cancellationToken)
            ? new MediaParent(id, title, null)
            : new MediaParent(id, Untitled, null, false);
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
            Parent = item.AttachedTo is { } parentId ? await ParentAsync(parentId, await contents.GetAsync(parentId, cancellationToken), cancellationToken) : null,
            CanEdit = canEdit,
            CanDelete = await authorizer.CanAsync(admin.Principal, ContentOperation.Delete, content, cancellationToken),
            Usage = canEdit && query.Text("usage") == "1"
                ? await usage.FindAsync(id, admin.Principal,
                    long.TryParse(query.Text("usageAfter"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var after) ? Math.Max(0, after) : 0,
                    cancellationToken: cancellationToken)
                : null,
        };
    }
}
