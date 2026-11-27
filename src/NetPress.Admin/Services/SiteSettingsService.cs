using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Kernel.Users;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>站点设置（常规）页上的一组值，站点那几项的字段名与 REST 的 <c>PUT /api/v1/settings/site</c> 一致。</summary>
/// <param name="Name">站点名。</param>
/// <param name="Description">副标题；空为 <see langword="null"/>。</param>
/// <param name="Url">主域名的完整基址。</param>
/// <param name="AdminEmail">管理员邮箱（<see cref="GeneralSettings.AdminEmail"/>）；没设过取第一个管理员的邮箱。</param>
/// <param name="Membership">任何人都可以注册。</param>
/// <param name="DefaultRole">新用户默认角色。</param>
/// <param name="DateFormat">日期格式（.NET 格式串）。</param>
/// <param name="TimeFormat">时间格式。</param>
/// <param name="WeekStart">一周开始于。</param>
/// <param name="Locale">区域性，如 <c>zh-CN</c>。</param>
/// <param name="TimeZone">IANA 时区，如 <c>Asia/Shanghai</c>。</param>
public sealed record SiteSettingsInput(
    string Name,
    string? Description,
    string Url,
    string AdminEmail,
    bool Membership,
    string DefaultRole,
    string DateFormat,
    string TimeFormat,
    DayOfWeek WeekStart,
    string Locale,
    string TimeZone)
{
    /// <summary>选中的站点图标；0 表示移除，负值表示表单值无效。</summary>
    public long IconId { get; init; }

    /// <summary>打开表单时的图标，用于并发检测。</summary>
    public long PreviousIconId { get; init; }

    /// <summary>多域名模式：有 HTTP 请求时公开输出地址是否跟随当前请求域名。</summary>
    public bool UrlFromRequest { get; init; } = true;
}

/// <summary>日期 / 时间格式的一个预设：格式串与按当前时间的预览。</summary>
/// <param name="Format">格式串。</param>
/// <param name="Preview">按站点时区与语言写出来的样子。</param>
public sealed record FormatChoice(string Format, string Preview);

/// <summary>保存站点设置的结果。</summary>
/// <param name="FieldErrors">按字段名（<c>name</c> / <c>url</c> / <c>adminEmail</c> / <c>defaultRole</c> / <c>dateFormat</c> / <c>timeFormat</c> / <c>weekStart</c> / <c>locale</c> / <c>timeZone</c>）的错误整句；空表示已保存。</param>
public sealed record SiteSettingsOutcome(IReadOnlyDictionary<string, string> FieldErrors)
{
    /// <summary>已保存。</summary>
    public bool Saved => FieldErrors.Count == 0;
}

