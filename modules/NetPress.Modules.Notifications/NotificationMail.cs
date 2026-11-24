using System.Globalization;
using System.Text;
using Microsoft.Extensions.Localization;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Mail;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Notifications;

/// <summary>
/// 评论通知邮件的正文（纯文本，照 WordPress 的 <c>wp_notify_moderator</c> / <c>wp_notify_postauthor</c>）：
/// 作者、邮箱、网址、评论正文，最后是去处理的链接（审核通知另有作者 IP 与「批准：」「移至回收站：」「标记为垃圾评论：」三条）。账户类的几封在 <see cref="AccountMail"/>。
/// </summary>
internal static class NotificationMail
{
    /// <summary>有评论等待审核：发给管理员邮箱。</summary>
    /// <param name="site">站点。</param>
    /// <param name="content">被评论的内容。</param>
    /// <param name="comment">评论。</param>
    /// <param name="to">管理员邮箱。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>邮件。</returns>
    public static MailMessage Moderation(SiteInfo site, Content content, Comment comment, string to, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(translator);
        var title = SingleLine(content.Title);
        var body = new StringBuilder();
        body.Append(translator["NotificationMail.ANewCommentIsAwaitingModeration"].Value).Append("\n\n");
        body.Append(translator["NotificationMail.Post", title].Value).Append('\n');
        Who(body, comment, translator, withIp: true);
        // 同 wp_notify_moderator 的「批准：」「移至回收站：」「标记为垃圾评论：」：都指向后台的审核确认页（comment.php?action=…&c=ID），点开先确认再做
        var id = comment.Id.ToString(CultureInfo.InvariantCulture);
        body.Append('\n');
        body.Append(translator["NotificationMail.ApproveIt"].Value).Append(site.Absolute(ModeratePath(id, "approve"))).Append('\n');
        body.Append(translator["NotificationMail.TrashIt"].Value).Append(site.Absolute(ModeratePath(id, "trash"))).Append('\n');
        body.Append(translator["NotificationMail.SpamIt"].Value).Append(site.Absolute(ModeratePath(id, "spam"))).Append('\n');
        body.Append(translator["NotificationMail.PleaseVisitTheModerationPanel"].Value).Append(site.Absolute("/admin/comments?status=pending")).Append('\n');
        return new MailMessage
        {
            To = [new MailAddress(to)],
            Subject = translator["NotificationMail.PleaseModerateNewCommentOn", site.Name, title].Value,
            TextBody = body.ToString(),
            Kind = "comment-moderation",
        };
    }

    /// <summary>评论已通过：发给文章作者。</summary>
    /// <param name="site">站点。</param>
    /// <param name="content">被评论的内容。</param>
    /// <param name="comment">评论。</param>
    /// <param name="author">文章作者。</param>
    /// <param name="link">评论的前台链接；内容类型不公开为 <see langword="null"/>。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>邮件。</returns>
    public static MailMessage ForAuthor(SiteInfo site, Content content, Comment comment, User author, string? link, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(translator);
        var title = SingleLine(content.Title);
        var body = new StringBuilder();
        body.Append(translator["NotificationMail.ThereIsANewCommentOn", title].Value).Append("\n\n");
        Who(body, comment, translator);
        body.Append('\n');
        if (link is { Length: > 0 })
        {
            body.Append(translator["NotificationMail.ViewIt"].Value).Append(link).Append('\n');
        }

        body.Append(translator["NotificationMail.AllComments"].Value).Append(site.Absolute("/admin/comments")).Append('\n');
        return new MailMessage
        {
            To = [new MailAddress(author.Email, SingleLine(author.DisplayName))],
            Subject = translator["NotificationMail.NewCommentOn", site.Name, title].Value,
            TextBody = body.ToString(),
            Kind = "comment-author",
        };
    }

    /// <summary>后台审核确认页的地址（Admin 的 <c>AdminPaths.CommentModerate</c>；模块只引用 SDK，这里照写一份）。</summary>
    private static string ModeratePath(string id, string action) => "/admin/comments/" + id + "/moderate?action=" + action;

    /// <summary>
    /// 评论的作者、邮箱、网址与正文（没填的行不出现）。审核通知的作者行带 IP（WordPress 的「作者：%1$s（IP 地址：%2$s，%3$s）」；
    /// 不做反查主机名——发信时同步查 DNS 会卡住，所以第三项不写）。
    /// </summary>
    private static void Who(StringBuilder body, Comment comment, IStringLocalizer translator, bool withIp = false)
    {
        body.Append(translator["NotificationMail.Author", SingleLine(comment.AuthorName)].Value);
        if (withIp && comment.AuthorIp is { Length: > 0 } ip)
        {
            body.Append(translator["NotificationMail.IPAddress", SingleLine(ip)].Value);
        }

        body.Append('\n');
        if (comment.AuthorEmail is { Length: > 0 } email)
        {
            body.Append(translator["NotificationMail.Email", SingleLine(email)].Value).Append('\n');
        }

        if (comment.AuthorUrl is { Length: > 0 } url
            && Uri.TryCreate(SingleLine(url), UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            body.Append(translator["NotificationMail.URL", parsed.AbsoluteUri].Value).Append('\n');
        }

        body.Append(translator["NotificationMail.Comment"].Value).Append('\n').Append(comment.Body).Append('\n');
    }

    private static string SingleLine(string value) =>
        value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
}
