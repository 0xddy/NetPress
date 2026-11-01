using Microsoft.Extensions.Localization;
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
    public static MailMessage PasswordReset(IStringLocalizer translator, SiteInfo site, User user, string link)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(link);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = translator["AccountMail.PasswordReset", site.Name].Value,
            TextBody = Lines(
                translator["AccountMail.SomeoneHasRequestedAPasswordResetForTheFollowingAccount"].Value,
                "",
                translator["AccountMail.SiteName", site.Name].Value,
                translator["AccountMail.Username", user.UserName].Value,
                "",
                translator["AccountMail.IfThisWasAMistakeIgnoreThisEmailAndNothing"].Value,
                "",
                translator["AccountMail.ToResetYourPasswordVisitTheFollowingAddressValidFor"].Value,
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
    public static MailMessage NewUser(IStringLocalizer translator, SiteInfo site, User user, string link)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(link);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = translator["AccountMail.YourAccount", site.Name].Value,
            TextBody = Lines(
                translator["AccountMail.AnAccountHasBeenCreatedForYouOn", site.Name].Value,
                "",
                translator["AccountMail.Username", user.UserName].Value,
                "",
                translator["AccountMail.PleaseVisitTheFollowingAddressToSetYourPasswordValid"].Value,
                link,
                "",
                translator["AccountMail.ThenLogInAt", site.Url + "/admin/login"].Value),
            Kind = "new-user",
        };
    }

    /// <summary>密码已更改的通知。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <returns>邮件。</returns>
    public static MailMessage PasswordChanged(IStringLocalizer translator, SiteInfo site, User user)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = translator["AccountMail.PasswordChanged", site.Name].Value,
            TextBody = Lines(
                translator["AccountMail.ThePasswordForTheAccountOnWasJustChanged", site.Name, user.UserName].Value,
                "",
                translator["AccountMail.IfYouDidNotChangeYourPasswordResetItRight"].Value),
            Kind = "password-changed",
        };
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines);
}
