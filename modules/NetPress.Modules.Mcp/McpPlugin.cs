using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NetPress.Abilities;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Modules.Mcp;

/// <summary>将站点可调用操作映射为 MCP 工具。</summary>
public sealed class McpPlugin : Plugin
{
    /// <summary>注册无状态 MCP 服务，使用请求作用域内的操作服务。</summary>
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddSingleton<McpRateLimiter>();
        services.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation { Name = "NetPress", Version = context.Version.ToString() };
            options.Capabilities = new ServerCapabilities { Tools = new ToolsCapability { ListChanged = false } };
        })
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithListToolsHandler(ListToolsAsync)
            .WithCallToolHandler(CallToolAsync);
    }

    /// <summary>挂载仅允许已认证 Bearer 请求访问的 MCP 端点。</summary>
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Api.Map("v1", group => group.MapMcp("/mcp")
            .AddEndpointFilter(static async (filterContext, next) =>
            {
                var http = filterContext.HttpContext;
                if (http.Request.Headers.Origin is { Count: > 0 } origins)
                {
                    foreach (var originValue in origins)
                    {
                        if (!Uri.TryCreate(originValue, UriKind.Absolute, out var origin)
                            || !string.Equals(origin.Scheme, http.Request.Scheme, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(origin.Host, http.Request.Host.Host, StringComparison.OrdinalIgnoreCase)
                            || origin.Port != (http.Request.Host.Port ?? DefaultPort(http.Request.Scheme)))
                        {
                            return Results.StatusCode(StatusCodes.Status403Forbidden);
                        }
                    }
                }

                var key = http.User.FindFirst(NetPressClaims.UserId)?.Value
                    ?? http.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous";
                if (!http.RequestServices.GetRequiredService<McpRateLimiter>().TryAcquire(key))
                {
                    return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                }

                return await next(filterContext);
            })
            .RequireAuthorization(policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.Resource is HttpContext http
                    && http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))));
    }

    private static async ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> context, CancellationToken cancellationToken)
    {
        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        var definitions = await abilities.ListAsync(cancellationToken);
        return new ListToolsResult
        {
            Tools = [.. definitions.OrderBy(definition => definition.Name, StringComparer.Ordinal).Select(definition => new Tool
            {
                Name = definition.Name,
                Title = definition.Title,
                Description = definition.Description,
                InputSchema = definition.InputSchema,
                OutputSchema = definition.OutputSchema,
                Annotations = new ToolAnnotations
                {
                    ReadOnlyHint = definition.ReadOnly,
                    IdempotentHint = definition.Idempotent,
                },
            })],
        };
    }

    private static async ValueTask<CallToolResult> CallToolAsync(RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var request = context.Params ?? throw new McpProtocolException(translator["McpPlugin.MissingToolCallArguments"].Value, McpErrorCode.InvalidParams);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new McpProtocolException(translator["McpPlugin.MissingToolCallArguments"].Value, McpErrorCode.InvalidParams);
        }

        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        try
        {
            var input = JsonSerializer.SerializeToElement(request.Arguments ?? new Dictionary<string, JsonElement>(), McpJsonContext.Default.ToolArguments);
            var output = await abilities.ExecuteAsync(request.Name, input, cancellationToken);
            return new CallToolResult
            {
                StructuredContent = output,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(output, McpJsonContext.Default.JsonElement) }],
            };
        }
        catch (Exception exception) when (exception is AbilityException or ContentException or UserException)
        {
            return Error(exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.Services!.GetRequiredService<ILogger<McpPlugin>>().LogError(exception, "MCP 工具 {ToolName} 执行失败", request.Name); // i18n: ignore — 开发者诊断。
            return Error(translator["McpPlugin.AbilityExecutionFailed"].Value);
        }
    }

    private static CallToolResult Error(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }],
    };

    private static int DefaultPort(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 :
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ? 80 : -1;
}

internal sealed class McpRateLimiter(TimeProvider clock)
{
    private const int Limit = 120;
    private const long WindowSeconds = 60;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (long Window, int Count)> _buckets = new(StringComparer.Ordinal);

    public bool TryAcquire(string key)
    {
        var window = clock.GetUtcNow().ToUnixTimeSeconds() / WindowSeconds;
        lock (_gate)
        {
            if (_buckets.Count > 4096)
            {
                foreach (var entry in _buckets.Where(entry => entry.Value.Window < window).Select(static entry => entry.Key).ToArray())
                {
                    _buckets.Remove(entry);
                }
            }

            if (_buckets.TryGetValue(key, out var existing) && existing.Window == window)
            {
                if (existing.Count >= Limit)
                {
                    return false;
                }

                _buckets[key] = (window, existing.Count + 1);
                return true;
            }

            _buckets[key] = (window, 1);
            return true;
        }
    }
}
