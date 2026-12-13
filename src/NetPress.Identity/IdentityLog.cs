using Microsoft.Extensions.Logging;

namespace NetPress.Identity;

/// <summary>身份子系统的日志。</summary>
internal static partial class IdentityLog
{
    [LoggerMessage(EventId = 400, Level = LogLevel.Information, Message = "角色 {Role} 已创建")]
    public static partial void RoleCreated(ILogger logger, string role);

    [LoggerMessage(EventId = 410, Level = LogLevel.Information, Message = "用户 {Id}（{UserName}）已创建，角色 {Roles}")]
    public static partial void UserCreated(ILogger logger, long id, string userName, string roles);

    [LoggerMessage(EventId = 411, Level = LogLevel.Debug, Message = "用户 {Id} 的资料已更新")]
    public static partial void UserUpdated(ILogger logger, long id);

    [LoggerMessage(EventId = 412, Level = LogLevel.Information, Message = "用户 {Id}（{UserName}）已删除，内容转给 {ReassignedTo}")]
    public static partial void UserDeleted(ILogger logger, long id, string userName, string reassignedTo);

    [LoggerMessage(EventId = 413, Level = LogLevel.Debug, Message = "用户 {Id} 的角色由 {Before} 改为 {After}")]
    public static partial void RolesChanged(ILogger logger, long id, string before, string after);

    [LoggerMessage(EventId = 414, Level = LogLevel.Warning, Message = "记录用户 {Id} 的最后登录信息失败")]
    public static partial void LastLoginRecordFailed(ILogger logger, long id, Exception exception);
}
