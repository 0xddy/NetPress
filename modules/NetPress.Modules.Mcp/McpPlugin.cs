using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using NetPress.Api;
using NetPress.Sites;

namespace NetPress.Modules.Mcp;

/// <summary>将站点可调用操作、只读资源与提示词映射为标准 MCP 服务（支持 Streamable HTTP 与 CLI STDIO）。</summary>
public sealed class McpPlugin : Plugin
{
    /// <summary>注册无状态 MCP 服务与 Origin 配置。</summary>
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);

        var version = context.Version.ToString();
        services.AddSingleton(static sp => McpOriginPolicy.Create(sp.GetService<IConfiguration>()));
        services.AddMcpServer()
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless);
        services.AddOptions<McpServerOptions>().Configure<IServiceProvider>((options, sp) =>
            McpProtocolBridge.Configure(
                options,
                version,
                sp.GetService<ISiteInfo>()?.Current.Name,
                sp.GetService<IStringLocalizer>()));
    }

    /// <summary>挂载仅允许已认证 Bearer 请求访问的 MCP 端点，复用核心限流策略与严格 Origin 校验。</summary>
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Api.Map("v1", group => group.MapMcp("/mcp")
            .RequireRateLimit(ApiRateLimitPolicies.Mcp)
            .AddEndpointFilter(static async (filterContext, next) =>
            {
                var http = filterContext.HttpContext;
                if (http.Request.Headers.Origin is { Count: > 0 } origins)
                {
                    var originPolicy = http.RequestServices.GetRequiredService<McpOriginPolicy>();
                    foreach (var originValue in origins)
                    {
                        if (!originPolicy.IsAllowed(originValue, http.Request))
                        {
                            return Results.StatusCode(StatusCodes.Status403Forbidden);
                        }
                    }
                }

                return await next(filterContext);
            })
            .RequireAuthorization(policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.Resource is HttpContext http
                    && http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>以 STDIO 传输运行本地 MCP 服务（供 <c>netpress mcp serve</c> 调用），复用同一套操作、资源与提示词协议桥接。</summary>
    /// <param name="shellServices">当前激活 Shell 的根服务容器。</param>
    /// <param name="version">MCP 服务版本号。</param>
    /// <param name="input">标准输入流。</param>
    /// <param name="output">标准输出流（严格仅写 JSON-RPC 帧）。</param>
    /// <param name="resolvePrincipal">每次请求在请求作用域内解析并校验当前执行用户身份的委托。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static Task RunStdioAsync(
        IServiceProvider shellServices,
        string version,
        Stream input,
        Stream output,
        Func<IServiceProvider, CancellationToken, ValueTask<ClaimsPrincipal?>> resolvePrincipal,
        CancellationToken cancellationToken = default) =>
        McpProtocolBridge.RunStdioAsync(shellServices, version, input, output, resolvePrincipal, cancellationToken);
}

/// <summary>MCP Origin 校验策略：默认严格同源，可通过 <c>Mcp:AllowedOrigins</c> 显式声明受控客户端来源白名单。</summary>
internal sealed class McpOriginPolicy
{
    private readonly HashSet<string> _allowedOrigins;

    private McpOriginPolicy(HashSet<string> allowedOrigins) => _allowedOrigins = allowedOrigins;

    public static McpOriginPolicy Create(IConfiguration? configuration)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (configuration is not null)
        {
            foreach (var raw in configuration.GetSection("Mcp:AllowedOrigins").GetChildren().Select(static c => c.Value))
            {
                if (TryNormalizeOrigin(raw, out var normalized))
                {
                    allowed.Add(normalized);
                }
            }
        }

        return new McpOriginPolicy(allowed);
    }

    public bool IsAllowed(string? originValue, HttpRequest request)
    {
        if (!Uri.TryCreate(originValue, UriKind.Absolute, out var origin)
            || !string.Equals(origin.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(origin.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(origin.UserInfo)
            || !string.IsNullOrEmpty(origin.Query)
            || !string.IsNullOrEmpty(origin.Fragment)
            || (origin.AbsolutePath is not "" and not "/"))
        {
            return false;
        }

        var requestPort = request.Host.Port ?? DefaultPort(request.Scheme);
        if (string.Equals(origin.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(origin.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && origin.Port == requestPort)
        {
            return true;
        }

        return _allowedOrigins.Count > 0 && _allowedOrigins.Contains(FormatOrigin(origin));
    }

    private static bool TryNormalizeOrigin(string? value, out string normalized)
    {
        normalized = "";
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || (uri.AbsolutePath is not "" and not "/"))
        {
            return false;
        }

        normalized = FormatOrigin(uri);
        return true;
    }

    private static string FormatOrigin(Uri origin) =>
        $"{origin.Scheme.ToLowerInvariant()}://{origin.IdnHost.ToLowerInvariant()}:{origin.Port}";

    private static int DefaultPort(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 :
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ? 80 : -1;
}
