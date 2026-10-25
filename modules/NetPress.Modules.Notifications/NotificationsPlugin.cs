using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Users;

namespace NetPress.Modules.Notifications;

/// <summary>
/// 通知模块（41 第 1 周）：照 WordPress 的 <c>wp_notify_moderator</c> / <c>wp_notify_postauthor</c> /
/// <c>wp_password_change_notification</c>，把「评论等待审核」「文章有了新评论」「密码已更改」几封邮件发出去。
/// 停用本模块就是不再发这几封邮件，别的功能不受影响。
/// </summary>
/// <remarks>
/// 评论的两封只订阅 <c>Comment.StatusChanged</c> 一个钩子：新评论落到待审核（<c>From</c> 为空）发给管理员邮箱，
/// 状态变成已通过发给文章作者——新建即通过与待审后批准都只经过一次「变成已通过」，所以既不漏发也不重复。
/// 开关在设置 <c>netpress.discussion</c>（缺省两者都开），管理员邮箱在 <c>netpress.general</c> 的 <c>adminEmail</c>，
/// 没存过就用第一个管理员的邮箱（<see cref="AdminEmailResolver"/>）。
/// 新用户的「你的账户」邮件由后台的添加用户页按复选框发（同 WordPress user-new.php），不在这里。
/// </remarks>
public sealed class NotificationsPlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<AdminEmailResolver>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.On(CommentHooks.StatusChanged, Notifier.CommentStatusAsync, id: "comment-status");
        shell.Hooks.On(UserHooks.PasswordChanged, Notifier.PasswordChangedAsync, id: "password-changed");
    }
}
