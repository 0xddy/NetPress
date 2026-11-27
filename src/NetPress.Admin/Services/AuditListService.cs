using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Localization;
using NetPress.Audit;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>详情里的一行改动（字段、之前、之后）。</summary>
/// <param name="Field">字段名（原样，等宽显示）。</param>
/// <param name="Label">字段的中文名。</param>
/// <param name="Before">之前的值；新增为 <see langword="null"/>。</param>
/// <param name="After">之后的值；删除为 <see langword="null"/>。</param>
public sealed record AuditDiffRow(string Field, string Label, string? Before, string? After);

/// <summary>审计表格的一行。</summary>
public sealed record AuditListRow
{
    /// <summary>记录。</summary>
    public required AuditEntry Entry { get; init; }

    /// <summary>时刻（站点时区的 <c>HH:mm</c>）。</summary>
    public required string Time { get; init; }

    /// <summary>完整时间（悬停提示）。</summary>
    public required string FullTime { get; init; }

    /// <summary>动作人显示名；系统为 <see langword="null"/>。</summary>
    public string? UserName { get; init; }

    /// <summary>动作标签：文字与色调。</summary>
    public required (string Label, NpTone Tone) Action { get; init; }

    /// <summary>对象类型的中文名（「文章」「用户」「设置」）。</summary>
    public required string TypeLabel { get; init; }

    /// <summary>对象的显示名：标题，没有标题时是 <c>#ID</c>。</summary>
    public required string ObjectLabel { get; init; }

    /// <summary>对象的编辑页地址；不可点为 <see langword="null"/>。</summary>
    public string? ObjectUrl { get; init; }

    /// <summary>详情里的改动行。</summary>
    public IReadOnlyList<AuditDiffRow> Diff { get; init; } = [];

    /// <summary>原始详情 JSON（缩进过）；没有详情为 <see langword="null"/>。</summary>
    public string? Json { get; init; }

    /// <summary>是否有可展开的详情。</summary>
    public bool HasDetails => Diff.Count > 0 || Json is not null;
}

/// <summary>日期分组的标题行（「今天 · 10 月 23 日」）。</summary>
/// <param name="Label">标题。</param>
/// <param name="Rows">这一天的行。</param>
public sealed record AuditDayGroup(string Label, IReadOnlyList<AuditListRow> Rows);

/// <summary>筛选芯片。</summary>
/// <param name="Key">芯片前面的键名。</param>
/// <param name="Value">值。</param>
/// <param name="RemoveUrl">去掉它的地址。</param>
public sealed record AuditChip(string Key, string Value, string RemoveUrl);

/// <summary>审计日志页（35 P26）的数据。</summary>
public sealed record AuditListModel
{
    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>按天分组的行。</summary>
    public required IReadOnlyList<AuditDayGroup> Groups { get; init; }

    /// <summary>结果页。</summary>
    public required AuditPage Page { get; init; }

    /// <summary>开始日期输入框的值（<c>yyyy-MM-dd</c>）。</summary>
    public string? From { get; init; }

    /// <summary>结束日期输入框的值。</summary>
    public string? To { get; init; }

    /// <summary>用户下拉的选项（日志里出现过的动作人）。</summary>
    public required IReadOnlyList<NpOption> Users { get; init; }

    /// <summary>对象类型下拉的选项。</summary>
    public required IReadOnlyList<NpOption> Types { get; init; }

    /// <summary>动作下拉的选项。</summary>
    public required IReadOnlyList<NpOption> Actions { get; init; }

    /// <summary>已选筛选的芯片。</summary>
    public required IReadOnlyList<AuditChip> Chips { get; init; }

    /// <summary>清除全部筛选后的地址。</summary>
    public required string ClearUrl { get; init; }

    /// <summary>「导出 CSV」的地址（REST，带当前筛选）。</summary>
    public required string ExportUrl { get; init; }

    /// <summary>是否有筛选在生效。</summary>
    public bool IsFiltered => Chips.Count > 0;
}

/// <summary>
/// 组装审计日志页（35 P26）：时间范围按站点时区折算成 UTC 查询、用户 / 对象类型 / 动作下拉、按天分组、
/// 详情里把 <c>{字段: {before, after}}</c> 摊成改动表，「导出 CSV」指向 REST 的 <c>/api/v1/admin/audit.csv</c>。请求作用域。
/// </summary>
public sealed class AuditListService(IAuditLog audit, AdminClock clock, IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IStringLocalizer translator, IStringLocalizerFactory localizers)
{
    /// <summary>REST 的导出地址。</summary>
    public const string ExportPath = "/api/v1/admin/audit.csv";

