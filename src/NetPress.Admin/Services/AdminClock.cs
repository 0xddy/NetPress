using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Admin.Services;

/// <summary>
/// 后台用的日期与时间格式（常规选项里的 <see cref="GeneralSettings.DateFormat"/> / <see cref="GeneralSettings.TimeFormat"/> /
/// <see cref="GeneralSettings.WeekStart"/>），每个 Shell 一份。
/// </summary>
/// <remarks>
/// <see cref="AdminClock"/> 的格式化方法在 Razor 渲染路径上是同步的，不能在里面读库，所以格式放在这里：
/// 每次渲染后台页面时由 <c>AdminApp</c> 读一次设置存进来（页面、REST、命令行谁改的都在下一个页面生效）；
/// 不渲染页面的请求（动作端点返回的 JSON）用上一次存进来的值，没存过就是缺省格式。
/// </remarks>
public sealed class AdminFormats
{
    private volatile GeneralSettings _current = new();

    /// <summary>当前格式。</summary>
    public GeneralSettings Current => _current;

    /// <summary>存一份刚读到的设置。</summary>
    /// <param name="settings">设置。</param>
    public void Set(GeneralSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _current = settings;
    }
}

/// <summary>
/// 后台显示时间：一律换算到站点时区，按常规选项里的日期 / 时间格式与站点语言写；列表里「今天 17:01 / 昨天 16:05」用相对写法，
/// 悬停给完整时间与偏移。请求作用域。
/// </summary>
/// <param name="time">时间源。</param>
/// <param name="site">站点信息（时区与语言）。</param>
/// <param name="formats">格式缓存。</param>
/// <param name="general">常规设置（<see cref="ReadFormatsAsync"/> 用）。</param>
/// <param name="translator">翻译器。</param>
public sealed class AdminClock(TimeProvider time, ISiteInfo site, AdminFormats formats, IGeneralSettings general, IStringLocalizer translator)
{
    private TimeZoneInfo? _zone;
    private CultureInfo? _culture;

    /// <summary>站点时区。</summary>
    public TimeZoneInfo Zone => _zone ??= Resolve(site.Current.TimeZone);

    /// <summary>站点语言的区域性（格式串里的 <c>tt</c>、月份名按它写）；不认识的语言按 <c>zh-CN</c>。</summary>
    public CultureInfo Culture => _culture ??= ResolveCulture(site.Current.Locale);

    /// <summary>当前的日期与时间格式（常规选项）。</summary>
    public GeneralSettings Formats => formats.Current;

    /// <summary>读一遍常规设置存进 <see cref="AdminFormats"/>：每渲染一个后台页面调一次（<c>AdminApp</c>）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    public async Task ReadFormatsAsync(CancellationToken cancellationToken = default) =>
        formats.Set(await general.GetAsync(cancellationToken));

    /// <summary>某个时刻的日期（常规选项的日期格式）。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Date(DateTimeOffset value) => Write(Local(value), Formats.DateFormat, GeneralSettings.DateFormats[0]);

    /// <summary>某个时刻的时刻（常规选项的时间格式）。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Time(DateTimeOffset value) => Write(Local(value), Formats.TimeFormat, GeneralSettings.TimeFormats[0]);

    /// <summary>
    /// 表单里站点时区的本地时间写法：原生 <c>datetime-local</c> 交上来的 <c>yyyy-MM-ddTHH:mm</c>，
    /// 与 npui 日期选择器显示并提交的 <c>yyyy-MM-dd HH:mm</c>（各自可带秒）。
    /// </summary>
    public static readonly string[] LocalFormats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"];

    /// <summary>站点时区现在相对 UTC 的偏移（分钟）：后台页面放在 <c>&lt;meta name="np-utc-offset"&gt;</c> 里给日期选择器算「现在」。</summary>
    public int OffsetMinutes => (int)Zone.GetUtcOffset(time.GetUtcNow()).TotalMinutes;

    /// <summary>站点时区里的现在。</summary>
    public DateTimeOffset Now => TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone);

    /// <summary>换算到站点时区。</summary>
    /// <param name="value">任意偏移的时间。</param>
    /// <returns>站点时区的时间。</returns>
    public DateTimeOffset Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, Zone);

    /// <summary>短写法：今天 / 昨天把日期换成相对词，更早写日期；时刻一律按时间格式。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Brief(DateTimeOffset value)
    {
        var local = Local(value);
        var days = (Now.Date - local.Date).Days;
        return days switch
        {
            0 => translator["Format.Today", Time(value)].Value,
            1 => translator["AdminClock.Yesterday", Time(value)].Value,
            _ => Listed(value),
        };
    }

    /// <summary>列表里的写法（同 WordPress 列表的「日期格式 时间格式」）：<c>2026年10月25日 17:03</c>。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Listed(DateTimeOffset value) => Date(value) + " " + Time(value);

    /// <summary>完整写法（悬停提示）：列表写法 + 时区偏移。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Full(DateTimeOffset value)
    {
        var offset = Local(value).Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return Listed(value) + $" (UTC{sign}{offset:hh\\:mm})";
    }

    /// <summary>后台数据表格用的紧凑等宽写法（按站点时区输出 24 小时制）：<c>2026-11-17 22:21</c>。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Tabular(DateTimeOffset value) =>
        Local(value).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>后台数据表格用的完整悬停写法（按站点时区输出 24 小时制，精确到秒与该时刻的时区偏移）：<c>2026-11-17 22:21:08 (UTC+08:00)</c>。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string TabularFull(DateTimeOffset value) =>
        Local(value).ToString("yyyy-MM-dd HH:mm:ss '(UTC'zzz')'", CultureInfo.InvariantCulture);

    /// <summary>按某个格式串写一个时刻；格式串不合法（别的入口写进设置的）时退回缺省格式，不让整页 500。</summary>
    /// <param name="value">时间。</param>
    /// <param name="format">格式串。</param>
    /// <returns>文字。</returns>
    public string Write(DateTimeOffset value, string format) => Write(Local(value), format, GeneralSettings.DateFormats[0]);

    /// <summary>格式串能不能用来写时间（保存设置时的校验）。</summary>
    /// <param name="format">格式串。</param>
    /// <returns>能用为 <see langword="true"/>。</returns>
    public static bool IsValidFormat(string? format) => GeneralSettings.IsValidFormat(format);

    private string Write(DateTimeOffset local, string format, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(format))
        {
            try
            {
                return local.ToString(format, Culture);
            }
            catch (FormatException)
            {
                // 别的入口（REST、命令行、插件）写进了用不了的格式串：退回缺省，不让整页 500
            }
        }

        return local.ToString(fallback, Culture);
    }

    private static CultureInfo ResolveCulture(string? locale)
    {
        if (!string.IsNullOrWhiteSpace(locale))
        {
            try
            {
                return CultureInfo.GetCultureInfo(locale, predefinedOnly: true);
            }
            catch (CultureNotFoundException)
            {
                // 不认识的语言：按 zh-CN 写
            }
        }

        return CultureInfo.GetCultureInfo("zh-CN");
    }

    private static TimeZoneInfo Resolve(string id) =>
        !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
            ? zone
            : TimeZoneInfo.Utc;
}
