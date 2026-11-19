using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Data;

namespace NetPress.Api;

/// <summary>在公开 REST 路由的授权和输入检查之后复用 JSON 响应。</summary>
internal sealed class PublicRestResponseCache(HttpContext http, bool head) : IDisposable
{
    private const string CacheStatus = "Cache-Status";
    private const string PluginPolicyName = "netpress.public";
    private static readonly HashSet<string> SharedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        HeaderNames.ContentType, HeaderNames.ContentLength, HeaderNames.CacheControl, HeaderNames.ContentLanguage,
        HeaderNames.ETag, HeaderNames.LastModified, HeaderNames.Link, HeaderNames.Vary, "X-Total-Count", "X-Total-Pages",
    };

    // 服务器开始响应时补齐的传输头，由每次 HTTP 响应重新生成。
    private static readonly HashSet<string> TransportHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        HeaderNames.Connection, HeaderNames.Date, HeaderNames.KeepAlive, HeaderNames.Server, HeaderNames.TransferEncoding,
    };

    private sealed record OptIn(bool IsPlugin, bool SupportsHead);

    private bool _excluded;
    private bool _miss;
    private IPublicReadEntry? _entry;
    private PublicRestResponseBuffer? _buffer;

    internal static RouteHandlerBuilder MarkCoreEndpoint(RouteHandlerBuilder route) => route.WithMetadata(new OptIn(IsPlugin: false, SupportsHead: true));

    internal static void AllowPluginOptIn(RouteGroupBuilder group)
    {
        ((IEndpointConventionBuilder)group).Finally(static builder =>
        {
            // 插件路由的唯一默认过滤器是防伪（GET 无操作）。其它过滤器可能授权，不允许命中时越过。
            if (builder.FilterFactories.Count == 1 && !builder.Metadata.Any(static item => item is IAuthorizeData or AuthorizationPolicy)
                && builder.Metadata.OfType<OutputCacheAttribute>().LastOrDefault() is { PolicyName: PluginPolicyName, NoStore: false })
            {
                // 只有同一端点显式登记了 GET 与 HEAD，两种请求才使用同一表示。
                var methods = builder.Metadata.OfType<HttpMethodMetadata>().LastOrDefault()?.HttpMethods;
                var supportsHead = methods is not null && methods.Contains(HttpMethods.Get, StringComparer.OrdinalIgnoreCase)
                    && methods.Contains(HttpMethods.Head, StringComparer.OrdinalIgnoreCase);
                builder.Metadata.Add(new OptIn(IsPlugin: true, SupportsHead: supportsHead));
            }
        });
    }

    internal static async Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<OptIn>() is not { } optIn)
        {
            await next(http);
            return;
        }
        var head = optIn.SupportsHead && HttpMethods.IsHead(http.Request.Method);
        var eligible = (HttpMethods.IsGet(http.Request.Method) || head) && !http.Response.HasStarted
            && !RequestIdentity.IsAuthenticated(http.User)
            && http.Request.ContentLength is not > 0 && !http.Request.Headers.ContainsKey(HeaderNames.TransferEncoding)
            && AllowsQuery(http.Request.Query);
        if (!eligible && !head)
        {
            await next(http);
            return;
        }

        using var state = new PublicRestResponseCache(http, head);
        _ = http.Response.Body;
        var original = http.Features.Get<IHttpResponseBodyFeature>();
        if (eligible)
        {
            http.Features.Set(state);
        }
        if (head)
        {
            http.Response.Body = Stream.Null;
        }
        try
        {
            if (eligible && optIn.IsPlugin && await state.OpenAsync("") is { } hit)
            {
                await hit.ExecuteAsync(http);
            }
            else
            {
                await next(http);
            }

            if (head || state._buffer is not null)
            {
                http.Features.Set(original);
            }
            await state.CompleteAsync();
        }
        finally
        {
            if (head || state._buffer is not null)
            {
                http.Features.Set(original);
            }
            http.Features.Set<PublicRestResponseCache>(null);
        }
    }

    public void Dispose() => _buffer?.Dispose();

    /// <summary>核心端点完成自己的授权后才可调用。请求键已包含路径与查询串。</summary>
    internal static ValueTask<IResult?> ReadAsync(HttpContext http, string key = "") =>
        http.Features.Get<PublicRestResponseCache>()?.OpenAsync(key) ?? ValueTask.FromResult<IResult?>(null);

    internal static bool IsMiss(HttpContext http) => http.Features.Get<PublicRestResponseCache>()?._miss == true;

    internal static void Exclude(HttpContext http)
    {
        if (http.Features.Get<PublicRestResponseCache>() is { } state)
        {
            state._excluded = true;
        }
    }

    private async ValueTask<IResult?> OpenAsync(string key)
    {
        var token = http.RequestAborted;
        if (http.Response.HasStarted || http.RequestServices.GetService<IPublicReadCache>() is not { } cache
            || await cache.OpenAsync(PublicReadAreas.Rest, key, cancellationToken: token) is not { } entry)
        {
            return null;
        }

        var headers = http.Response.Headers;
        var existingVary = headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (!AllowsVary(existingVary, entry.VaryByHeaders))
        {
            return null;
        }
        foreach (var name in entry.VaryByHeaders)
        {
            if (!existingVary.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, name);
            }
        }

        _entry = entry;
        if (await entry.ReadAsync(token) is { } bytes && TryRead(bytes) is { } saved)
        {
            return new Hit(saved);
        }
        _miss = true;
        if (!head)
        {
            _buffer = new PublicRestResponseBuffer(http.Response.Body);
            http.Response.Body = _buffer;
        }
        return null;
    }

    private async Task CompleteAsync()
    {
        if (head && _miss && !_excluded && AllowsResponse(http.Response, length: null))
        {
            http.Response.Headers.Append(CacheStatus, "NetPress-REST; fwd=uri-miss");
        }
        if (_buffer is not { Captured: true, Length: > 0 } buffer)
        {
            return;
        }

        var response = http.Response;
        var token = http.RequestAborted;
        if (!_excluded && AllowsResponse(response, buffer.Length))
        {
            response.Headers.Append(CacheStatus, "NetPress-REST; fwd=uri-miss");
            // 先执行 OnStarting，检查回调补齐的头。发送正文前保存，下一请求可立即读取。
            await response.StartAsync(token);
            if (AllowsResponse(response, buffer.Length))
            {
                var headers = SharedHeaders.Where(response.Headers.ContainsKey)
                    .ToDictionary(static name => name, name => response.Headers[name].ToArray(), StringComparer.OrdinalIgnoreCase);
                var payload = new RestCachePayload(headers, buffer.ToArray());
                await _entry!.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(payload, PublicRestCacheJson.Default.RestCachePayload), token);
            }
        }

        await buffer.ForwardAsync(token);
    }

    private static bool AllowsQuery(IQueryCollection query) =>
        (!query.TryGetValue("context", out var context) || context.Count == 1 && string.Equals(context[0], "view", StringComparison.OrdinalIgnoreCase))
        && !query.ContainsKey("password") && !query.ContainsKey("preview") && !query.ContainsKey("preview_id")
        && !query.ContainsKey("preview_nonce") && !query.ContainsKey("revisionCount") && !query.ContainsKey("parentSearch");

    private bool AllowsResponse(HttpResponse response, long? length) =>
        PublicReadCache.AllowsResponse(response) && IsJson(response.ContentType)
        && (length is null || response.ContentLength is not { } declared || declared == length)
        && AllowsVary(response.Headers.GetCommaSeparatedValues(HeaderNames.Vary), _entry!.VaryByHeaders)
        && response.Headers.Keys.All(key => SharedHeaders.Contains(key)
            || key.Equals(RequestErrors.HeaderName, StringComparison.OrdinalIgnoreCase)
            || key.Equals(CacheStatus, StringComparison.OrdinalIgnoreCase)
            || response.HasStarted && TransportHeaders.Contains(key));

    private static bool AllowsVary(string[] headers, IReadOnlyList<string> declared) =>
        headers.All(name => name != "*" && declared.Contains(name, StringComparer.OrdinalIgnoreCase));

    private static bool IsJson(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var type)
        && (type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || type.Suffix.Equals("json", StringComparison.OrdinalIgnoreCase));

    private RestCachePayload? TryRead(byte[] bytes)
    {
        if (bytes.Length > 512 * 1024)
        {
            return null;
        }
        try
        {
            var payload = JsonSerializer.Deserialize(bytes, PublicRestCacheJson.Default.RestCachePayload);
            if (payload is not { Headers: not null, Body.Length: > 0 and <= PublicRestResponseBuffer.MaximumBytes }
                || !payload.Headers.TryGetValue(HeaderNames.ContentType, out var contentType)
                || contentType is not [var mediaType] || !IsJson(mediaType)
                || !payload.Headers.All(static header => SharedHeaders.Contains(header.Key) && header.Value is not null
                    && header.Value.All(static value => value is not null && !value.AsSpan().ContainsAny('\r', '\n'))))
            {
                return null;
            }
            if (payload.Headers.TryGetValue(HeaderNames.ContentLength, out var limits)
                && (limits is not [var size] || !long.TryParse(size, out var length) || length != payload.Body.Length))
            {
                return null;
            }

            var storedHeaders = new HeaderDictionary();
            if (payload.Headers.TryGetValue(HeaderNames.Vary, out var vary))
            {
                storedHeaders[HeaderNames.Vary] = new StringValues(vary);
            }
            return AllowsVary(storedHeaders.GetCommaSeparatedValues(HeaderNames.Vary), _entry!.VaryByHeaders) ? payload : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class Hit(RestCachePayload saved) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
            response.StatusCode = StatusCodes.Status200OK;
            foreach (var (name, values) in saved.Headers)
            {
                response.Headers[name] = new StringValues(values);
            }
            response.Headers.Append(CacheStatus, "NetPress-REST; hit");
            return HttpMethods.IsHead(httpContext.Request.Method)
                ? Task.CompletedTask : response.Body.WriteAsync(saved.Body, httpContext.RequestAborted).AsTask();
        }
    }
}

internal sealed record RestCachePayload(Dictionary<string, string?[]> Headers, byte[] Body);

[JsonSerializable(typeof(RestCachePayload))]
internal sealed partial class PublicRestCacheJson : JsonSerializerContext;
