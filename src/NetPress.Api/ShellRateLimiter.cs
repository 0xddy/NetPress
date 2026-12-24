using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Http;
using NetPress.Kernel.Shells;
using NetPress.Users;

namespace NetPress.Api;

/// <summary>
/// 归单个 Shell 容器所有的端点限流器。
/// ASP.NET Core 内置的 <c>RateLimitingMiddleware</c> 未实现 <see cref="IDisposable"/>，其内部
/// <see cref="PartitionedRateLimiter{TResource}"/> 的定时器会通过中间件委托链长期锚定旧 Shell 管线、
/// <see cref="IServiceProvider"/> 与动态插件 <see cref="System.Runtime.Loader.AssemblyLoadContext"/>；
/// 这里改为无状态中间件委托 + 归 Shell 容器释放的限流器实例，在 Shell 退役时同步释放全部自有定时器，
/// 同时支持公开的 <see cref="RateLimiterOptions.GlobalLimiter"/> 并在 Shell 构建期对无效策略做 fail-closed 校验。
/// </summary>
internal sealed class ShellRateLimiter : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int PermitLimit, TimeSpan Window)> _configs;
    private readonly Dictionary<string, PartitionedRateLimiter<HttpContext>> _limiters = new(StringComparer.Ordinal);
    private readonly PartitionedRateLimiter<HttpContext>? _globalLimiter;
    private readonly Func<OnRejectedContext, CancellationToken, ValueTask>? _onRejected;
    private readonly int _rejectionStatusCode;
    private bool _disposed;

    public ShellRateLimiter(
        TimeSpan window,
        int writeLimit,
        int searchLimit,
        int publicLimit,
        int mcpLimit = 120,
        IOptions<RateLimiterOptions>? options = null)
    {
        _configs = new Dictionary<string, (int, TimeSpan)>(StringComparer.Ordinal)
        {
            [ApiRateLimitPolicies.Write] = (writeLimit, window),
            [ApiRateLimitPolicies.Search] = (searchLimit, window),
            [ApiRateLimitPolicies.Public] = (publicLimit, window),
            [ApiRateLimitPolicies.Mcp] = (mcpLimit, window),
        };

        var configured = options?.Value;
        // GlobalLimiter 的生命周期由其注册方（推荐通过 Shell DI 工厂注册）管理，避免误释放跨 Shell 共享实例。
        _globalLimiter = configured?.GlobalLimiter;
        _onRejected = configured?.OnRejected;
        _rejectionStatusCode = configured is { RejectionStatusCode: > 0 }
            ? configured.RejectionStatusCode
            : StatusCodes.Status429TooManyRequests;
    }

    internal bool HasPolicy(string? policyName) =>
        !string.IsNullOrEmpty(policyName) && _configs.ContainsKey(policyName);

    /// <summary>在 Shell 构建期校验全部已映射端点的限流元数据，拒绝空名称策略实例与未注册策略名（fail-closed）。</summary>
    internal void ValidateEndpoints(IEnumerable<Endpoint> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
            {
                continue;
            }

            if (endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>() is not { } enable)
            {
                continue;
            }

            var display = endpoint.DisplayName ?? "(unnamed)";
            if (string.IsNullOrEmpty(enable.PolicyName))
            {
                throw new ShellBuildException(
                    ShellBuildStep.Configure,
                    null,
                    $"端点 \"{display}\" 使用了无名称的限流策略实例；请改用 RequireRateLimit 配合内置策略（{ApiRateLimitPolicies.Write} / {ApiRateLimitPolicies.Search} / {ApiRateLimitPolicies.Public} / {ApiRateLimitPolicies.Mcp}）。"); // i18n: ignore — Shell 构建期开发者诊断。
            }

            if (!HasPolicy(enable.PolicyName))
            {
                throw new ShellBuildException(
                    ShellBuildStep.Configure,
                    null,
                    $"端点 \"{display}\" 声明了未注册的限流策略 \"{enable.PolicyName}\"。"); // i18n: ignore — Shell 构建期开发者诊断。
            }
        }
    }

    internal static async Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        var endpoint = http.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
        {
            await next(http);
            return;
        }

        var rateLimiter = http.RequestServices.GetRequiredService<ShellRateLimiter>();
        RateLimitLease? globalLease = null;
        RateLimitLease? endpointLease = null;
        try
        {
            if (rateLimiter._globalLimiter is { } globalLimiter)
            {
                globalLease = await globalLimiter.AcquireAsync(http, permitCount: 1, http.RequestAborted);
                if (!globalLease.IsAcquired)
                {
                    await rateLimiter.RejectAsync(http, globalLease);
                    return;
                }
            }

            if (endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>() is { } enable)
            {
                if (string.IsNullOrEmpty(enable.PolicyName))
                {
                    throw new InvalidOperationException($"端点 \"{endpoint.DisplayName ?? "(unnamed)"}\" 使用了未受支持的无名称限流策略实例。"); // i18n: ignore — 仅供开发者诊断，不输出给用户。
                }

                var limiter = rateLimiter.GetLimiter(enable.PolicyName);
                if (limiter is not null)
                {
                    endpointLease = await limiter.AcquireAsync(http, permitCount: 1, http.RequestAborted);
                    if (!endpointLease.IsAcquired)
                    {
                        await rateLimiter.RejectAsync(http, endpointLease);
                        return;
                    }
                }
            }

            await next(http);
        }
        finally
        {
            endpointLease?.Dispose();
            globalLease?.Dispose();
        }
    }

    public void Dispose()
    {
        PartitionedRateLimiter<HttpContext>[] toDispose;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toDispose = [.. _limiters.Values];
            _limiters.Clear();
        }

        foreach (var limiter in toDispose)
        {
            limiter.Dispose();
        }
    }

    private async Task RejectAsync(HttpContext http, RateLimitLease lease)
    {
        http.Response.StatusCode = _rejectionStatusCode;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        if (_onRejected is not null)
        {
            await _onRejected(new OnRejectedContext { HttpContext = http, Lease = lease }, http.RequestAborted);
            return;
        }

        await Results.Problem(statusCode: _rejectionStatusCode).ExecuteAsync(http);
    }

    private PartitionedRateLimiter<HttpContext>? GetLimiter(string policyName)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            if (_limiters.TryGetValue(policyName, out var existing))
            {
                return existing;
            }

            if (!_configs.TryGetValue(policyName, out var config))
            {
                throw new InvalidOperationException($"端点声明了未注册的限流策略 \"{policyName}\"。"); // i18n: ignore — 仅供开发者诊断，不输出给用户。
            }

            var created = CreateLimiter(policyName, config.PermitLimit, config.Window);
            _limiters[policyName] = created;
            return created;
        }
    }

    private static PartitionedRateLimiter<HttpContext> CreateLimiter(string policy, int permitLimit, TimeSpan window) =>
        PartitionedRateLimiter.Create<HttpContext, string>(http =>
        {
            var userPart = http.User.GetUserId() is { } id
                ? "u:" + id.ToString(CultureInfo.InvariantCulture)
                : "ip:" + (ClientAddresses.Normalize(http.Connection.RemoteIpAddress) ?? "-");
            return RateLimitPartition.GetFixedWindowLimiter(
                policy + "|" + userPart,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = window,
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });
        });
}
