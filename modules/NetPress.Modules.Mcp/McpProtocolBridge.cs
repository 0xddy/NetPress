using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NetPress.Abilities;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Mcp;

/// <summary>HTTP 与 CLI STDIO 共用的 MCP 协议桥接实现：映射 Tools、Resources（含模板）、Prompts 与无状态游标分页。</summary>
internal static class McpProtocolBridge
{
    internal const int DefaultPageSize = 50;

    private static readonly JsonSerializerOptions ReadableJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        TypeInfoResolver = McpJsonContext.Default,
    };

    internal static void Configure(
        McpServerOptions options,
        string version,
        string? siteName = null,
        IStringLocalizer? translator = null,
        Func<IServiceProvider, CancellationToken, ValueTask<ClaimsPrincipal?>>? stdioPrincipalResolver = null)
    {
        options.ServerInfo = new Implementation { Name = "NetPress", Version = version };
        options.ServerInstructions = BuildServerInstructions(siteName, translator);
        options.Capabilities = new ServerCapabilities
        {
            Tools = new ToolsCapability { ListChanged = false },
            Resources = new ResourcesCapability { Subscribe = false, ListChanged = false },
            Prompts = new PromptsCapability { ListChanged = false },
        };

        options.Handlers.ListToolsHandler = stdioPrincipalResolver is null
            ? ListToolsAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, ListToolsAsync, ct);
        options.Handlers.CallToolHandler = stdioPrincipalResolver is null
            ? CallToolAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, CallToolAsync, ct);
        options.Handlers.ListResourcesHandler = stdioPrincipalResolver is null
            ? ListResourcesAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, ListResourcesAsync, ct);
        options.Handlers.ListResourceTemplatesHandler = stdioPrincipalResolver is null
            ? ListResourceTemplatesAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, ListResourceTemplatesAsync, ct);
        options.Handlers.ReadResourceHandler = stdioPrincipalResolver is null
            ? ReadResourceAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, ReadResourceAsync, ct);
        options.Handlers.ListPromptsHandler = stdioPrincipalResolver is null
            ? ListPromptsAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, ListPromptsAsync, ct);
        options.Handlers.GetPromptHandler = stdioPrincipalResolver is null
            ? GetPromptAsync
            : (ctx, ct) => WithStdioPrincipalAsync(ctx, stdioPrincipalResolver, GetPromptAsync, ct);
    }

    internal static async Task RunStdioAsync(
        IServiceProvider shellServices,
        string version,
        Stream input,
        Stream output,
        Func<IServiceProvider, CancellationToken, ValueTask<ClaimsPrincipal?>> resolvePrincipal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shellServices);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(resolvePrincipal);

        var loggerFactory = shellServices.GetService<ILoggerFactory>();
        var siteName = shellServices.GetService<ISiteInfo>()?.Current.Name;
        var translator = shellServices.GetService<IStringLocalizer>();
        var options = new McpServerOptions { ScopeRequests = true };
        Configure(options, version, siteName, translator, resolvePrincipal);

        await using var transport = new StreamServerTransport(input, output, "NetPress", loggerFactory);
        await using var server = McpServer.Create(transport, options, loggerFactory, shellServices);
        await server.RunAsync(cancellationToken);
    }

    private static async ValueTask<TResult> WithStdioPrincipalAsync<TParams, TResult>(
        RequestContext<TParams> context,
        Func<IServiceProvider, CancellationToken, ValueTask<ClaimsPrincipal?>> resolvePrincipal,
        Func<RequestContext<TParams>, CancellationToken, ValueTask<TResult>> handler,
        CancellationToken cancellationToken)
    {
        var services = context.Services ?? throw new InvalidOperationException("缺少请求作用域服务"); // i18n: ignore — 内部运行时诊断。
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        try
        {
            var principal = await resolvePrincipal(services, cancellationToken);
            if (principal is null)
            {
                var translator = services.GetRequiredService<IStringLocalizer>();
                throw new McpProtocolException(translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value, McpErrorCode.InvalidRequest);
            }

            accessor.HttpContext = new DefaultHttpContext
            {
                User = principal,
                RequestServices = services,
            };
            return await handler(context, cancellationToken);
        }
        finally
        {
            accessor.HttpContext = previous;
        }
    }

    private static async ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        var definitions = (await abilities.ListAsync(cancellationToken))
            .Where(static definition => definition.ExposeToMcp)
            .OrderBy(static definition => definition.Name, StringComparer.Ordinal)
            .ToArray();

        var (page, nextCursor) = Paginate(definitions, "tools", static d => d.Name, context.Params?.Cursor, translator);
        return new ListToolsResult
        {
            Tools =
            [
                .. page.Select(static definition => new Tool
                {
                    Name = definition.Name,
                    Title = definition.Title,
                    Description = definition.Description,
                    InputSchema = definition.InputSchema,
                    OutputSchema = definition.OutputSchema,
                    Annotations = new ToolAnnotations
                    {
                        Title = definition.Title,
                        ReadOnlyHint = definition.ReadOnly,
                        DestructiveHint = definition.Destructive ?? !definition.ReadOnly,
                        IdempotentHint = definition.Idempotent,
                        OpenWorldHint = definition.OpenWorld,
                    },
                }),
            ],
            NextCursor = nextCursor,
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

        // 按 MCP Tools 规范，未知工具（或未暴露给 MCP 的操作）属于协议级 InvalidParams (-32602)，
        // 而已知工具执行期的文章不存在、权限不足、输入参数不符与业务拒绝属于工具执行错误 (isError=true)。
        var registry = context.Services!.GetRequiredService<IAbilityRegistry>();
        var registered = registry.Find(request.Name);
        if (registered is null || !registered.ExposeToMcp)
        {
            throw new McpProtocolException(translator["Ability.AbilityNotFound"].Value, McpErrorCode.InvalidParams);
        }

        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        try
        {
            var input = JsonSerializer.SerializeToElement(request.Arguments ?? new Dictionary<string, JsonElement>(), McpJsonContext.Default.ToolArguments);
            var output = await abilities.ExecuteAsync(request.Name, input, cancellationToken);
            return new CallToolResult
            {
                StructuredContent = output,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(output, ReadableJsonOptions) }],
            };
        }
        catch (Exception exception) when (exception is AbilityException or ContentException or UserException)
        {
            return ToolError(exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.Services!.GetRequiredService<ILogger<McpPlugin>>().LogError(exception, "MCP 工具 {ToolName} 执行失败", request.Name); // i18n: ignore — 开发者诊断。
            return ToolError(translator["McpPlugin.AbilityExecutionFailed"].Value);
        }
    }

    private static async ValueTask<ListResourcesResult> ListResourcesAsync(RequestContext<ListResourcesRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        var definitions = (await abilities.ListResourcesAsync(cancellationToken))
            .Where(static definition => definition.ExposeToMcp)
            .OrderBy(static definition => definition.Uri, StringComparer.Ordinal)
            .ToArray();

        var (page, nextCursor) = Paginate(definitions, "resources", static d => d.Uri, context.Params?.Cursor, translator);
        return new ListResourcesResult
        {
            Resources =
            [
                .. page.Select(static definition => new Resource
                {
                    Uri = definition.Uri,
                    Name = definition.Name,
                    Title = definition.Title,
                    Description = definition.Description,
                    MimeType = definition.MimeType,
                }),
            ],
            NextCursor = nextCursor,
        };
    }

    private static async ValueTask<ListResourceTemplatesResult> ListResourceTemplatesAsync(RequestContext<ListResourceTemplatesRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        var definitions = (await abilities.ListResourceTemplatesAsync(cancellationToken))
            .Where(static definition => definition.ExposeToMcp)
            .OrderBy(static definition => definition.UriTemplate, StringComparer.Ordinal)
            .ToArray();

        var (page, nextCursor) = Paginate(definitions, "templates", static d => d.UriTemplate, context.Params?.Cursor, translator);
        return new ListResourceTemplatesResult
        {
            ResourceTemplates =
            [
                .. page.Select(static definition => new ResourceTemplate
                {
                    UriTemplate = definition.UriTemplate,
                    Name = definition.Name,
                    Title = definition.Title,
                    Description = definition.Description,
                    MimeType = definition.MimeType,
                }),
            ],
            NextCursor = nextCursor,
        };
    }

    private static async ValueTask<ReadResourceResult> ReadResourceAsync(RequestContext<ReadResourceRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var uri = context.Params?.Uri;
        if (string.IsNullOrWhiteSpace(uri))
        {
            throw new McpProtocolException(translator[I18n.Mark("McpPlugin.MissingResourceUri")].Value, McpErrorCode.InvalidParams);
        }

        var missingResourceCode = MissingResourceErrorCode(context);
        var registry = context.Services!.GetRequiredService<IAbilityRegistry>();
        if (registry.FindResource(uri) is { } staticResource)
        {
            if (!staticResource.ExposeToMcp)
            {
                throw new McpProtocolException(translator["Ability.ResourceNotFound"].Value, missingResourceCode);
            }
        }
        else if (registry.MatchResourceTemplate(uri) is not { ExposeToMcp: true })
        {
            throw new McpProtocolException(translator["Ability.ResourceNotFound"].Value, missingResourceCode);
        }

        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        try
        {
            var content = await abilities.ReadResourceAsync(uri, cancellationToken);
            ResourceContents item = content.Text is not null
                ? new TextResourceContents
                {
                    Uri = content.Uri,
                    MimeType = content.MimeType,
                    Text = content.Text,
                }
                : BlobResourceContents.FromBytes(content.Data!.Value, content.Uri, content.MimeType);
            return new ReadResourceResult { Contents = [item] };
        }
        catch (AbilityException exception) when (exception.Code is "resource_not_found" or "not_found")
        {
            throw new McpProtocolException(exception.Message, missingResourceCode);
        }
        catch (AbilityException exception) when (exception.Code is "invalid_input")
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidParams);
        }
        catch (AbilityException exception) when (exception.Code is "forbidden" or "unauthenticated" or "rejected")
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidRequest);
        }
        catch (Exception exception) when (exception is ContentNotFoundException or UserNotFoundException)
        {
            throw new McpProtocolException(exception.Message, missingResourceCode);
        }
        catch (Exception exception) when (exception is ContentException or UserException)
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidRequest);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not McpProtocolException)
        {
            context.Services!.GetRequiredService<ILogger<McpPlugin>>().LogError(exception, "MCP 资源 {ResourceUri} 读取失败", uri); // i18n: ignore — 开发者诊断。
            throw new McpProtocolException(translator["McpPlugin.AbilityExecutionFailed"].Value, McpErrorCode.InternalError);
        }
    }

    private static async ValueTask<ListPromptsResult> ListPromptsAsync(RequestContext<ListPromptsRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        var definitions = (await abilities.ListPromptsAsync(cancellationToken))
            .Where(static definition => definition.ExposeToMcp)
            .OrderBy(static definition => definition.Name, StringComparer.Ordinal)
            .ToArray();

        var (page, nextCursor) = Paginate(definitions, "prompts", static d => d.Name, context.Params?.Cursor, translator);
        return new ListPromptsResult
        {
            Prompts =
            [
                .. page.Select(static definition => new Prompt
                {
                    Name = definition.Name,
                    Title = definition.Title,
                    Description = definition.Description,
                    Arguments =
                    [
                        .. definition.Arguments.Select(static arg => new PromptArgument
                        {
                            Name = arg.Name,
                            Title = arg.Title,
                            Description = arg.Description,
                            Required = arg.Required,
                        }),
                    ],
                }),
            ],
            NextCursor = nextCursor,
        };
    }

    private static async ValueTask<GetPromptResult> GetPromptAsync(RequestContext<GetPromptRequestParams> context, CancellationToken cancellationToken)
    {
        var translator = context.Services!.GetRequiredService<IStringLocalizer>();
        var request = context.Params ?? throw new McpProtocolException(translator[I18n.Mark("McpPlugin.MissingPromptArguments")].Value, McpErrorCode.InvalidParams);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new McpProtocolException(translator[I18n.Mark("McpPlugin.MissingPromptArguments")].Value, McpErrorCode.InvalidParams);
        }

        var registry = context.Services!.GetRequiredService<IAbilityRegistry>();
        var registered = registry.FindPrompt(request.Name);
        if (registered is null || !registered.ExposeToMcp)
        {
            throw new McpProtocolException(translator["Ability.PromptNotFound"].Value, McpErrorCode.InvalidParams);
        }

        var stringArgs = ConvertPromptArguments(request.Arguments, translator);
        var abilities = context.Services!.GetRequiredService<IAbilityService>();
        try
        {
            var result = await abilities.GetPromptAsync(request.Name, stringArgs, cancellationToken);
            return new GetPromptResult
            {
                Description = result.Description,
                Messages =
                [
                    .. result.Messages.Select(static msg => new PromptMessage
                    {
                        Role = msg.Role == AbilityPromptRole.Assistant ? ModelContextProtocol.Protocol.Role.Assistant : ModelContextProtocol.Protocol.Role.User,
                        Content = new TextContentBlock { Text = msg.Text },
                    }),
                ],
            };
        }
        catch (AbilityException exception) when (exception.Code is "prompt_not_found" or "invalid_input" or "not_found")
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidParams);
        }
        catch (AbilityException exception) when (exception.Code is "forbidden" or "unauthenticated" or "rejected")
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidRequest);
        }
        catch (Exception exception) when (exception is ContentNotFoundException or UserNotFoundException)
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidParams);
        }
        catch (Exception exception) when (exception is ContentException or UserException)
        {
            throw new McpProtocolException(exception.Message, McpErrorCode.InvalidRequest);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not McpProtocolException)
        {
            context.Services!.GetRequiredService<ILogger<McpPlugin>>().LogError(exception, "MCP 提示词 {PromptName} 渲染失败", request.Name); // i18n: ignore — 开发者诊断。
            throw new McpProtocolException(translator["McpPlugin.AbilityExecutionFailed"].Value, McpErrorCode.InternalError);
        }
    }

    private static string BuildServerInstructions(string? siteName, IStringLocalizer? translator)
    {
        if (translator is not null)
        {
            return string.IsNullOrWhiteSpace(siteName)
                ? translator[I18n.Mark("McpPlugin.ServerInstructionsDefault")].Value
                : translator[I18n.Mark("McpPlugin.ServerInstructionsForSite"), siteName.Trim()].Value;
        }

        return string.IsNullOrWhiteSpace(siteName)
            ? "NetPress MCP server. Discover available tools, read-only resources, resource templates, and prompts dynamically for the authenticated user."
            : $"NetPress MCP server for \"{siteName.Trim()}\". Discover available tools, read-only resources, resource templates, and prompts dynamically for the authenticated user.";
    }

    private static McpErrorCode MissingResourceErrorCode(RequestContext<ReadResourceRequestParams> context)
    {
        var protocolVersion = context.Server.NegotiatedProtocolVersion;
        if (string.IsNullOrEmpty(protocolVersion))
        {
            protocolVersion = context.Services?.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Headers["MCP-Protocol-Version"].ToString();
        }

        // MCP 2026-07-28 及更高协议版本将未知资源统一映射为标准 JSON-RPC InvalidParams (-32602)，旧版（含 2025-11-25）保留 ResourceNotFound (-32002)。
        return !string.IsNullOrEmpty(protocolVersion)
            && string.CompareOrdinal(protocolVersion, "2026-07-28") >= 0
                ? McpErrorCode.InvalidParams
                : McpErrorCode.ResourceNotFound;
    }

    private static Dictionary<string, string> ConvertPromptArguments(IDictionary<string, JsonElement>? raw, IStringLocalizer translator)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (raw is null || raw.Count == 0)
        {
            return result;
        }

        foreach (var (key, value) in raw)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                throw new McpProtocolException(translator[I18n.Mark("McpPlugin.PromptArgumentsMustBeStrings")].Value, McpErrorCode.InvalidParams);
            }

            result[key] = value.GetString() ?? "";
        }

        return result;
    }

    private static (T[] Items, string? NextCursor) Paginate<T>(
        T[] all,
        string kind,
        Func<T, string> keySelector,
        string? cursor,
        IStringLocalizer translator)
    {
        var afterKey = DecodeCursor(cursor, kind, translator);
        var startIndex = 0;
        if (afterKey is not null)
        {
            while (startIndex < all.Length && string.CompareOrdinal(keySelector(all[startIndex]), afterKey) <= 0)
            {
                startIndex++;
            }
        }

        if (startIndex >= all.Length)
        {
            return ([], null);
        }

        var count = Math.Min(DefaultPageSize, all.Length - startIndex);
        var slice = all[startIndex..(startIndex + count)];
        var hasMore = startIndex + count < all.Length;
        var nextCursor = hasMore ? EncodeCursor(kind, keySelector(slice[^1])) : null;
        return (slice, nextCursor);
    }

    private static string? DecodeCursor(string? cursor, string expectedKind, IStringLocalizer translator)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return null;
        }

        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var prefix = $"v1|{expectedKind}|";
            if (decoded.StartsWith(prefix, StringComparison.Ordinal) && decoded.Length > prefix.Length)
            {
                return decoded[prefix.Length..];
            }
        }
        catch (FormatException)
        {
        }

        throw new McpProtocolException(translator[I18n.Mark("McpPlugin.InvalidPaginationCursor")].Value, McpErrorCode.InvalidParams);
    }

    private static string EncodeCursor(string kind, string lastKey) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"v1|{kind}|{lastKey}"))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static CallToolResult ToolError(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }],
    };
}
