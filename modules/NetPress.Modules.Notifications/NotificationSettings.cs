using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Modules.Notifications;

/// <summary>
/// 通知用到的设置。讨论设置是个普通 JSON 对象，缺键、读不懂都按缺省值走，所以装上模块不用先存设置；
/// 管理员邮箱在常规设置里（<see cref="GeneralSettings"/>，常规选项页编辑）。
/// 两个通知开关在「讨论」设置里（<c>netpress.discussion</c>）。
/// </summary>
public static class NotificationSettings
{

    /// <summary>读「讨论」设置里的两个通知开关（<see cref="DiscussionSettings.NotifyAuthor"/> / <see cref="DiscussionSettings.NotifyModeration"/>；第 3 周起走 <see cref="ISiteOptions"/>）。</summary>
    /// <param name="options">站点选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>开关。</returns>
    public static async Task<DiscussionNotifications> DiscussionAsync(ISiteOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var discussion = await options.DiscussionAsync(cancellationToken);
        return new DiscussionNotifications(discussion.NotifyAuthor, discussion.NotifyModeration);
    }
}

/// <summary>评论通知的两个开关。</summary>
/// <param name="NotifyAuthor">评论通过后通知文章作者。</param>
/// <param name="NotifyModeration">有评论等待审核时通知管理员。</param>
public sealed record DiscussionNotifications(bool NotifyAuthor, bool NotifyModeration);

/// <summary>
/// 管理员邮箱：常规设置里存了就用它（<see cref="GeneralSettings.AdminEmail"/>），否则用第一个管理员的邮箱（按登录名排序，取第一个有邮箱的）。
/// 请求作用域；评论审核通知的收件人就是它。
/// </summary>
/// <param name="general">常规设置。</param>
/// <param name="users">用户目录。</param>
public sealed class AdminEmailResolver(IGeneralSettings general, IUserDirectory users)
{
    /// <summary>当前的管理员邮箱；设置没存过且站点里没有管理员为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>邮箱。</returns>
    public async Task<string?> ResolveAsync(CancellationToken cancellationToken = default)
    {
        if ((await general.GetAsync(cancellationToken)).AdminEmail is { Length: > 0 } configured)
        {
            return configured;
        }

        var administrators = await users.QueryAsync(new UserQuery { Role = CoreRoles.Administrator, Order = UserOrder.UserName, PageSize = 20 }, cancellationToken);
        return administrators.Items.Select(static user => user.Email).FirstOrDefault(static email => !string.IsNullOrWhiteSpace(email));
    }
}
