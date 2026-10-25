using System.Text.Json;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Modules.Notifications;

/// <summary>
/// 通知用到的两个设置键。都是普通 JSON 对象，缺键、读不懂都按缺省值走，所以装上模块不用先存设置。
/// 「讨论」设置页（41 第 3 周）编辑 <see cref="DiscussionKey"/>，常规选项页编辑 <see cref="GeneralKey"/> 的管理员邮箱。
/// </summary>
public static class NotificationSettings
{
    /// <summary>讨论设置：<c>{ "notifyAuthor": true, "notifyModeration": true }</c>（同 WordPress 的 comments_notify / moderation_notify）。</summary>
    public const string DiscussionKey = "netpress.discussion";

    /// <summary>常规设置：<c>{ "adminEmail": "…" }</c>（同 WordPress 的 admin_email）。</summary>
    public const string GeneralKey = "netpress.general";

    /// <summary>管理员邮箱的属性名。</summary>
    public const string AdminEmailProperty = "adminEmail";

    /// <summary>读讨论设置里的两个开关；没存过两个都开。</summary>
    /// <param name="settings">设置存储。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>开关。</returns>
    public static async Task<DiscussionNotifications> DiscussionAsync(ISettingStore settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var value = await settings.GetAsync(DiscussionKey, cancellationToken);
        return new DiscussionNotifications(Flag(value, "notifyAuthor"), Flag(value, "notifyModeration"));
    }

    /// <summary>读某个属性的字符串值；不是对象、不是字符串、空串都是 <see langword="null"/>。</summary>
    /// <param name="value">设置值。</param>
    /// <param name="property">属性名。</param>
    /// <returns>值。</returns>
    public static string? Text(JsonElement? value, string property) =>
        value is { ValueKind: JsonValueKind.Object } element
        && element.TryGetProperty(property, out var found)
        && found.ValueKind == JsonValueKind.String
        && found.GetString() is { Length: > 0 } text
            ? text
            : null;

    /// <summary>读某个布尔属性；没有或读不懂算开。</summary>
    private static bool Flag(JsonElement? value, string property) =>
        value is not { ValueKind: JsonValueKind.Object } element
        || !element.TryGetProperty(property, out var found)
        || found.ValueKind switch
        {
            JsonValueKind.False => false,
            JsonValueKind.True => true,
            _ => true,
        };
}

/// <summary>评论通知的两个开关。</summary>
/// <param name="NotifyAuthor">评论通过后通知文章作者。</param>
/// <param name="NotifyModeration">有评论等待审核时通知管理员。</param>
public sealed record DiscussionNotifications(bool NotifyAuthor, bool NotifyModeration);

/// <summary>
/// 管理员邮箱：设置里存了就用它，否则用第一个管理员的邮箱（按登录名排序，取第一个有邮箱的）。
/// 请求作用域；评论审核通知的收件人就是它。
/// </summary>
/// <param name="settings">设置存储。</param>
/// <param name="users">用户目录。</param>
public sealed class AdminEmailResolver(ISettingStore settings, IUserDirectory users)
{
    /// <summary>当前的管理员邮箱；设置没存过且站点里没有管理员为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>邮箱。</returns>
    public async Task<string?> ResolveAsync(CancellationToken cancellationToken = default)
    {
        if (NotificationSettings.Text(await settings.GetAsync(NotificationSettings.GeneralKey, cancellationToken), NotificationSettings.AdminEmailProperty) is { } configured)
        {
            return configured;
        }

        var administrators = await users.QueryAsync(new UserQuery { Role = CoreRoles.Administrator, Order = UserOrder.UserName, PageSize = 20 }, cancellationToken);
        return administrators.Items.Select(static user => user.Email).FirstOrDefault(static email => !string.IsNullOrWhiteSpace(email));
    }
}
