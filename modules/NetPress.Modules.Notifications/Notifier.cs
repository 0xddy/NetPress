using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Mail;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Notifications;

/// <summary>
/// 把钩子翻成邮件。发信本身只是排进任务队列（<c>mail.send</c>），所以这里不做 I/O 重试；
/// 取不到内容、没有收件人、设置关了都安静跳过，出错只记日志——通知发不出去不能让保存评论或改密码失败。
/// </summary>
internal static class Notifier
{
    /// <summary>
    /// 评论状态迁移。一个钩子管两封邮件，互不重叠：新评论落到「待审核」（<c>From</c> 为空）发审核通知，
    /// 状态变成「已通过」（新建即通过，或待审后批准）发作者通知。
    /// </summary>
    /// <param name="args">迁移。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>完成。</returns>
    public static async ValueTask CommentStatusAsync(CommentStatusChanged args, HookContext context)
    {
        try
        {
            var moderation = args.From is null && args.To == CommentStatus.Pending;
            var approved = args.To == CommentStatus.Approved && args.From is null or CommentStatus.Pending;
            if (!moderation && !approved)
            {
                return;
            }

            var services = context.Services;
            var cancellationToken = context.CancellationToken;
            var switches = await NotificationSettings.DiscussionAsync(services.GetRequiredService<ISiteOptions>(), cancellationToken);
            if (moderation ? !switches.NotifyModeration : !switches.NotifyAuthor)
            {
                return;
            }

            if (await services.GetRequiredService<IContentStore>().GetAsync(args.Comment.ContentId, cancellationToken) is not { } content)
            {
                return;
            }

            // 宿主没装邮件子系统（命令行就没有）：安静跳过
            if (services.GetService<IMailer>() is not { } mailer)
            {
                return;
            }

            var site = services.GetRequiredService<ISiteInfo>().Current;
            var translator = services.GetRequiredService<IStringLocalizer>();
            if (moderation)
            {
                if (await services.GetRequiredService<AdminEmailResolver>().ResolveAsync(cancellationToken) is { } admin)
                {
                    await mailer.SendAsync(NotificationMail.Moderation(site, content, args.Comment, admin, translator), cancellationToken);
                }

                return;
            }

            if (await AuthorAsync(services, content, cancellationToken) is not { } author || IsCommenter(args.Comment, author))
            {
                return;
            }

            await mailer.SendAsync(NotificationMail.ForAuthor(site, content, args.Comment, author, Link(services, content, args.Comment), translator), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Failed(context, exception);
        }
    }

    /// <summary>密码改过之后通知本人（自己改、管理员重置、找回密码都算）。</summary>
    /// <param name="args">事件。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>完成。</returns>
    public static async ValueTask PasswordChangedAsync(UserPasswordChanged args, HookContext context)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(args.User.Email))
            {
                return;
            }

            var services = context.Services;
            if (services.GetService<IMailer>() is not { } mailer)
            {
                return;
            }

            var site = services.GetRequiredService<ISiteInfo>().Current;
            await mailer.SendAsync(AccountMail.PasswordChanged(services.GetRequiredService<IStringLocalizer>(), site, args.User), context.CancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Failed(context, exception);
        }
    }

    /// <summary>文章作者；没有作者、作者已删除、作者没邮箱为 <see langword="null"/>。</summary>
    private static async Task<User?> AuthorAsync(IServiceProvider services, Content content, CancellationToken cancellationToken)
    {
        if (content.AuthorId is not { } authorId)
        {
            return null;
        }

        var author = await services.GetRequiredService<IUserDirectory>().GetAsync(authorId, cancellationToken);
        return author is null || string.IsNullOrWhiteSpace(author.Email) ? null : author;
    }

    /// <summary>评论就是作者自己写的（登录用户按 ID，访客按邮箱）：不给自己发通知，同 WordPress。</summary>
    private static bool IsCommenter(Comment comment, User author) =>
        comment.UserId == author.Id
        || (comment.AuthorEmail is { Length: > 0 } email && string.Equals(email, author.Email, StringComparison.OrdinalIgnoreCase));

    /// <summary>评论的前台链接（内容固定链接 + <c>#comment-{id}</c>）；内容类型不公开为 <see langword="null"/>。</summary>
    private static string? Link(IServiceProvider services, Content content, Comment comment)
    {
        if (services.GetService<IPermalinkRouter>()?.PermalinkFor(content) is not { Length: > 0 } path)
        {
            return null;
        }

        return services.GetRequiredService<ISiteInfo>().Current.Absolute(path)
            + "#comment-"
            + comment.Id.ToString(CultureInfo.InvariantCulture);
    }

    private static void Failed(HookContext context, Exception exception)
    {
        if (context.Services.GetService<ILoggerFactory>() is not { } factory)
        {
            return;
        }

        var logger = factory.CreateLogger("NetPress.Notifications");
        NotificationLog.Failed(logger, exception, exception.Message);
    }
}

internal static partial class NotificationLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "通知邮件没发出去：{Reason}")]
    public static partial void Failed(ILogger logger, Exception exception, string reason);
}