    /// <summary>筛选用到的查询串参数。</summary>
    public static IReadOnlyList<string> FilterKeys { get; } = ["from", "to", "user", "objectType", "action", "q"];

    /// <summary>某个动作的文字与色调。</summary>
    /// <param name="action">动作名。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>文字与色调。</returns>
    public static (string Label, NpTone Tone) Describe(string action, IStringLocalizer translator) => action switch
    {
        AuditActions.Create => (translator["AccountPage.Create"].Value, NpTone.Success),
        AuditActions.Update => (translator["Linkoptions.Update"].Value, NpTone.Info),
        AuditActions.Delete => (translator["Common.Delete"].Value, NpTone.Danger),
        AuditActions.Status => (translator["Rows.Status"].Value, NpTone.Neutral),
        AuditActions.Publish => (translator["Content.Publish"].Value, NpTone.Success),
        AuditActions.Restore => (translator["DiagnosticsPage.Restore"].Value, NpTone.Info),
        AuditActions.Enable => (translator["DiscussionSettingsPage.Activate"].Value, NpTone.Success),
        AuditActions.Disable => (translator["PluginDetailPage.Deactivate"].Value, NpTone.Warning),
        AuditActions.Install => (translator["ThemeInstallPage.Install"].Value, NpTone.Info),
        AuditActions.Uninstall => (translator["AuditList.Uninstall"].Value, NpTone.Danger),
        AuditActions.Theme => (translator["Catalog.Themes"].Value, NpTone.Info),
        AuditActions.Settings => (translator["CommandPalette.Settings"].Value, NpTone.Info),
        AuditActions.Roles => (translator["AccountPage.Role"].Value, NpTone.Info),
        AuditActions.Login => (translator["Login.LogIn"].Value, NpTone.Neutral),
        _ => (action, NpTone.Neutral),
    };

    /// <summary>组装。</summary>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<AuditListModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var from = Date(query.Text("from"));
        var to = Date(query.Text("to"));
        var user = long.TryParse(query.Text("user"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId) ? userId : (long?)null;
        var objectType = query.Text("objectType");
        var action = query.Text("action");
        var filters = new AuditQuery
        {
            From = from is { } start ? Start(start) : null,
            To = to is { } end ? End(end) : null,
            UserId = user,
            ObjectType = objectType,
            Action = action,
            Search = query.Text("q"),
        };

        var page = await audit.QueryAsync(filters.Paged(query.Page, query.PageSize), cancellationToken);
        var actors = await audit.ActorsAsync(cancellationToken);

        var groups = new List<AuditDayGroup>();
        foreach (var day in page.Items.GroupBy(e => clock.Local(e.At).Date))
        {
            groups.Add(new AuditDayGroup(DayLabel(day.Key), [.. day.Select(Row)]));
        }

        var chips = new List<AuditChip>(4);
        if (from is not null || to is not null)
        {
            chips.Add(new AuditChip(translator["DateTimePicker.Time"].Value, translator["AuditList.To", from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? translator["AuditList.Oldest"].Value, to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? translator["Rows.Now"].Value].Value, query.Without(["from", "to"])));
        }

        if (user is { } selected)
        {
            chips.Add(new AuditChip(translator["PatternsPanel.User"].Value, UserLabel(actors, selected, translator), query.With("user", null)));
        }

        if (objectType is not null)
        {
            chips.Add(new AuditChip(translator["AuditLogPage.Object"].Value, TypeLabel(objectType), query.With("objectType", null)));
        }

        if (action is not null)
        {
            chips.Add(new AuditChip(translator["AuditLogPage.Action"].Value, Describe(action, translator).Label, query.With("action", null)));
        }

        return new AuditListModel
        {
            Query = query,
            Groups = groups,
            Page = page,
            From = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            To = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Users = UserOptions(actors, translator),
            Types = TypeOptions(),
            Actions = [.. AuditActions.All.Select(a => new NpOption(a, Describe(a, translator).Label))],
            Chips = chips,
            ClearUrl = query.Without(FilterKeys),
            ExportUrl = ExportUrl(filters),
        };
    }

