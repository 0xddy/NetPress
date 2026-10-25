using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Mail;

/// <summary>
/// 账户相关的几封邮件（纯文本，照 WordPress 的措辞）：找回密码、新用户设密码、密码已更改。
/// 发件入口各自拼好链接后调这里取 <see cref="MailMessage"/>，再交给 <see cref="IMailer"/>。
/// </summary>
public static class AccountMail
{
    /// <summary>找回密码：带重置链接。</summary>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <param name="link">重置链接（绝对地址）。</param>
    /// <returns>邮件。</returns>
    public static MailMessage PasswordReset(SiteInfo site, User user, string link)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(link);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = $"[{site.Name}] 密码重置",
            TextBody = $"""
                有人为以下账户申请了密码重置：

                站点名称：{site.Name}
                用户名：{user.UserName}

                如果这不是你本人的操作，忽略这封邮件即可，什么都不会改变。

                要重置密码，请打开下面的链接（一天内有效）：
                {link}
                """,
            Kind = "password-reset",
        };
    }

    /// <summary>新用户：账户已建好，去设密码。</summary>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <param name="link">设密码链接（绝对地址）。</param>
    /// <returns>邮件。</returns>
    public static MailMessage NewUser(SiteInfo site, User user, string link)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(link);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = $"[{site.Name}] 你的账户",
            TextBody = $"""
                {site.Name} 上为你建好了账户。

                用户名：{user.UserName}

                请打开下面的链接设置密码（一天内有效）：
                {link}

                之后在 {site.Url}/admin/login 登录。
                """,
            Kind = "new-user",
        };
    }

    /// <summary>密码已更改的通知。</summary>
    /// <param name="site">站点。</param>
    /// <param name="user">用户。</param>
    /// <returns>邮件。</returns>
    public static MailMessage PasswordChanged(SiteInfo site, User user)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(user);
        return new MailMessage
        {
            To = [new MailAddress(user.Email, user.DisplayName)],
            Subject = $"[{site.Name}] 密码已更改",
            TextBody = $"""
                {site.Name} 上账户「{user.UserName}」的密码刚刚被更改。

                如果这不是你本人的操作，请尽快在登录页用「忘记密码？」重新设置密码，并联系站点管理员。
                """,
            Kind = "password-changed",
        };
    }
}
