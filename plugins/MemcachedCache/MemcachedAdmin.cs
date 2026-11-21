using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Users;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>登记 Memcached 连接管理页与受能力保护的测试接口。</summary>
internal static class MemcachedAdmin
{
    internal const string Manage = "memcached-cache:manage";
    internal const string AdminPath = "/admin/cache-connections/memcached";

    internal static void Register(IShellBuilder shell)
    {
        shell.Capabilities.Add(Manage, "Manage Memcached cache settings", CoreRoles.Administrator);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath,
            Title = "Memcached",
            Capabilities = [Manage],
            Module = "admin/settings.js",
            Style = "admin/settings.css",
            IsPluginSettings = true,
            SettingsGroup = AdminSettingsGroups.CacheConnections,
        });
        shell.Api.Map("v1", Map);
    }

    private static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(request);
        }).RequireCapability(Manage);
        api.MapGet("/settings", ReadAsync);
        api.MapPut("/settings", SaveAsync);
        api.MapDelete("/settings", RemoveAsync);
        api.MapPost("/test", TestAsync);
    }

    private static async Task<IResult> ReadAsync(MemcachedSettings settings, CancellationToken cancellationToken)
    {
        var current = await settings.ReadAsync(cancellationToken);
        return View(current is null ? new MemcachedConnectionEdit() : new MemcachedConnectionEdit
        {
            Host = current.Host,
            Port = current.Port,
            Enabled = current.Enabled,
        });
    }

    private static async Task<IResult> SaveAsync(HttpContext http, MemcachedSettings settings, CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadCandidateAsync(http, testing: false, cancellationToken);
        if (edit is null)
            return error!;

        await settings.SaveAsync(edit.Host, edit.Port, edit.Enabled, cancellationToken);
        return View(edit);
    }

    private static async Task<IResult> TestAsync(HttpContext http, MemcachedBackend backend, CancellationToken cancellationToken)
    {
        var (edit, error) = await ReadCandidateAsync(http, testing: true, cancellationToken);
        if (edit is null)
            return error!;

        var success = await backend.TestAsync(edit.Host, edit.Port, cancellationToken);
        return Results.Json(new MemcachedTestView { Success = success }, MemcachedAdminJson.Default.MemcachedTestView);
    }

    private static async Task<IResult> RemoveAsync(MemcachedSettings settings, CancellationToken cancellationToken)
    {
        await settings.ClearAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<(MemcachedConnectionEdit? Edit, IResult? Error)> ReadCandidateAsync(HttpContext http, bool testing,
        CancellationToken cancellationToken)
    {
        if (!http.Request.HasJsonContentType())
            return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));

        MemcachedConnectionEdit? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(MemcachedAdminJson.Default.MemcachedConnectionEdit, cancellationToken);
        }
        catch (JsonException)
        {
            edit = null;
        }

        if (edit is null)
            return (null, Invalid(http, "Enter valid Memcached connection settings."));

        var host = edit.Host?.Trim() ?? "";
        if (host.Length == 0 ? testing || edit.Enabled : !IsHost(host))
            return (null, Invalid(http, "Enter a Memcached hostname or IP address without a scheme or port.", "host"));
        if (edit.Port is < 1 or > 65535)
            return (null, Invalid(http, "Enter a port between 1 and 65,535.", "port"));

        edit.Host = IPAddress.TryParse(host, out var address) ? address.ToString() : host;
        return (edit, null);
    }

    private static bool IsHost(string host) => host.Length <= 253 &&
        !host.Any(static character => char.IsWhiteSpace(character) || char.IsControl(character)) &&
        host.IndexOfAny(['/', '\\', '?', '#', '@', ',', '=']) < 0 &&
        (IPAddress.TryParse(host, out _) || Uri.CheckHostName(host) == UriHostNameType.Dns);

    private static IResult View(MemcachedConnectionEdit settings) =>
        Results.Json(settings, MemcachedAdminJson.Default.MemcachedConnectionEdit);

    private static IResult Invalid(HttpContext http, string message, string? field = null)
    {
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(MemcachedCachePlugin.Id, "");
        var detail = localizer[message].Value;
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: detail,
            extensions: field is null ? null : new Dictionary<string, object?>
            {
                ["fieldErrors"] = new Dictionary<string, string[]> { [field] = [detail] },
            });
    }
}

/// <summary>后台可读写的 Memcached 连接属性。</summary>
internal sealed class MemcachedConnectionEdit
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 11211;
    public bool Enabled { get; set; }
}

/// <summary>候选连接的读写检测结果。</summary>
internal sealed class MemcachedTestView
{
    public bool Success { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MemcachedConnectionEdit))]
[JsonSerializable(typeof(MemcachedTestView))]
internal sealed partial class MemcachedAdminJson : JsonSerializerContext;