    /// <summary>导出地址：和列表一样的筛选，时间用 UTC 时刻，免得服务端再猜时区。</summary>
    private static string ExportUrl(AuditQuery filters)
    {
        var url = new StringBuilder(ExportPath);
        var first = true;
        void Add(string key, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            url.Append(first ? '?' : '&').Append(key).Append('=').Append(Uri.EscapeDataString(value));
            first = false;
        }

        Add("from", filters.From?.ToString("O", CultureInfo.InvariantCulture));
        Add("to", filters.To?.ToString("O", CultureInfo.InvariantCulture));
        Add("user", filters.UserId?.ToString(CultureInfo.InvariantCulture));
        Add("objectType", filters.ObjectType);
        Add("action", filters.Action);
        Add("q", filters.Search);
        return url.ToString();
    }

    private AuditListRow Row(AuditEntry entry)
    {
        var diff = Diff(entry, translator);
        return new AuditListRow
        {
            Entry = entry,
            Time = clock.Local(entry.At).ToString("HH:mm", CultureInfo.InvariantCulture),
            FullTime = clock.Full(entry.At),
            UserName = string.IsNullOrEmpty(entry.UserName) ? null : entry.UserName,
            Action = Describe(entry.Action, translator),
            TypeLabel = TypeLabel(entry.ObjectType),
            ObjectLabel = entry.ObjectTitle is { Length: > 0 } title ? title : entry.ObjectId is { Length: > 0 } id ? "#" + id : "—",
            ObjectUrl = ObjectUrl(entry),
            Diff = diff,
            Json = Pretty(entry),
        };
    }

    /// <summary>对象的编辑页地址：内容与用户可点，已删除的与其它类型不可点。</summary>
    private string? ObjectUrl(AuditEntry entry)
    {
        if (entry.Action == AuditActions.Delete || entry.ObjectId is not { Length: > 0 } objectId)
        {
            return null;
        }

        if (!long.TryParse(objectId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        if (AuditObjectTypes.Group(entry.ObjectType) == "content" && AuditObjectTypes.Subtype(entry.ObjectType) is { } type)
        {
            return types.Find(type) is { ShowInAdmin: true } ? AdminPaths.ContentEdit(type, id) : null;
        }

        return entry.ObjectType == AuditObjectTypes.User ? AdminPaths.UserEdit(id) : null;
    }

    private string TypeLabel(string objectType)
    {
        var subtype = AuditObjectTypes.Subtype(objectType);
        return AuditObjectTypes.Group(objectType) switch
        {
            "content" when subtype is not null => types.Find(subtype) is { } type ? localizers.Create(type.PluginId, string.Empty)[type.Label].Value : subtype,
            "term" when subtype is not null => taxonomies.Find(subtype) is { } taxonomy ? localizers.Create(taxonomy.PluginId, string.Empty)[taxonomy.Label].Value : subtype,
            AuditObjectTypes.User => translator["PatternsPanel.User"].Value,
            AuditObjectTypes.Media => translator["InserterLibrary.Media"].Value,
            AuditObjectTypes.Comment => translator["Rows.Comment"].Value,
            AuditObjectTypes.Plugin => translator["PluginsPanel.Plugins"].Value,
            AuditObjectTypes.Theme => translator["Catalog.Themes"].Value,
            AuditObjectTypes.Settings => translator["CommandPalette.Settings"].Value,
            AuditObjectTypes.Role => translator["AccountPage.Role"].Value,
            _ => objectType,
        };
    }

    private List<NpOption> TypeOptions()
    {
        var options = new List<NpOption>();
        foreach (var type in types.All.Where(static t => t.ShowInAdmin))
        {
            options.Add(new NpOption(AuditObjectTypes.Content(type.Name), localizers.Create(type.PluginId, string.Empty)[type.Label].Value));
        }

        foreach (var taxonomy in taxonomies.All)
        {
            options.Add(new NpOption(AuditObjectTypes.Term(taxonomy.Name), localizers.Create(taxonomy.PluginId, string.Empty)[taxonomy.Label].Value));
        }

        options.Add(new NpOption(AuditObjectTypes.Comment, translator["Rows.Comment"].Value));
        options.Add(new NpOption(AuditObjectTypes.Media, translator["InserterLibrary.Media"].Value));
        options.Add(new NpOption(AuditObjectTypes.User, translator["PatternsPanel.User"].Value));
        options.Add(new NpOption(AuditObjectTypes.Role, translator["AccountPage.Role"].Value));
        options.Add(new NpOption(AuditObjectTypes.Theme, translator["Catalog.Themes"].Value));
        options.Add(new NpOption(AuditObjectTypes.Plugin, translator["PluginsPanel.Plugins"].Value));
        options.Add(new NpOption(AuditObjectTypes.Settings, translator["CommandPalette.Settings"].Value));
        return options;
    }

    private static IReadOnlyList<NpOption> UserOptions(IReadOnlyList<AuditActor> actors, IStringLocalizer translator) =>
        [.. actors.Select(a => new NpOption((a.UserId ?? 0).ToString(CultureInfo.InvariantCulture), a.UserId is null ? translator["AuditLogPage.System"].Value : a.UserName))];

    private static string UserLabel(IReadOnlyList<AuditActor> actors, long userId, IStringLocalizer translator) =>
        userId == 0
            ? translator["AuditLogPage.System"].Value
            : actors.FirstOrDefault(a => a.UserId == userId)?.UserName ?? userId.ToString(CultureInfo.InvariantCulture);

    /// <summary>详情里形如 <c>{字段: {before, after}}</c> 的部分摊成改动表；其它形状只在原始 JSON 里看。</summary>
    private static List<AuditDiffRow> Diff(AuditEntry entry, IStringLocalizer translator)
    {
        if (entry.Details is not { ValueKind: JsonValueKind.Object } details)
        {
            return [];
        }

        var rows = new List<AuditDiffRow>();
        foreach (var property in details.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object
                || !property.Value.TryGetProperty("before", out var before)
                || !property.Value.TryGetProperty("after", out var after))
            {
                continue;
            }

            rows.Add(new AuditDiffRow(property.Name, FieldLabel(property.Name, translator), Scalar(before), Scalar(after)));
        }

        return rows;
    }

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(),
    };

