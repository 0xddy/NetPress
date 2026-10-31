using NetPress.Localization;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Mail;

/// <summary>
/// 账户相关的几封邮件（纯文本，照 WordPress 的措辞）：找回密码、新用户设密码、密码已更改。
/// 发件入口各自拼好链接后调这里取 <see cref="MailMessage"/>，再交给 <see cref="IMailer"/>；文案按传入翻译器的语言出（后台请求里是当前语言，作业里是站点语言）。
/// </summary>
public static class AccountMail
{
    /// <summary>找回密码：带重置链接。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <param name="link">重置链接（绝对地址）。</param>
    /// <returns>邮件。</returns>
    public static MailMessage PasswordReset(ITranslator translator, SiteInfo site, User user, string link)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(link);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = translator["[{0}] 密码重置", site.Name],
            TextBody = Lines(
                translator["有人为以下账户申请了密码重置："],
                "",
                translator["站点名称：{0}", site.Name],
                translator["用户名：{0}", user.UserName],
                "",
                translator["如果这不是你本人的操作，忽略这封邮件即可，什么都不会改变。"],
                "",
                translator["要重置密码，请打开下面的链接（一天内有效）："],
                link),
            Kind = "password-reset",
        };
    }

    /// <summary>新用户：账户已建好，去设密码。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <param name="link">设密码链接（绝对地址）。</param>
    /// <returns>邮件。</returns>
    public static MailMessage NewUser(ITranslator translator, SiteInfo site, User user, string link)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(link);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = translator["[{0}] 你的账户", site.Name],
            TextBody = Lines(
                translator["{0} 上为你建好了账户。", site.Name],
                "",
                translator["用户名：{0}", user.UserName],
                "",
                translator["请打开下面的链接设置密码（一天内有效）："],
                link,
                "",
                translator["之后在 {0} 登录。", site.Url + "/admin/login"]),
            Kind = "new-user",
        };
    }

    /// <summary>密码已更改的通知。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <returns>邮件。</returns>
    public static MailMessage PasswordChanged(ITranslator translator, SiteInfo site, User user)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = translator["[{0}] 密码已更改", site.Name],
            TextBody = Lines(
                translator["{0} 上账户「{1}」的密码刚刚被更改。", site.Name, user.UserName],
                "",
                translator["如果这不是你本人的操作，请尽快在登录页用「忘记密码？」重新设置密码，并联系站点管理员。"]),
            Kind = "password-changed",
        };
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines);
}
