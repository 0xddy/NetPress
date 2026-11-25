namespace NetPress.Settings;

/// <summary>
/// 「常规」设置里站点行之外的那几项（WordPress options-general.php 的 admin_email / users_can_register / default_role / date_format / time_format / start_of_week），
/// 存在设置键 <see cref="Key"/> 的 JSON 对象里；没存过的属性取缺省。
/// </summary>
public sealed record GeneralSettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.general";

    /// <summary>管理员电子邮箱（评论审核等通知发到这里）；空为没单独指定（用第一个管理员的）。</summary>
    public string? AdminEmail { get; init; }

    /// <summary>成员资格：任何人都可以注册（前台 <c>/account/register</c> 开不开）。</summary>
    public bool Membership { get; init; }

    /// <summary>新用户默认角色。</summary>
    public string DefaultRole { get; init; } = "subscriber";

    /// <summary>日期格式（.NET 自定义格式串，如 <c>yyyy年M月d日</c>）。</summary>
    public string DateFormat { get; init; } = "yyyy年M月d日";

    /// <summary>时间格式（.NET 自定义格式串）；缺省 <c>tth:mm</c>，按中文区域写出来是「下午1:57」（WordPress 中文站的缺省写法）。</summary>
    public string TimeFormat { get; init; } = "tth:mm";

    /// <summary>一周从哪天开始（0 = 周日 … 6 = 周六；缺省周一）。</summary>
    public DayOfWeek WeekStart { get; init; } = DayOfWeek.Monday;

    /// <summary>多域名模式：有 HTTP 请求时，前台页面、SEO、站点地图、Feed 与公开站点 API 的地址跟随当前请求域名（无请求时回退主域名）。默认开启。</summary>
    public bool UrlFromRequest { get; init; } = true;

    /// <summary>日期格式的预设（显示名在界面里算）。</summary>
    public static readonly IReadOnlyList<string> DateFormats = ["yyyy年M月d日", "MMMM d, yyyy", "yyyy-MM-dd", "MM/dd/yyyy", "dd/MM/yyyy", "dd.MM.yyyy"];

    /// <summary>时间格式的预设。</summary>
    public static readonly IReadOnlyList<string> TimeFormats = ["tth:mm", "h:mm tt", "HH:mm"];

    /// <summary>格式串能不能用来写时间（空白不行；.NET 不认的字符会抛 <see cref="FormatException"/>）。后台页面与 REST 校验都用它。</summary>
    /// <param name="format">格式串。</param>
    /// <returns>能用为 <see langword="true"/>。</returns>
    public static bool IsValidFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return false;
        }

        try
        {
            _ = DateTimeOffset.UnixEpoch.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>读写 <see cref="GeneralSettings"/>（请求作用域；每次读都查设置存储，便宜）。保存只改已知属性，设置对象里别人的属性原样保留。</summary>
public interface IGeneralSettings
{
    /// <summary>读。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置（没存过的全是缺省）。</returns>
    Task<GeneralSettings> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>存。</summary>
    /// <param name="settings">设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SaveAsync(GeneralSettings settings, CancellationToken cancellationToken = default);
}
