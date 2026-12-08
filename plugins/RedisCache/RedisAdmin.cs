using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Users;

namespace NetPress.Plugins.RedisCache;

/// <summary>登记后台连接设置与仅管理员可调用的连接检测。</summary>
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
    }

    private static async Task<IResult> ReadAsync(RedisSettings settings, CancellationToken cancellationToken) =>
        View(await settings.ReadAsync(cancellationToken) ?? new RedisConfiguration());

    private static async Task<IResult> SaveAsync(HttpContext http, RedisSettings settings, CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadEditAsync(http, cancellationToken);
        if (edit is null)
            return error!;

        var result = await settings.SaveAsync(edit, cancellationToken);
        return result.Configuration is { } configuration ? View(configuration) : Invalid(http, result.Message!, result.Field);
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

        var (success, attempted) = await backend.TryTestAsync(configuration, cancellationToken);
        http.Response.Headers["X-NetPress-Long-Op"] = attempted ? "1" : "0";
        return Results.Json(new RedisTestView { Success = success }, RedisSettingsJson.Default.RedisTestView);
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

    private static IResult View(RedisConfiguration configuration) => Results.Json(new RedisSettingsView
    {
        Host = configuration.Host,
        Port = configuration.Port,
        Username = configuration.Username,
        Tls = configuration.Tls,
        Enabled = configuration.Enabled,
        HasPassword = configuration.ProtectedPassword is not null,
    }, RedisSettingsJson.Default.RedisSettingsView);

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
}

/// <summary>后台回显连接属性与密码状态。</summary>
internal sealed class RedisSettingsView
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string? Username { get; set; }
    public bool Tls { get; set; }
    public bool Enabled { get; set; }
    public bool HasPassword { get; set; }
}

/// <summary>Redis 读写、删除及标签检测结果。</summary>
internal sealed class RedisTestView
{
    public bool Success { get; set; }
}
