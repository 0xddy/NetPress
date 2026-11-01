using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Data;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>安装向导（35 P27）一路填下来的值，字段名与 REST 的 <c>POST /api/v1/setup</c> 一致（多一个 <c>passwordConfirm</c>）。</summary>
/// <param name="Name">站点名。</param>
/// <param name="Description">副标题。</param>
/// <param name="Url">主域名的完整基址。</param>
/// <param name="Locale">区域性。</param>
/// <param name="TimeZone">IANA 时区。</param>
/// <param name="UserName">管理员登录名。</param>
/// <param name="Email">管理员邮箱。</param>
/// <param name="Password">管理员密码。</param>
/// <param name="PasswordConfirm">再输一次的密码。</param>
public sealed record SetupInput(
    string Name,
    string? Description,
    string Url,
    string Locale,
    string TimeZone,
    string UserName,
    string Email,
    string Password,
    string PasswordConfirm);

/// <summary>
/// 安装向导页（35 P27）的数据：安装前检查、四步的预填与校验、密码强度、执行安装。
/// 校验与写入都落在 <see cref="SiteInstaller"/>（与 <c>netpress install</c>、<c>POST /api/v1/setup</c> 同一套），
/// 语言与时区的下拉直接用站点设置页（P22）那一份。请求作用域。
/// </summary>
/// <param name="installer">建站。</param>
/// <param name="settings">站点设置页的下拉与时间显示。</param>
public sealed class SetupService(SiteInstaller installer, SiteSettingsService settings)
{
    /// <summary>站点信息那一步的字段。</summary>
    private static readonly string[] SiteFields = ["name", "url", "locale", "timeZone"];

    /// <summary>管理员那一步的字段。</summary>
    private static readonly string[] AdminFields = ["userName", "email", "password", "passwordConfirm"];

    /// <summary>向导一共几步。</summary>
    public const int Steps = 4;

    /// <summary>站点有没有装好（装好了向导就该跳走）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>装好了为 <see langword="true"/>。</returns>
    public Task<bool> IsInstalledAsync(CancellationToken cancellationToken = default) => installer.IsInstalledAsync(cancellationToken);

    /// <summary>安装前检查：数据库、目录可写、检测到的时区与语言。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>检查结果。</returns>
    public Task<SiteCheck> CheckAsync(CancellationToken cancellationToken = default) => installer.CheckAsync(cancellationToken);

    /// <summary>第一次进来的预填值：地址取当前请求的 scheme 与域名，语言与时区取本机检测到的。</summary>
    /// <param name="http">当前请求；没有就用 <c>http://localhost</c>。</param>
    /// <returns>预填值。</returns>
    public static SetupInput Initial(HttpContext? http)
    {
        var url = http is null ? "http://localhost" : $"{http.Request.Scheme}://{http.Request.Host}";
        return new SetupInput("", null, url, "zh-CN", SiteInstaller.LocalTimeZone(), "", "", "", "");
    }

    /// <summary>从提交的表单里读一路带着走的值（都去掉首尾空白；副标题空串算没填）。</summary>
    /// <param name="form">表单。</param>
    /// <returns>用户填的值。</returns>
    public static SetupInput Read(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        var description = Field(form, "description");
        return new SetupInput(
            Field(form, "name"),
            string.IsNullOrEmpty(description) ? null : description,
            Field(form, "url"),
            Field(form, "locale"),
            Field(form, "timeZone"),
            Field(form, "userName"),
            Field(form, "email"),
            form["password"].ToString(),
            form["passwordConfirm"].ToString());
    }

    /// <summary>没带过来的地址、语言、时区用预填值补上（第一步的表单里只有隐藏字段，万一没带就不要空着）。</summary>
    /// <param name="input">读到的值。</param>
    /// <param name="defaults">预填值。</param>
    /// <returns>补齐的值。</returns>
    public static SetupInput Fill(SetupInput input, SetupInput defaults)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(defaults);
        return input with
        {
            Url = string.IsNullOrEmpty(input.Url) ? defaults.Url : input.Url,
            Locale = string.IsNullOrEmpty(input.Locale) ? defaults.Locale : input.Locale,
            TimeZone = string.IsNullOrEmpty(input.TimeZone) ? defaults.TimeZone : input.TimeZone,
        };
    }

    /// <summary>校验某一步：第 2 步查站点信息，第 3 步查管理员（含两次密码一致），别的步没有要填的。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="input">用户填的值。</param>
    /// <param name="step">第几步（1–4）。</param>
    /// <returns>按字段名的错误整句；空表示这一步可以往下走。</returns>
    public static IReadOnlyDictionary<string, string> Validate(IStringLocalizer translator, SetupInput input, int step)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(input);
        if (step is not (2 or 3))
        {
            return SiteInstallResult.NoErrors;
        }

        var wanted = step == 2 ? SiteFields : AdminFields;
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, message) in SiteInstaller.Validate(ToRequest(input)))
        {
            if (wanted.Contains(field, StringComparer.Ordinal))
            {
                errors[field] = message;
            }
        }

        if (step == 3 && !errors.ContainsKey("password") && input.Password != input.PasswordConfirm)
        {
            errors["passwordConfirm"] = translator["Setup.TheTwoEntriesDoNotMatch"].Value;
        }

        return errors;
    }

    /// <summary>执行安装（最后一步提交时调用）。</summary>
    /// <param name="input">一路填下来的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>各步结果。</returns>
    public Task<SiteInstallResult> InstallAsync(SetupInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return installer.InstallAsync(ToRequest(input), cancellationToken);
    }

    /// <summary>密码强度：与我的账户页（P15）同一把尺子。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="password">密码。</param>
    /// <returns>强度；没填为 <see langword="null"/>。</returns>
    public static AccountStrength? Strength(IStringLocalizer translator, string? password) => AccountService.Measure(translator, password);

    /// <summary>语言下拉的选项。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="current">当前值。</param>
    /// <returns>选项。</returns>
    public static IReadOnlyList<NpOption> Locales(IStringLocalizer translator, string current) => SiteSettingsService.Locales(translator, current);

    /// <summary>时区下拉的选项。</summary>
    /// <param name="current">当前值。</param>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> TimeZones(string current) => settings.TimeZones(current);

    /// <summary>某个时区里此刻的时间。</summary>
    /// <param name="timeZone">IANA 时区。</param>
    /// <returns>文字。</returns>
    public string Now(string timeZone) => settings.Now(timeZone);

    private static SiteInstallRequest ToRequest(SetupInput input) => new()
    {
        Name = input.Name,
        Description = input.Description,
        Url = input.Url,
        Locale = input.Locale,
        TimeZone = input.TimeZone,
        AdminUserName = input.UserName,
        AdminEmail = input.Email,
        AdminPassword = input.Password,
    };

    private static string Field(IFormCollection form, string name) => form[name].ToString().Trim();
}