    private static string FieldLabel(string field, IStringLocalizer translator) => field switch
    {
        "title" => translator["Decorations.Title"].Value,
        "slug" => translator["AuditWriter.Permalinks"].Value,
        "excerpt" => translator["PostSummary.Excerpt"].Value,
        "body" => translator["Create.Content"].Value,
        "status" => translator["Rows.Status"].Value,
        "template" => translator["Rows.Templates"].Value,
        "locale" => translator["Common.Language"].Value,
        "authorId" => translator["Rows.Author"].Value,
        "parentId" => translator["Rows.Parent"].Value,
        "featuredMediaId" => translator["AuditWriter.FeaturedImage"].Value,
        "featuredImageUrl" => translator["AuditWriter.FeaturedImageUrl"].Value,
        "featuredImageAlt" => translator["AuditWriter.FeaturedImageAlt"].Value,
        "sortOrder" => translator["Rows.Order"].Value,
        "name" => translator["AuditWriter.Name"].Value,
        "description" => translator["Common.Description"].Value,
        "userName" => translator["AuditWriter.LoginName"].Value,
        "email" => translator["AuditWriter.Email"].Value,
        "displayName" => translator["AuditWriter.DisplayName"].Value,
        "bio" => translator["AuditWriter.BiographicalInfo"].Value,
        "avatarMediaId" => translator["AuditWriter.Avatar"].Value,
        "isLockedOut" => translator["ListView.Locked"].Value,
        "authorName" => translator["AuditWriter.AuthorName"].Value,
        "theme" => translator["Catalog.Themes"].Value,
        _ => field,
    };

    private static string? Pretty(AuditEntry entry)
    {
        if (entry.Details is not { } details || details.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            details.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private string DayLabel(DateTime day)
    {
        var today = clock.Now.Date;
        var days = (today - day).Days;
        var date = day.ToString(translator["AuditList.MMMD"].Value, CultureInfo.InvariantCulture);
        return days switch
        {
            0 => translator["AuditList.Today", date].Value,
            1 => translator["AuditList.Yesterday", date].Value,
            _ when day.Year == today.Year => date,
            _ => day.ToString(translator["AuditList.MMMDYyyy"].Value, CultureInfo.InvariantCulture),
        };
    }

    private static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : null;

    /// <summary>站点时区里当天的 00:00。</summary>
    private DateTimeOffset Start(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, clock.Zone.GetUtcOffset(local));
    }

    /// <summary>站点时区里当天的末尾。</summary>
    private DateTimeOffset End(DateOnly day)
    {
        var local = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, clock.Zone.GetUtcOffset(local)).AddTicks(-1);
    }
}
