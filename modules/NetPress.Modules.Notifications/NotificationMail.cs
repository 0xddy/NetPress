using System.Text;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Mail;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Notifications;

/// <summary>
/// 评论通知邮件的正文（纯文本，照 WordPress 的 <c>wp_notify_moderator</c> / <c>wp_notify_postauthor</c>）：
/// 作者、邮箱、网址、评论正文，最后一行是去处理的链接。账户类的几封在 <see cref="AccountMail"/>。
/// </summary>
internal static class NotificationMail
{
    /// <summary>有评论等待审核：发给管理员邮箱。</summary>
    /// <param name="site">站点。</param>
    /// <param name="content">被评论的内容。</param>
    /// <param name="comment">评论。</param>
    /// <param name="to">管理员邮箱。</param>
    /// <returns>邮件。</returns>
    public static MailMessage Moderation(SiteInfo site, Content content, Comment comment, string to)
    {
        var body = new StringBuilder();
        body.Append("一条新评论正在等待审核。\n\n");
        body.Append("文章：《").Append(content.Title).Append("》\n");
        Who(body, comment);
        body.Append('\n').Append("审核请到：").Append(site.Absolute("/admin/comments?status=pending")).Append('\n');
        return new MailMessage
        {
            To = [new MailAddress(to)],
            Subject = $"[{site.Name}] 请审核：「{content.Title}」上的新评论",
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
    /// <returns>邮件。</returns>
    public static MailMessage ForAuthor(SiteInfo site, Content content, Comment comment, User author, string? link)
    {
        var body = new StringBuilder();
        body.Append('《').Append(content.Title).Append("》有了新评论。\n\n");
        Who(body, comment);
        body.Append('\n');
        if (link is { Length: > 0 })
        {
            body.Append("查看：").Append(link).Append('\n');
        }

        body.Append("所有评论：").Append(site.Absolute("/admin/comments")).Append('\n');
        return new MailMessage
        {
            To = [new MailAddress(author.Email, author.DisplayName)],
            Subject = $"[{site.Name}] 「{content.Title}」上有新评论",
            TextBody = body.ToString(),
            Kind = "comment-author",
        };
    }

    /// <summary>评论的作者、邮箱、网址与正文（没填的行不出现）。</summary>
    private static void Who(StringBuilder body, Comment comment)
    {
        body.Append("作者：").Append(comment.AuthorName).Append('\n');
        if (comment.AuthorEmail is { Length: > 0 } email)
        {
            body.Append("邮箱：").Append(email).Append('\n');
        }

        if (comment.AuthorUrl is { Length: > 0 } url)
        {
            body.Append("网址：").Append(url).Append('\n');
        }

        body.Append("评论：\n").Append(comment.Body).Append('\n');
    }
}
