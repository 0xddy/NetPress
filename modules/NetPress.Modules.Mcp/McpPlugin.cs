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
}
