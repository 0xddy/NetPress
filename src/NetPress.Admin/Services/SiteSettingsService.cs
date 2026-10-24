using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Sites;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>站点设置（常规）页上的一组值，字段名与 REST 的 <c>PUT /api/v1/settings/site</c> 一致。</summary>
/// <param name="Name">站点名。</param>
/// <param name="Description">副标题；空为 <see langword="null"/>。</param>
/// <param name="Url">主域名的完整基址。</param>
/// <param name="Locale">区域性，如 <c>zh-CN</c>。</param>
/// <param name="TimeZone">IANA 时区，如 <c>Asia/Shanghai</c>。</param>
public sealed record SiteSettingsInput(string Name, string? Description, string Url, string Locale, string TimeZone);

/// <summary>保存站点设置的结果。</summary>
/// <param name="FieldErrors">按字段名（<c>name</c> / <c>url</c> / <c>locale</c> / <c>timeZone</c>）的错误整句；空表示已保存。</param>
public sealed record SiteSettingsOutcome(IReadOnlyDictionary<string, string> FieldErrors)
{
    /// <summary>已保存。</summary>
    public bool Saved => FieldErrors.Count == 0;
}

/// <summary>
/// 站点设置（常规）页（35 P22）的数据：读当前值、拼语言与时区的下拉选项、读表单、校验与保存。
/// 校验规则与 REST 的 <c>PUT /api/v1/settings/site</c> 一致（地址要 http(s) 绝对地址、时区要系统认识），保存后刷新站点快照。请求作用域。
/// </summary>
/// <param name="store">站点行的读写。</param>
/// <param name="snapshots">站点快照（保存后刷新）。</param>
/// <param name="site">当前站点信息。</param>
/// <param name="db">核心库：只用来读站点行的更新时间（保存条的「上次保存」）。</param>
/// <param name="time">时间源（时区预览）。</param>
public sealed class SiteSettingsService(SiteStore store, SiteSnapshotProvider snapshots, ISiteInfo site, NetPressDbContext db, TimeProvider time)
{
    /// <summary>语言下拉里排在前面的常用区域性（规范没有给列表，按中文站点常见的几种排）。</summary>
    private static readonly string[] CommonLocales = ["zh-CN", "zh-TW", "en-US", "en-GB", "ja-JP", "ko-KR", "de-DE", "fr-FR", "es-ES"];

    /// <summary>当前已保存的值。</summary>
    public SiteSettingsInput Current()
    {
        var current = site.Current;
        return new SiteSettingsInput(current.Name, current.Description, current.Url, current.Locale, current.TimeZone);
    }

    /// <summary>从提交的表单里读一组值（都去掉首尾空白；副标题空串算没填）。</summary>
    /// <param name="form">表单。</param>
    /// <returns>用户填的值。</returns>
    public static SiteSettingsInput Read(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        var description = Field(form, "description");
        return new SiteSettingsInput(
            Field(form, "name"),
            string.IsNullOrEmpty(description) ? null : description,
            Field(form, "url"),
            Field(form, "locale"),
            Field(form, "timeZone"));
    }

    /// <summary>校验并保存；有一处不对就全都不保存，错误按字段返回。</summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<SiteSettingsOutcome> SaveAsync(SiteSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            errors["name"] = "要填站点名。";
        }

        if (!Uri.TryCreate(input.Url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            errors["url"] = "站点地址必须是 http(s) 绝对地址。";
        }

        if (string.IsNullOrWhiteSpace(input.Locale) || Culture(input.Locale) is null)
        {
            errors["locale"] = $"语言 {input.Locale} 不存在。";
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out _))
        {
            errors["timeZone"] = $"时区 {input.TimeZone} 不存在。";
        }

        if (errors.Count > 0)
        {
            return new SiteSettingsOutcome(errors);
        }

        await store.SaveAsync(input.Name, input.Url, input.Locale, input.TimeZone, input.Description, cancellationToken);
        snapshots.Refresh();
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

    /// <summary>语言下拉的选项：常用区域性在前，其余按本地名排序；<paramref name="current"/> 不在列表里也排在最前面。</summary>
    /// <param name="current">当前值。</param>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> Locales(string current)
    {
        var sort = StringComparer.Create(Culture(site.Current.Locale) ?? CultureInfo.InvariantCulture, ignoreCase: true);
        var options = new List<NpOption>();
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in CommonLocales)
        {
            if (Culture(name) is { } common && listed.Add(common.Name))
            {
                options.Add(new NpOption(common.Name, LocaleLabel(common), Group: "常用"));
            }
        }

        var rest = new List<NpOption>();
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            if (culture.Name.Length > 0 && !listed.Contains(culture.Name))
            {
                rest.Add(new NpOption(culture.Name, LocaleLabel(culture), Group: "全部"));
            }
        }

        rest.Sort((left, right) => sort.Compare(left.Label, right.Label));
        options.AddRange(rest);
        if (!string.IsNullOrEmpty(current) && !options.Exists(option => string.Equals(option.Value, current, StringComparison.OrdinalIgnoreCase)))
        {
            options.Insert(0, new NpOption(current, Culture(current) is { } known ? LocaleLabel(known) : current));
        }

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
            options.Add(new NpOption(id, $"{id}（UTC{Offset(offset)}，现在 {(now + offset).ToString("HH:mm", CultureInfo.InvariantCulture)}）"));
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

    private static string Field(IFormCollection form, string name) => form[name].ToString().Trim();

    private static string LocaleLabel(CultureInfo culture) => culture.NativeName + " · " + culture.Name;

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
