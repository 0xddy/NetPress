using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Caching;
using NetPress.Users;

namespace NetPress.Plugins.RedisCache;

/// <summary>登记后台连接设置与仅管理员可调用的连接检测和命名空间清理接口。</summary>
internal static class RedisAdmin
{
    internal static void Register(IShellBuilder shell)
    {
        shell.Capabilities.Add(RedisCachePlugin.Manage, "Manage Redis cache settings", CoreRoles.Administrator);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = RedisCachePlugin.AdminPath,
            Title = "Redis",
            Capabilities = [RedisCachePlugin.Manage],
            Module = "admin/settings.js",
            Style = "admin/settings.css",
            IsPluginSettings = true,
            SettingsGroup = AdminSettingsGroups.CacheConnections,
            Aliases = ["/admin/redis-cache"],
        });
        shell.Api.Map("v1", Map);
    }

    private static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(request);
        }).RequireCapability(RedisCachePlugin.Manage);
        api.MapGet("/settings", ReadAsync);
        api.MapPut("/settings", SaveAsync);
        api.MapDelete("/settings", RemoveAsync);
        api.MapPost("/test", TestAsync);
        api.MapPost("/purge", PurgeAsync);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, RedisSettings settings, RedisBackend backend, CancellationToken cancellationToken) =>
        View(http, await settings.ReadAsync(cancellationToken) ?? new RedisConfiguration(), backend);

    private static async Task<IResult> SaveAsync(HttpContext http, RedisSettings settings, RedisBackend backend, CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadEditAsync(http, cancellationToken);
        if (edit is null)
            return error!;

        var result = await settings.SaveAsync(edit, cancellationToken);
        if (result.Configuration is not { } configuration)
            return Invalid(http, result.Message!, result.Field);

        await backend.RefreshAsync(cancellationToken);
        if (configuration.Enabled)
        {
            _ = await backend.ProbeNowAsync(cancellationToken);
        }

        return View(http, configuration, backend);
    }

    private static async Task<IResult> TestAsync(HttpContext http, RedisSettings settings, RedisBackend backend, CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadEditAsync(http, cancellationToken);
        if (edit is null)
            return error!;

        edit.Enabled = true;
        var result = await settings.PrepareTestAsync(edit, cancellationToken);
        if (result.Configuration is not { } configuration)
            return Invalid(http, result.Message!, result.Field);

        var (success, attempted, errorCode, messageKey) = await backend.TestDetailedAsync(configuration, cancellationToken);
        http.Response.Headers["X-NetPress-Long-Op"] = attempted ? "1" : "0";
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(RedisCachePlugin.Id, "");
        return Results.Json(new RedisTestView
        {
            Success = success,
            ErrorCode = success ? null : errorCode,
            Error = success || messageKey is null ? null : localizer[messageKey].Value,
        }, RedisSettingsJson.Default.RedisTestView);
    }

    private static async Task<IResult> PurgeAsync(
        HttpContext http,
        RedisSettings settings,
        RedisBackend backend,
        IFastPageCache? fastCache,
        CancellationToken cancellationToken)
    {
        var current = await settings.ReadAsync(cancellationToken);
        if (current is not { Enabled: true })
        {
            return Invalid(http, "Enable and save a Redis connection before purging Redis cache.");
        }

        var (healthy, errorCode, messageKey) = await backend.ProbeNowAsync(cancellationToken);
        if (!healthy)
        {
            return ServiceUnavailable(http, messageKey ?? "Unable to reach the Redis server.", errorCode);
        }

        var (updated, _) = await settings.RotateIfCurrentAsync(current.Revision, cancellationToken);
        await backend.RefreshAsync(cancellationToken);
        _ = await backend.ProbeNowAsync(cancellationToken);
        if (fastCache is not null)
        {
            await fastCache.ClearAsync(cancellationToken);
        }

        return View(http, updated ?? current, backend);
    }

    private static async Task<IResult> RemoveAsync(RedisSettings settings, CancellationToken cancellationToken)
    {
        await settings.RemoveAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<(RedisSettingsEdit? Edit, IResult? Error)> ReadEditAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (!http.Request.HasJsonContentType())
            return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));

        try
        {
            if (await http.Request.ReadFromJsonAsync(RedisSettingsJson.Default.RedisSettingsEdit, cancellationToken) is { } edit)
                return (edit, null);
        }
        catch (JsonException)
        {
        }

        return (null, Invalid(http, "Enter valid Redis connection settings."));
    }

    private static IResult View(HttpContext http, RedisConfiguration configuration, RedisBackend backend)
    {
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(RedisCachePlugin.Id, "");
        var snapshot = backend.GetHealthSnapshot();
        var status = snapshot.Status switch
        {
            RedisRuntimeStatus.Healthy => "healthy",
            RedisRuntimeStatus.Degraded => "degraded",
            RedisRuntimeStatus.Unknown => "unknown",
            _ => "disabled",
        };
        var errorText = snapshot.Status == RedisRuntimeStatus.Degraded && snapshot.LastErrorMessageKey is { } msgKey
            ? localizer[msgKey].Value
            : null;

        return Results.Json(new RedisSettingsView
        {
            Host = configuration.Host,
            Port = configuration.Port,
            Username = configuration.Username,
            Tls = configuration.Tls,
            Enabled = configuration.Enabled,
            HasPassword = configuration.ProtectedPassword is not null,
            Health = new RedisHealthView
            {
                Status = status,
                ErrorCode = snapshot.LastErrorCode,
                Error = errorText,
                DegradedSince = snapshot.DegradedSince,
                LastFailedAt = snapshot.LastFailedAt,
                LastSucceededAt = snapshot.LastSucceededAt,
                ConsecutiveFailures = snapshot.ConsecutiveFailures,
                RecoveryPending = snapshot.RecoveryPending,
                StrictMode = snapshot.StrictMode,
            },
        }, RedisSettingsJson.Default.RedisSettingsView);
    }

    private static IResult Invalid(HttpContext http, string message, string? field = null)
    {
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(RedisCachePlugin.Id, "");
        var detail = localizer[message].Value;
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: detail,
            extensions: field is null ? null : new Dictionary<string, object?>
            {
                ["fieldErrors"] = new Dictionary<string, string[]> { [field] = [detail] },
            });
    }

    private static IResult ServiceUnavailable(HttpContext http, string messageKey, string? errorCode)
    {
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(RedisCachePlugin.Id, "");
        var detail = localizer[messageKey].Value;
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: detail,
            extensions: errorCode is null ? null : new Dictionary<string, object?>
            {
                ["errorCode"] = errorCode,
            });
    }
}

/// <summary>后台回显连接属性、密码状态与运行期健康摘要。</summary>
internal sealed class RedisSettingsView
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string? Username { get; set; }
    public bool Tls { get; set; }
    public bool Enabled { get; set; }
    public bool HasPassword { get; set; }
    public RedisHealthView? Health { get; set; }
}

/// <summary>Redis 运行期健康快照响应。</summary>
internal sealed class RedisHealthView
{
    public string Status { get; set; } = "disabled";
    public string? ErrorCode { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? DegradedSince { get; set; }
    public DateTimeOffset? LastFailedAt { get; set; }
    public DateTimeOffset? LastSucceededAt { get; set; }
    public int ConsecutiveFailures { get; set; }
    public bool RecoveryPending { get; set; }
    public bool StrictMode { get; set; }
}

/// <summary>Redis 读写、删除及标签检测结果。</summary>
internal sealed class RedisTestView
{
    public bool Success { get; set; }
    public string? ErrorCode { get; set; }
    public string? Error { get; set; }
}
