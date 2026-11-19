using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;

namespace NetPress.Kernel.Http;

/// <summary>把已确认公开的资源策略应用于浏览器响应，并在输出边界选择内容编码。</summary>
public static class PublicResponseDelivery
{
    private static readonly object TransportKey = new();
    private static readonly object VariationKey = new();
    private static readonly object BrowserHeadersKey = new();
    private static readonly BrotliCompressionProvider Brotli = new(Options.Create(new BrotliCompressionProviderOptions()));
    private static readonly GzipCompressionProvider Gzip = new(Options.Create(new GzipCompressionProviderOptions()));
    private static readonly HashSet<string> Compressible = new(ResponseCompressionDefaults.MimeTypes, StringComparer.OrdinalIgnoreCase)
    {
        "image/svg+xml", "application/manifest+json", "application/rss+xml", "application/atom+xml",
    };

    /// <summary>合并本次请求参与的规则。期限取最短，编码和可选响应头需要各方均允许。</summary>
    public static async ValueTask<PublicResponseRule?> SelectAsync(HttpContext http, PublicResponseKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        cancellationToken.ThrowIfCancellationRequested();
        if (!PublicRequest(http) || !PublicResponse(http.Response))
            return null;
        PublicResponseRule? selected = null;
        foreach (var policy in http.RequestServices.GetServices<IPublicResponsePolicy>())
        {
            if (await policy.EvaluateAsync(http, kind, cancellationToken) is not { } rule)
                continue;
            selected = selected is null ? rule : new PublicResponseRule
            {
                MaxAge = selected.MaxAge is { } first && rule.MaxAge is { } second ? TimeSpan.FromTicks(Math.Min(first.Ticks, second.Ticks)) : selected.MaxAge ?? rule.MaxAge,
                Expires = selected.Expires && rule.Expires,
                ETag = selected.ETag && rule.ETag,
                LastModified = selected.LastModified && rule.LastModified,
                Gzip = selected.Gzip && rule.Gzip,
                Brotli = selected.Brotli && rule.Brotli,
            };
        }
        return selected;
    }