/// <summary>
/// 站点设置（常规）页（35 P22）的数据：读当前值、拼语言与时区的下拉选项、读表单、校验与保存。
/// 站点那几项的校验规则与 REST 的 <c>PUT /api/v1/settings/site</c> 一致（地址要 http(s) 绝对地址、时区要系统认识），保存后刷新站点快照；
/// 管理员邮箱存在设置表的 <c>netpress.general</c> 里（通知模块读它）。请求作用域。
/// </summary>
/// <param name="store">站点行的读写。</param>
/// <param name="snapshots">站点快照（保存后刷新）。</param>
/// <param name="site">当前站点信息。</param>
/// <param name="general">常规设置（管理员邮箱、注册、默认角色、日期与时间格式）。</param>
/// <param name="roles">角色目录（默认角色的下拉与校验）。</param>
/// <param name="users">用户目录（没设过管理员邮箱时取第一个管理员的）。</param>
/// <param name="clock">后台时钟（格式预览按站点时区与语言算）。</param>
/// <param name="db">核心库：只用来读站点行的更新时间（保存条的「上次保存」）。</param>
/// <param name="time">时间源（时区预览）。</param>
/// <param name="translator">翻译器。</param>
/// <param name="cache">站点图标变更时失效前台缓存。</param>
/// <param name="currentUser">当前用户（校验默认角色与开放注册的权限）。</param>
/// <param name="capabilities">能力检查器。</param>
public sealed class SiteSettingsService(
    SiteStore store,
    SiteSnapshotProvider snapshots,
    ISiteInfo site,
    IGeneralSettings general,
    IRoleDirectory roles,
    IUserDirectory users,
    AdminClock clock,
    NetPressDbContext db,
    TimeProvider time,
    IStringLocalizer translator,
    IObjectCache cache,
    ICurrentUser currentUser,
    ICapabilityChecker capabilities)
{
    /// <summary>日期 / 时间格式单选里「自定义」那一项的值（同 WordPress 的 <c>\c\u\s\t\o\m</c>）。</summary>
    public const string Custom = "custom";

    /// <summary>当前已保存的值；管理员邮箱没设过时填第一个管理员的邮箱。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面上的值。</returns>
    public async Task<SiteSettingsInput> CurrentAsync(CancellationToken cancellationToken = default)
    {
        var current = snapshots.Current;
        var settings = await general.GetAsync(cancellationToken);
        return new SiteSettingsInput(
            current.Name,
            current.Description,
            current.PrimaryUrl,
            settings.AdminEmail ?? await FirstAdminEmailAsync(cancellationToken),
            settings.Membership,
            settings.DefaultRole,
            settings.DateFormat,
            settings.TimeFormat,
            settings.WeekStart,
            current.Locale,
            current.TimeZone)
        {
            IconId = current.IconId ?? 0,
            PreviousIconId = current.IconId ?? 0,
            UrlFromRequest = settings.UrlFromRequest,
        };
    }

    /// <summary>新用户默认角色的下拉选项（全部角色，核心的在前）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>选项。</returns>
    public async Task<IReadOnlyList<NpOption>> Roles(CancellationToken cancellationToken = default) =>
        [.. (await roles.AllAsync(cancellationToken)).Select(role => new NpOption(role.Name, CoreRoleLabels.Translate(translator, role.Label)))];

    /// <summary>一周开始于的下拉选项（按站点语言写星期名，值是 <see cref="DayOfWeek"/> 的数字）。</summary>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> WeekDays()
    {
        var names = clock.Culture.DateTimeFormat.DayNames;
        return [.. Enumerable.Range(0, 7).Select(day => new NpOption(day.ToString(CultureInfo.InvariantCulture), names[day]))];
    }

    /// <summary>日期格式的预设与各自的预览。</summary>
    /// <returns>预设。</returns>
    public IReadOnlyList<FormatChoice> DateFormats() => [.. GeneralSettings.DateFormats.Select(f => new FormatChoice(f, Preview(f)))];

    /// <summary>时间格式的预设与各自的预览。</summary>
    /// <returns>预设。</returns>
    public IReadOnlyList<FormatChoice> TimeFormats() => [.. GeneralSettings.TimeFormats.Select(f => new FormatChoice(f, Preview(f)))];

    /// <summary>某个格式串此刻写出来的样子（站点时区与语言）；格式串不合法为空串。</summary>
    /// <param name="format">格式串。</param>
    /// <returns>预览。</returns>
    public string Preview(string format) => AdminClock.IsValidFormat(format) ? clock.Write(clock.Now, format) : "";

    /// <summary>从提交的表单里读一组值（都去掉首尾空白；副标题空串算没填）。</summary>
    /// <param name="form">表单。</param>
    /// <param name="current">当前已保存的值：单选没选、数字读不出来时按它兜底。</param>
    /// <returns>用户填的值。</returns>
    public static SiteSettingsInput Read(IFormCollection form, SiteSettingsInput current)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(current);
        var description = Field(form, "description");
        return new SiteSettingsInput(
            Field(form, "name"),
            string.IsNullOrEmpty(description) ? null : description,
            Field(form, "url"),
            Field(form, "adminEmail"),
            form.ContainsKey("membership"),
            Field(form, "defaultRole") is { Length: > 0 } role ? role : current.DefaultRole,
            Chosen(form, "dateFormat", current.DateFormat),
            Chosen(form, "timeFormat", current.TimeFormat),
            int.TryParse(Field(form, "weekStart"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var day) && day is >= 0 and <= 6 ? (DayOfWeek)day : current.WeekStart,
            Field(form, "locale"),
            Field(form, "timeZone"))
        {
            IconId = ReadIcon(form, "iconId", current.IconId),
            PreviousIconId = ReadIcon(form, "previousIconId", current.PreviousIconId),
            UrlFromRequest = form.ContainsKey("urlFromRequest"),
        };
    }

    private static long ReadIcon(IFormCollection form, string key, long fallback) =>
        !form.ContainsKey(key) ? fallback : long.TryParse(Field(form, key), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : -1;

    /// <summary>校验并保存；有一处不对就全都不保存，错误按字段返回。</summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteSettingsOutcome> SaveAsync(SiteSettingsInput input, CancellationToken cancellationToken = default)
    {
        var outcome = await ValidateAsync(input, cancellationToken);
        if (!outcome.Saved)
        {
            return outcome;
        }

        if (input.IconId == input.PreviousIconId)
        {
            await store.SaveAsync(input.Name, input.Url, input.Locale, input.TimeZone, input.Description, cancellationToken);
        }
        else
        {
            var identity = await store.UpdateGeneralWithIconAsync(input.Name, input.Description, input.Url, input.Locale, input.TimeZone,
                input.IconId, input.PreviousIconId, cancellationToken);
            if (identity != SiteIdentityWrite.Saved)
            {
                return new SiteSettingsOutcome(new Dictionary<string, string>
                {
                    ["iconId"] = identity == SiteIdentityWrite.InvalidImage
                        ? translator["SiteIcon.ChooseSquareImage"].Value
                        : translator["SiteIcon.ChangedElsewhere"].Value,
                });
            }
            cache.RemoveByTag(CacheTags.Shell);
        }
        var existingGeneral = await general.GetAsync(cancellationToken);
        await general.SaveAsync(
            existingGeneral with
            {
                AdminEmail = input.AdminEmail.Length == 0 ? null : input.AdminEmail,
                Membership = input.Membership,
                DefaultRole = input.DefaultRole,
                DateFormat = input.DateFormat,
                TimeFormat = input.TimeFormat,
                WeekStart = input.WeekStart,
                UrlFromRequest = input.UrlFromRequest,
            },
            cancellationToken);
        await snapshots.RefreshAfterSaveAsync();
        return outcome;
    }

    /// <summary>只校验不保存（「预览」动作，与 REST 的 PUT 同一套规则）。</summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteSettingsOutcome> ValidateAsync(SiteSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input.IconId < 0 || input.PreviousIconId < 0)
        {
            errors["iconId"] = translator["SiteIcon.ChooseSquareImage"].Value;
        }
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            errors["name"] = translator["SiteSettings.EnterASiteTitle"].Value;
        }

        if (!Uri.TryCreate(input.Url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            errors["url"] = translator["SiteSettings.TheSiteAddressMustBeAnAbsoluteHttpSURL"].Value;
        }

        // 留空就是不单独指定，通知发给第一个管理员
        if (input.AdminEmail.Length > 0 && (!System.Net.Mail.MailAddress.TryCreate(input.AdminEmail, out var address) || address.Address != input.AdminEmail))
        {
            errors["adminEmail"] = translator["CommentEdit.TheEmailAddressIsInvalid"].Value;
        }

        if (await roles.FindAsync(input.DefaultRole, cancellationToken) is null)
        {
            errors["defaultRole"] = translator["SiteSettings.RoleDoesNotExist", input.DefaultRole].Value;
        }
        else
        {
            var existingGeneral = await general.GetAsync(cancellationToken);
            if (await UserSecurityPolicy.RequiresPromoteForRegistrationSettingsAsync(
                    currentUser.Principal,
                    existingGeneral.Membership,
                    existingGeneral.DefaultRole,
                    input.Membership,
                    input.DefaultRole,
                    capabilities,
                    cancellationToken))
            {
                errors["defaultRole"] = translator["SiteSettings.ChangingRegistrationRoleRequiresPromote"].Value;
            }
        }

        if (!AdminClock.IsValidFormat(input.DateFormat))
        {
            errors["dateFormat"] = translator["SiteSettings.TheDateFormatIsInvalid"].Value;
        }

        if (!AdminClock.IsValidFormat(input.TimeFormat))
        {
            errors["timeFormat"] = translator["SiteSettings.TheTimeFormatIsInvalid"].Value;
        }

        if (input.WeekStart is < DayOfWeek.Sunday or > DayOfWeek.Saturday)
        {
            errors["weekStart"] = translator["SiteSettings.TheWeekStartDayIsNotValid"].Value;
        }

        if (string.IsNullOrWhiteSpace(input.Locale) || Culture(input.Locale) is null)
        {
            errors["locale"] = translator["SiteSettings.LanguageDoesNotExist", input.Locale].Value;
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out _))
        {
            errors["timeZone"] = translator["SiteSettings.TheTimezoneDoesNotExist", input.TimeZone].Value;
        }

        return new SiteSettingsOutcome(errors);
    }

    /// <summary>站点行上次改动的时间（保存条的「上次保存」）；没有站点行、或者安装时写进去之后还没人改过（版本号还是 0）为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>时间（UTC）。</returns>
    public async Task<DateTimeOffset?> LastSavedAsync(CancellationToken cancellationToken = default)
    {
        var row = await db.Sites.AsNoTracking().OrderBy(static s => s.Id).Select(static s => new { s.Version, s.UpdatedAt }).FirstOrDefaultAsync(cancellationToken);
        return row is null || row.Version == 0 ? null : new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc));
    }

    /// <summary>
    /// 语言下拉的选项（照 WordPress 的 <c>WPLANG</c>）：「已安装」「可用」两组，文字是各自的本地名（<see cref="SiteLanguages"/>）；
    /// <paramref name="current"/> 不在列表里（从 REST 存进来的其他区域性）时排在最前面。
    /// </summary>
    /// <param name="translator">翻译器（分组名）。</param>
    /// <param name="current">当前值。</param>
    /// <returns>选项。</returns>
    public static IReadOnlyList<NpOption> Locales(IStringLocalizer translator, string current)
    {
        ArgumentNullException.ThrowIfNull(translator);
        var options = new List<NpOption>();
        if (!string.IsNullOrEmpty(current)
            && !SiteLanguages.Installed.Concat(SiteLanguages.Available).Any(language => string.Equals(language.Code, current, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new NpOption(current, Culture(current)?.NativeName ?? current) { Lang = current });
        }

        options.AddRange(SiteLanguages.Installed.Select(language => new NpOption(language.Code, language.Name, Group: translator["Plugins.InstalledStatus"].Value) { Lang = language.Code }));
        options.AddRange(SiteLanguages.Available.Select(language => new NpOption(language.Code, language.Name, Group: translator["SiteSettings.Available"].Value) { Lang = language.Code }));
        return options;
    }

    /// <summary>时区下拉的选项：系统时区的 IANA id，文字带当前偏移与此刻时间（「Asia/Shanghai（UTC+08:00，现在 21:30）」），按偏移排序；<paramref name="current"/> 不在列表里也排在最前面。</summary>
    /// <param name="current">当前值。</param>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> TimeZones(string current)
    {
        var now = time.GetUtcNow();
        var zones = new List<(string Id, TimeSpan Offset)>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (IanaId(zone) is { } id && listed.Add(id))
            {
                zones.Add((id, zone.GetUtcOffset(now)));
            }
        }

        zones.Sort(static (left, right) => left.Offset != right.Offset
            ? left.Offset.CompareTo(right.Offset)
            : string.CompareOrdinal(left.Id, right.Id));
        var options = new List<NpOption>(zones.Count + 1);
        if (!string.IsNullOrEmpty(current) && !listed.Contains(current))
        {
            options.Add(new NpOption(current, current));
        }

        foreach (var (id, offset) in zones)
        {
            options.Add(new NpOption(id, translator["SiteSettings.UTCNow", id, Offset(offset), (now + offset).ToString("HH:mm", CultureInfo.InvariantCulture)].Value));
        }

        return options;
    }

    /// <summary>某个时区里此刻的完整时间（「2026-10-23 星期五 17:05」）；时区不认识就按 UTC 算。</summary>
    /// <param name="timeZone">IANA 时区。</param>
    /// <returns>文字。</returns>
    public string Now(string timeZone)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found) ? found : TimeZoneInfo.Utc;
        var culture = Culture(site.Current.Locale) ?? CultureInfo.GetCultureInfo("zh-CN");
        return TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).ToString("yyyy-MM-dd dddd HH:mm", culture);
    }

    /// <summary>第一个管理员的邮箱（按登录名排序，取第一个有邮箱的）；站点里没有管理员就空。</summary>
    private async Task<string> FirstAdminEmailAsync(CancellationToken cancellationToken)
    {
        var administrators = await users.QueryAsync(new UserQuery { Role = CoreRoles.Administrator, Order = UserOrder.UserName, PageSize = 20 }, cancellationToken);
        return administrators.Items.Select(static user => user.Email).FirstOrDefault(static email => !string.IsNullOrWhiteSpace(email)) ?? "";
    }

    /// <summary>读一组「预设单选 + 自定义输入框」：选了「自定义」取输入框，单选没来取当前值。</summary>
    private static string Chosen(IFormCollection form, string name, string fallback)
    {
        var chosen = Field(form, name);
        if (chosen == Custom)
        {
            return Field(form, name + "Custom");
        }

        return chosen.Length > 0 ? chosen : fallback;
    }

    private static string Field(IFormCollection form, string name) => form[name].ToString().Trim();

    private static string Offset(TimeSpan offset) => (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString("hh\\:mm", CultureInfo.InvariantCulture);

    /// <summary>系统时区的 IANA id；Windows 上的 id 换算成 IANA，换不出来的不列。</summary>
    private static string? IanaId(TimeZoneInfo zone) =>
        zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : null;

    /// <summary>认识的区域性；不认识为 <see langword="null"/>。</summary>
    private static CultureInfo? Culture(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        try
        {
            return CultureInfo.GetCultureInfo(name, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
