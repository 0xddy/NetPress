using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Api;

/// <summary>插件登记的一组端点：挂在 <c>/api/{pluginId}/{version}</c> 下（19「REST API」）。</summary>
/// <param name="PluginId">插件 ID。</param>
/// <param name="Version">版本段，如 <c>v1</c>。</param>
/// <param name="Configure">在分组上映射端点。</param>
public sealed record ApiMapping(string PluginId, string Version, Action<IEndpointRouteBuilder> Configure)
{
    /// <summary>路径前缀。</summary>
    public string Prefix => $"/api/{PluginId}/{Version}";
}

/// <summary>API 注册表：插件在 <c>Configure</c> 里登记自己的端点，Shell 构建时统一映射；冻结后只读。</summary>
public interface IApiRegistry : IRegistry
{
    /// <summary>全部登记。</summary>
    IReadOnlyList<ApiMapping> All { get; }

    /// <summary>
    /// 登记一组端点：<c>shell.Api.Map("v1", api =&gt; api.MapGet("/upcoming", …))</c> → <c>/api/{pluginId}/v1/upcoming</c>。
    /// 端点默认匿名可访问，用 <c>RequireAuthorization()</c> 要求登录、<see cref="CapabilityEndpointExtensions.RequireCapability{TBuilder}"/> 按能力。
    /// </summary>
    /// <param name="version">版本段：小写字母或数字开头，如 <c>v1</c>。</param>
    /// <param name="configure">在分组上映射端点。</param>
    void Map(string version, Action<IEndpointRouteBuilder> configure);
}

/// <summary><c>Api.ContentResponse</c> 的参数。</summary>
/// <param name="Content">这条内容。</param>
/// <param name="Http">当前请求。</param>
public sealed record ContentResponseArgs(Content Content, HttpContext Http);

/// <summary>API 钩子。</summary>
public static class ApiHooks
{
    /// <summary>改内容资源的响应 JSON（相当于 <c>rest_prepare_{type}</c> / <c>register_rest_field</c>），以内容类型为键。处理器直接改 <see cref="JsonObject"/> 或返回新的。</summary>
    public static readonly KeyedAsyncFilterHook<JsonObject, ContentResponseArgs> ContentResponse = new("api.content-response");
}

/// <summary><see cref="JsonObject"/> 的链式写法：<c>json.With("signups", 12)</c>。</summary>
public static class JsonObjectExtensions
{
    /// <summary>设一个属性并返回同一个对象。</summary>
    /// <param name="json">对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="value">值：JSON 节点、基元或可序列化对象。</param>
    /// <returns>同一个对象。</returns>
    public static JsonObject With(this JsonObject json, string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        json[name] = value switch
        {
            null => null,
            JsonNode node => node,
            JsonElement element => element.ValueKind switch
            {
                JsonValueKind.Object => JsonObject.Create(element),
                JsonValueKind.Array => JsonArray.Create(element),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => JsonValue.Create(element),
            },
            _ => JsonSerializer.SerializeToNode(value, value.GetType(), JsonSerializerOptions.Web),
        };
        return json;
    }
}

/// <summary>平台内置的通用端点限流策略名，供业务端点与插件按需复用（不与账户表单专用限速叠加）。</summary>
public static class ApiRateLimitPolicies
{
    /// <summary>高频写操作策略（如发帖、回帖、点赞、提交表单）。</summary>
    public const string Write = "netpress.write";

    /// <summary>检索查询策略（如站内搜索、筛选列表）。</summary>
    public const string Search = "netpress.search";

    /// <summary>公开高并发读取接口策略。</summary>
    public const string Public = "netpress.public";

    /// <summary>MCP 协议端点限流策略。</summary>
    public const string Mcp = "netpress.mcp";
}

/// <summary>端点按能力授权与限流。</summary>
public static class CapabilityEndpointExtensions
{
    /// <summary>为端点或分组应用已注册的命名限流策略（超限返回 429 Problem Details）。</summary>
    /// <typeparam name="TBuilder">端点或分组构建器。</typeparam>
    /// <param name="builder">端点或分组构建器。</param>
    /// <param name="policyName">策略名（如 <see cref="ApiRateLimitPolicies.Write"/>）。</param>
    /// <returns>同一个构建器。</returns>
    public static TBuilder RequireRateLimit<TBuilder>(this TBuilder builder, string policyName)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        return builder.RequireRateLimiting(policyName);
    }

    /// <summary>要求当前用户拥有全部这些能力（相当于 <c>permission_callback</c>）：没登录 401，缺能力 403，都是 Problem Details。</summary>
    /// <typeparam name="TBuilder">端点或分组。</typeparam>
    /// <param name="builder">端点或分组。</param>
    /// <param name="capabilities">能力名。</param>
    /// <returns>同一个构建器。</returns>
    public static TBuilder RequireCapability<TBuilder>(this TBuilder builder, params IReadOnlyList<string> capabilities)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(capabilities);
        builder.AddEndpointFilter(new CapabilityEndpointFilter(capabilities));
        return builder;
    }

    /// <summary>把「缺能力」变成 403 Problem Details。</summary>
    /// <param name="capabilities">缺的能力。</param>
    /// <returns>结果。</returns>
    public static IResult Forbidden(IReadOnlyList<string> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "没有权限", detail: capabilities.Count == 0 ? null : "需要能力：" + string.Join("、", capabilities));
    }

    /// <summary>「需要登录」的 401 Problem Details。</summary>
    /// <returns>结果。</returns>
    public static IResult Unauthenticated() => Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "需要登录");

    private sealed class CapabilityEndpointFilter(IReadOnlyList<string> capabilities) : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var http = context.HttpContext;
            var user = http.User;
            if (user.Identity?.IsAuthenticated != true && !user.IsSystem())
            {
                return Unauthenticated();
            }

            var checker = http.RequestServices.GetRequiredService<ICapabilityChecker>();
            if (!await checker.HasAllAsync(user, capabilities, http.RequestAborted))
            {
                return Forbidden(capabilities);
            }

            return await next(context);
        }
    }
}
