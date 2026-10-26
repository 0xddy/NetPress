using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Audit;
using NetPress.Kernel.Http;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 后台动作直接写的审计记录（第 5 周）：插件与主题的安装、更新、卸载 / 删除没有 SDK 钩子（两个安装器都是宿主单例，不在任何 Shell 里），
/// 所以由后台的动作端点与页面做完后自己写。审计模块没启用（容器里没有 <see cref="IAuditLog"/>）就跳过；写不进去只记日志，不影响业务。
/// 动作人与来源 IP 取当前请求（同审计模块的写法：系统身份记为系统）。请求作用域。
/// </summary>
/// <param name="services">请求作用域的容器（审计日志是可选服务）。</param>
/// <param name="currentUser">当前用户。</param>
/// <param name="logger">日志。</param>
/// <param name="accessor">HTTP 上下文（来源 IP）；没有为 <see langword="null"/>。</param>
public sealed class AdminAuditTrail(IServiceProvider services, ICurrentUser currentUser, ILogger<AdminAuditTrail> logger, IHttpContextAccessor? accessor = null)
{
    /// <summary>写一条。</summary>
    /// <param name="draft">记录；没给动作人时取当前用户。</param>
    /// <param name="cancellationToken">取消令牌（调用方一般传 <see cref="CancellationToken.None"/>：操作已经做完，记录不该因为请求断开而丢）。</param>
    /// <returns>完成。</returns>
    public async Task WriteAsync(AuditEntryDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (services.GetService<IAuditLog>() is not { } audit)
        {
            return;
        }

        try
        {
            if (draft.UserId is null && draft.UserName is null)
            {
                var id = currentUser.Id;
                draft = draft with
                {
                    UserId = id,
                    UserName = id is null ? "" : currentUser.Principal.FindFirst(NetPressClaims.UserName)?.Value ?? "",
                    Ip = draft.Ip ?? ClientAddresses.Normalize(accessor?.HttpContext?.Connection.RemoteIpAddress),
                };
            }

            await audit.AppendAsync(draft, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 审计写不进去不能让已经做完的安装 / 删除算失败
            AdminAuditLog.AuditWriteFailed(logger, draft.Action, draft.ObjectType, draft.ObjectId ?? "", exception.Message);
        }
    }
}

internal static partial class AdminAuditLog
{
    [LoggerMessage(EventId = 603, Level = LogLevel.Warning, Message = "审计日志写入失败（{Action} {ObjectType} {ObjectId}）：{Message}")]
    public static partial void AuditWriteFailed(ILogger logger, string action, string objectType, string objectId, string message);
}
