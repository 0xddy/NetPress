namespace NetPress.Contents;

/// <summary>密码保护（WordPress 的 <c>post_password</c>）的几个常量。</summary>
public static class ContentPassword
{
    /// <summary>密码最长字符数（同 WordPress 的 <c>post_password</c> 列）。</summary>
    public const int MaxLength = 255;

    /// <summary>前台输入密码的表单提交到哪（账户页面端点，POST：<c>password</c>、<c>returnUrl</c>）。</summary>
    public const string FormAction = "/account/post-password";

    /// <summary>记住密码的 cookie 名；值是数据保护过的密码，十天有效（同 WordPress 的 <c>wp-postpass_</c>）。</summary>
    public const string CookieName = "np_postpass";

    /// <summary>cookie 有效期。</summary>
    public static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(10);

    /// <summary>没输密码时代替摘要的那句（同 WordPress）。</summary>
    public const string ProtectedExcerpt = "此内容受密码保护。如需查阅，请在下列字段中输入您的密码。";
}

/// <summary>
/// 密码保护的门：看当前请求有没有输过这条内容的密码（cookie），并出前台的密码表单。请求作用域服务；
/// 没有请求（命令行、任务）时一律算锁着。
/// </summary>
public interface IContentPasswordGate
{
    /// <summary>这条内容现在要不要先输密码（没设密码 → 否；设了且 cookie 里的密码对得上 → 否；否则 → 是）。</summary>
    /// <param name="content">内容。</param>
    /// <returns>要不要。</returns>
    bool IsLocked(Content content);

    /// <summary>当前请求中经数据保护验证的密码凭据，仅用于本次查询比较，不得写入缓存或日志。</summary>
    /// <returns>未提供或无效时为 <see langword="null"/>。</returns>
    string? RememberedPassword() => null;

    /// <summary>某个密码对不对得上这条内容。</summary>
    /// <param name="content">内容。</param>
    /// <param name="password">输入的密码。</param>
    /// <returns>对得上为 <see langword="true"/>。</returns>
    bool Matches(Content content, string? password);

    /// <summary>记住密码（写 cookie）；之后同一密码的内容都能看。</summary>
    /// <param name="password">输入的密码。</param>
    void Unlock(string password);

    /// <summary>前台的密码表单（WordPress <c>get_the_password_form()</c> 的那段 HTML，带防伪令牌）。</summary>
    /// <param name="content">内容。</param>
    /// <returns>HTML。</returns>
    Html PasswordForm(Content content);
}
