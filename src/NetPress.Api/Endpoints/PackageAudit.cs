using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Audit;
using NetPress.Kernel.Http;
using NetPress.Kernel.Shells;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// 装包、卸包、更新与删除主题的审计记录：插件包与主题包的安装没有 SDK 钩子（审计模块只从 <c>Shell.Activated</c> 记启用 / 停用与主题切换），
/// 所以由 REST 端点在操作成功后自己写。经当前 Shell 的 <see cref="IAuditLog"/> 写；没有审计日志、或审计模块（<c>netpress.audit</c>）没启用时不写
/// （同模块的说法：停用它只是不再记新记录）。写不进去只记警告日志，不影响已经成功的操作。
/// </summary>
internal static partial class PackageAudit
{
    /// <summary>审计模块的 ID。</summary>
    public const string AuditModuleId = "netpress.audit";

    /// <summary>写一条记录；动作人与来源 IP 取当前请求。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="draft">记录（不用填动作人与 IP）。</param>
    /// <returns>完成。</returns>
    public static async Task WriteAsync(HttpContext http, AuditEntryDraft draft)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(draft);
        var services = http.RequestServices;
        if (services.GetService<IAuditLog>() is not { } audit)
        {
            return;
        }

        if (services.GetService<ShellBuildContext>() is { } context && !context.Descriptor.Plugins.Any(static p => p.Id == AuditModuleId))
        {
            return;
        }

        try
        {
            var userId = services.GetService<ICurrentUser>()?.Id ?? http.User.GetUserId();
            var userName = userId is null ? "" : http.User.FindFirst(NetPressClaims.UserName)?.Value ?? "";
            var entry = draft with { UserId = userId, UserName = userName, Ip = draft.Ip ?? ClientAddresses.Normalize(http.Connection.RemoteIpAddress) };

            // 操作已经做完：请求被取消也照样记下
            await audit.AppendAsync(entry, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (services.GetService<ILoggerFactory>() is { } loggers)
            {
                WriteFailed(loggers.CreateLogger("NetPress.Api.Audit"), draft.ObjectType, draft.ObjectId, ex.Message);
            }
        }
    }

    /// <summary>详情 JSON：值为 <see langword="null"/> 的项不写。</summary>
    /// <param name="pairs">键值。</param>
    /// <returns>JSON 对象。</returns>
    public static JsonElement Details(params (string Key, string? Value)[] pairs)
    {
        var json = new JsonObject();
        foreach (var (key, value) in pairs)
        {
            if (value is not null)
            {
                json[key] = value;
            }
        }

        return JsonSerializer.SerializeToElement(json, Models.ApiJsonContext.Default.JsonObject);
    }

    [LoggerMessage(EventId = 800, Level = LogLevel.Warning, Message = "审计日志写入失败（{ObjectType} {ObjectId}）：{Message}")]
    private static partial void WriteFailed(ILogger logger, string objectType, string? objectId, string message);
}