    /// <summary>在生产端确定状态、可见性和表示后设置缓存期限，保留源端的验证器和其他缓存指令。</summary>
    public static void ApplyHeaders(HttpContext http, PublicResponseRule? rule, bool variesByIdentity = false)
    {
        ArgumentNullException.ThrowIfNull(http);
        var response = http.Response;
        if (rule is null || response.HasStarted || !PublicRequest(http) || !PublicResponse(response))
            return;
        var typed = response.GetTypedHeaders();
        if (rule.MaxAge is { } duration)
        {
            var source = SourceCacheHeaders(http);
            var seconds = Math.Max(0, duration.Ticks / TimeSpan.TicksPerSecond);
            var age = TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond);
            var policy = typed.CacheControl ?? new CacheControlHeaderValue();
            policy.Public = true;
            policy.MaxAge = age;
            typed.CacheControl = policy;
            if (rule.Expires)
            {
                var clock = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                var now = clock.GetUtcNow();
                typed.Expires = now.AddTicks(Math.Min(age.Ticks, DateTimeOffset.MaxValue.UtcTicks - now.UtcTicks));
            }
            http.Items[BrowserHeadersKey] = new BrowserHeaders(source, CacheHeaders.Read(response));
        }
        if (variesByIdentity)
        {
            AddVary(response, HeaderNames.Cookie);
            AddVary(response, HeaderNames.Authorization);
        }
        if ((rule.Gzip || rule.Brotli) && !NoTransform(http) && (IsCompressible(response.ContentType) || response.StatusCode == StatusCodes.Status304NotModified))
            Vary(http);
    }

    /// <summary>共享正文使用源端缓存条件。交付器生成的浏览器期限仅用于客户端。</summary>
    public static (string? CacheControl, bool Expires) ReadSourceCacheHeaders(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var source = SourceCacheHeaders(http);
        return (source.CacheControl, source.Expires is not null);
    }

    private static CacheHeaders SourceCacheHeaders(HttpContext http)
    {
        var current = CacheHeaders.Read(http.Response);
        return http.Items.TryGetValue(BrowserHeadersKey, out var value) && value is BrowserHeaders applied && applied.Result == current
            ? applied.Source
            : current;
    }

    /// <summary>判断当前响应的唯一内容编码是否由此交付器在传输时生成，供上层缓存保留未编码的原始数据。</summary>
    public static bool HasTransportEncoding(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.Items.TryGetValue(TransportKey, out var value) && value is string coding &&
            string.Equals(http.Response.Headers.ContentEncoding.ToString(), coding, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>判断由交付器加入的 Accept-Encoding 分区，包含最终选择原始编码的响应。</summary>
    public static bool HasEncodingVariation(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.Items.ContainsKey(VariationKey) &&
            http.Response.Headers.GetCommaSeparatedValues(HeaderNames.Vary).Contains(HeaderNames.AcceptEncoding, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>输出指定的公开表示。按客户端偏好复用 ASP.NET Core 压缩流；断点续传和已编码内容沿用生产端协议。</summary>
    public static async Task ExecuteAsync(HttpContext http, PublicResponseRule? rule, RequestDelegate write, bool variesByIdentity = false)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(write);
        if (rule is null || !PublicRequest(http) || !PublicResponse(http.Response) || http.Response.HasStarted)
        {
            await write(http);
            return;
        }
        // FileResult 或静态文件中间件会在写入前决定 206、304、412 等状态。发送头之前再核对。
        http.Response.OnStarting(static state =>
        {
            var (context, active, varyIdentity) = ((HttpContext, PublicResponseRule, bool))state;
            ApplyHeaders(context, active, varyIdentity);
            return Task.CompletedTask;
        }, (http, rule, variesByIdentity));
        var encoding = Negotiate(http, rule);
        try
        {
            if (HttpMethods.IsHead(http.Request.Method))
            {
                await write(http);
                if (!http.Response.HasStarted && encoding.ShouldCompressResponse(http) && encoding.GetCompressionProvider(http) is { } provider)
                {
                    http.Response.Headers.ContentEncoding = provider.EncodingName;
                    http.Response.ContentLength = null;
                }
            }
            else
            {
                await new ResponseCompressionMiddleware(write, encoding).Invoke(http);
            }
        }
        catch (NoAcceptableEncodingException) when (!http.Response.HasStarted)
        {
            // 源端本可成功返回正文，但请求不接受此表示可用的任何编码。
            var headers = http.Response.Headers;
            headers.Remove(HeaderNames.ETag);
            headers.Remove(HeaderNames.LastModified);
            headers.Remove(HeaderNames.Expires);
            headers.Remove(HeaderNames.AcceptRanges);
            headers.Remove(HeaderNames.ContentRange);
            headers.Remove(HeaderNames.ContentDisposition);
            headers.CacheControl = "no-store";
            http.Response.StatusCode = StatusCodes.Status406NotAcceptable;
            http.Response.ContentType = null;
            http.Response.ContentLength = 0;
            Vary(http);
            // 这是完成的协商响应。避免宿主为无正文的错误状态另行生成表示。
            await http.Response.StartAsync(http.RequestAborted);
        }
        // 无正文的响应及测试宿主可能尚未触发 OnStarting。
        if (!http.Response.HasStarted)
            ApplyHeaders(http, rule, variesByIdentity);
    }

    private static bool PublicRequest(HttpContext http) =>
        (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) &&
        !http.User.Identities.Any(static user => user.IsAuthenticated) && !http.Request.Headers.ContainsKey(HeaderNames.Authorization) &&
        !http.Request.Headers.ContainsKey(HeaderNames.Cookie);

    private static bool PublicResponse(HttpResponse response)
    {
        if (response.StatusCode is not (StatusCodes.Status200OK or StatusCodes.Status206PartialContent or StatusCodes.Status304NotModified)
            || response.Headers.ContainsKey(HeaderNames.SetCookie) || response.Headers.GetCommaSeparatedValues(HeaderNames.Vary).Contains("*", StringComparer.Ordinal))
        {
            return false;
        }
        return !response.Headers.TryGetValue(HeaderNames.CacheControl, out var raw) ||
            CacheControlHeaderValue.TryParse(raw.ToString(), out var control) && !control.Private && !control.NoStore && !control.NoCache &&
            control.MaxAge != TimeSpan.Zero && control.SharedMaxAge != TimeSpan.Zero;
    }

    private static bool NoTransform(HttpContext http) =>
        http.Request.GetTypedHeaders().CacheControl?.NoTransform == true || http.Response.GetTypedHeaders().CacheControl?.NoTransform == true;

    private static bool IsCompressible(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType))
            return false;
        var separator = contentType.IndexOf(';', StringComparison.Ordinal);
        return Compressible.Contains((separator < 0 ? contentType : contentType[..separator]).Trim());
    }

    private static void Vary(HttpContext http)
    {
        if (AddVary(http.Response, HeaderNames.AcceptEncoding))
            http.Items[VariationKey] = true;
    }

    private static bool AddVary(HttpResponse response, string header)
    {
        var vary = response.Headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (vary.Contains(header, StringComparer.OrdinalIgnoreCase) || vary.Contains("*", StringComparer.Ordinal))
            return false;
        response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, header);
        return true;
    }

    private sealed record BrowserHeaders(CacheHeaders Source, CacheHeaders Result);

    private readonly record struct CacheHeaders(string? CacheControl, string? Expires)
    {
        internal static CacheHeaders Read(HttpResponse response) => new(
            response.Headers.TryGetValue(HeaderNames.CacheControl, out var control) ? control.ToString() : null,
            response.Headers.TryGetValue(HeaderNames.Expires, out var expires) ? expires.ToString() : null);
    }

    private static Negotiation Negotiate(HttpContext http, PublicResponseRule rule)
    {
        double? br = null, gzip = null, identity = null, wildcard = null;
        if (StringWithQualityHeaderValue.TryParseList(http.Request.Headers.AcceptEncoding, out var values))
        {
            foreach (var item in values)
            {
                var quality = item.Quality ?? 1;
                if (item.Value.Equals("br", StringComparison.OrdinalIgnoreCase))
                    br = Math.Min(br ?? 1, quality);
                else if (item.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase))
                    gzip = Math.Min(gzip ?? 1, quality);
                else if (item.Value.Equals("identity", StringComparison.OrdinalIgnoreCase))
                    identity = Math.Min(identity ?? 1, quality);
                else if (item.Value.Equals("*", StringComparison.Ordinal))
                    wildcard = Math.Min(wildcard ?? 1, quality);
            }
        }
        var b = rule.Brotli ? br ?? wildcard ?? 0 : 0;
        var g = rule.Gzip ? gzip ?? wildcard ?? 0 : 0;
        var acceptableIdentity = identity is { } explicitIdentity ? explicitIdentity > 0 : wildcard != 0;
        ICompressionProvider? selected = null;
        if (b > 0 && b >= g && b >= identity.GetValueOrDefault())
            selected = Brotli;
        else if (g > 0 && g >= identity.GetValueOrDefault())
            selected = Gzip;
        return new Negotiation(selected, acceptableIdentity, rule.Brotli || rule.Gzip);
    }

    private sealed class Negotiation(ICompressionProvider? selected, bool identity, bool enabled) : IResponseCompressionProvider
    {
        public bool CheckRequestAcceptsCompression(HttpContext context) => true;

        public ICompressionProvider? GetCompressionProvider(HttpContext context) => selected;

        public bool ShouldCompressResponse(HttpContext context)
        {
            var response = context.Response;
            if (!PublicRequest(context) || !PublicResponse(response) || response.StatusCode == StatusCodes.Status304NotModified ||
                response.Headers.ContainsKey(HeaderNames.ContentEncoding))
            {
                return false;
            }
            // 同一强 ETag 不得标识不同的编码字节。允许共享验证器的源端可先提供弱 ETag。
            var canEncode = enabled && !context.Request.Headers.ContainsKey(HeaderNames.Range) &&
                response.StatusCode == StatusCodes.Status200OK && !response.Headers.ContainsKey(HeaderNames.ContentRange) &&
                !NoTransform(context) && IsCompressible(response.ContentType) &&
                (!response.Headers.ContainsKey(HeaderNames.ETag) || response.GetTypedHeaders().ETag?.IsWeak == true);
            if (!identity && (!canEncode || selected is null))
                throw new NoAcceptableEncodingException();
            if (canEncode)
                Vary(context);
            if (canEncode && selected is not null)
                context.Items[TransportKey] = selected.EncodingName;
            return canEncode;
        }
    }

    private sealed class NoAcceptableEncodingException : Exception;
}
