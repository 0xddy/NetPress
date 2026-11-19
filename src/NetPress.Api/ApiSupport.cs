using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Api;

/// <summary>Problem Details（RFC 9457）的统一写法。</summary>
/// <summary>本地地址（路径 + 查询 + 片段）的小工具。</summary>
public static class LocalUrls
{
    /// <summary>
    /// 把地址里的非 ASCII 字符（中文别名、空格）按 UTF-8 百分号编码，其余原样——<c>Location</c> 头只能是 ASCII，
    /// Kestrel 会拒绝带中文的值（内存管线不检查，所以只在真宿主上炸）。已经编码过的 <c>%XX</c> 不会被二次编码。
    /// </summary>
    /// <param name="url">本地地址。</param>
    /// <returns>ASCII 地址。</returns>
    public static string EncodeNonAscii(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.All(static c => c > ' ' && c < (char)127))
        {
            return url;
        }

        var builder = new System.Text.StringBuilder(url.Length + 16);
        foreach (var rune in url.EnumerateRunes())
        {
            if (rune.Value > ' ' && rune.Value < 127)
            {
                builder.Append((char)rune.Value);
            }
            else
            {
                builder.Append(Uri.EscapeDataString(rune.ToString()));
            }
        }

        return builder.ToString();
    }
}

public static class Problems
{
    /// <summary>语义键与参数保留到输出时，错误码始终使用未翻译的键。</summary>
    public static IResult BadRequest(string key, params object[] arguments) =>
        Problem(StatusCodes.Status400BadRequest, "Errors.BadRequest", key, arguments);

    /// <summary>字段错误扩展沿用原来的列表形状。</summary>
    public static IResult BadRequest(string key, IReadOnlyList<string> errors, params object[] arguments) =>
        Problem(StatusCodes.Status400BadRequest, "Errors.BadRequest", key, arguments,
            errors.Count > 0 ? new Dictionary<string, object?> { ["errors"] = errors } : null);

    public static IResult NotFound(string key, params object[] arguments) =>
        Problem(StatusCodes.Status404NotFound, "Errors.NotFound", key, arguments);

    public static IResult Conflict(string key, params object[] arguments) =>
        Problem(StatusCodes.Status409Conflict, "Errors.Conflict", key, arguments);

    public static IResult PreconditionFailed() =>
        Problem(StatusCodes.Status412PreconditionFailed, "Errors.PreconditionFailed", "ApiSupport.TheVersionSpecifiedByIfMatchIsNotTheCurrent");

    public static IResult InvalidPackageUrl(string key, params object[] arguments) =>
        Problem(StatusCodes.Status400BadRequest, "Errors.BadRequest", key, arguments, code: "url");

    /// <summary>外部或已翻译的说明必须显式走 Detail，不能成为错误码。</summary>
    public static IResult BadRequestDetail(string detail, IReadOnlyList<string>? errors = null, string code = "Errors.BadRequest") =>
        Detail(StatusCodes.Status400BadRequest, "Errors.BadRequest", detail, code,
            errors is { Count: > 0 } ? new Dictionary<string, object?> { ["errors"] = errors } : null);

    public static IResult NotFoundDetail(string detail, string code = "Errors.NotFound") =>
        Detail(StatusCodes.Status404NotFound, "Errors.NotFound", detail, code);

    public static IResult ConflictDetail(string detail, string code = "Errors.Conflict") =>
        Detail(StatusCodes.Status409Conflict, "Errors.Conflict", detail, code);

    public static IResult InvalidPackageUrlDetail(string detail) =>
        Detail(StatusCodes.Status400BadRequest, "Errors.BadRequest", detail, "url");

    /// <summary>否决原因可以是语义键或插件原文；未知文本按原样输出。</summary>
    public static IResult Rejected(IReadOnlyList<string> messages) => new LocalizedProblemResult(translator =>
    {
        var errors = messages.Select(message => TranslateKnown(translator, message)).ToArray();
        return Create(StatusCodes.Status422UnprocessableEntity, translator["Errors.Rejected"], string.Join(translator["Punctuation.Semicolon"].Value, errors),
            "Errors.Rejected", new Dictionary<string, object?> { ["errors"] = errors });
    });

    /// <summary>单条语义原因与占位参数也在响应输出时翻译。</summary>
    public static IResult Rejected(string key, params object[] arguments) => new LocalizedProblemResult(translator =>
    {
        string message = arguments.Length > 0 ? translator[key, arguments] : translator[key];
        return Create(StatusCodes.Status422UnprocessableEntity, translator["Errors.Rejected"], message,
            key, new Dictionary<string, object?> { ["errors"] = new[] { message } });
    });

    /// <summary>统一的语义键输出入口，扩展字段按原样保留。</summary>
    public static IResult Problem(int statusCode, string title, string key, object[]? arguments = null,
        IDictionary<string, object?>? extensions = null, string? code = null) => new LocalizedProblemResult(translator =>
            Create(statusCode, translator[title], arguments is { Length: > 0 } ? translator[key, arguments] : translator[key], code ?? key, extensions));

    /// <summary>输出外部说明；标题仍由统一层按请求语言翻译。</summary>
    public static IResult Detail(int statusCode, string title, string? detail, string? code = null,
        IDictionary<string, object?>? extensions = null) => new LocalizedProblemResult(translator =>
            Create(statusCode, translator[title], detail, code ?? title, extensions));

    /// <summary>包安装成功但激活失败时，保留失败状态与扩展，并在输出时补充安装说明。</summary>
    internal static IResult WithDetail(IResult original, string key, params object[] arguments) => new LocalizedProblemResult(translator =>
    {
        var problem = original is LocalizedProblemResult localized
            ? localized.Resolve(translator)
            : Create(StatusCodes.Status422UnprocessableEntity, translator["Admin.ActivationFailed"], null, "Admin.ActivationFailed", null);
        problem.Detail = translator[key, [.. arguments, problem.Detail ?? string.Empty]];
        return problem;
    });

    private static string TranslateKnown(IStringLocalizer translator, string message)
    {
        var translated = translator[message];
        return translated.ResourceNotFound ? message : translated.Value;
    }

    private static ProblemDetails Create(int status, string title, string? detail, string code, IDictionary<string, object?>? extensions)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail };
        if (extensions is not null)
        {
            foreach (var extension in extensions)
            {
                problem.Extensions[extension.Key] = extension.Value;
            }
        }

        problem.Extensions["code"] = code;
        return problem;
    }

    /// <summary>仅在执行结果时解析请求作用域的翻译器，保证请求语言与响应一致。</summary>
    private sealed class LocalizedProblemResult(Func<IStringLocalizer, ProblemDetails> resolve) : IResult
    {
        internal ProblemDetails Resolve(IStringLocalizer translator) => resolve(translator);

        public Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            var translator = httpContext.RequestServices.GetRequiredService<IStringLocalizer>();
            var problem = Resolve(translator);
            SetProblemMetadata(httpContext, problem);
            return Results.Problem(problem).ExecuteAsync(httpContext);
        }
    }

    internal static string GetTraceId(HttpContext context) => Activity.Current?.Id ?? context.TraceIdentifier;

    internal static void SetProblemMetadata(HttpContext context, ProblemDetails problem)
    {
        var traceId = GetTraceId(context);
        context.Response.Headers["X-Request-ID"] = traceId;
        problem.Extensions["traceId"] = traceId;
        if (!problem.Extensions.ContainsKey("code"))
        {
            var status = problem.Status ?? context.Response.StatusCode;
            problem.Extensions["code"] = status switch
            {
                StatusCodes.Status400BadRequest => "Errors.BadRequest",
                StatusCodes.Status401Unauthorized => "Errors.Unauthenticated",
                StatusCodes.Status403Forbidden => "Errors.Forbidden",
                StatusCodes.Status404NotFound => "Errors.NotFound",
                StatusCodes.Status409Conflict => "Errors.Conflict",
                StatusCodes.Status500InternalServerError => "Errors.Unexpected",
                _ => "Errors.Http" + status.ToString(CultureInfo.InvariantCulture),
            };
        }
    }

    /// <summary>从地址安装的请求体里的地址：http / https 的完整地址才算数。</summary>
    /// <param name="text">地址。</param>
    /// <param name="url">解析出的地址。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool TryPackageUrl(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? url)
    {
        url = null;
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        url = parsed;
        return true;
    }

}

/// <summary>分页：<c>page / pageSize</c> 参数，响应带 <c>X-Total-Count</c>、<c>X-Total-Pages</c> 与 <c>Link</c> 头。</summary>
public static class Paging
{
    /// <summary>从查询串读分页参数。</summary>
    /// <param name="http">请求。</param>
    /// <param name="defaultSize">默认每页条数。</param>
    /// <param name="maxSize">每页上限。</param>
    /// <returns>页码与每页条数。</returns>
    public static (int Page, int PageSize) Read(HttpContext http, int defaultSize, int maxSize)
    {
        ArgumentNullException.ThrowIfNull(http);
        var page = ReadInt(http.Request.Query["page"], 1);
        var size = ReadInt(http.Request.Query["pageSize"], defaultSize);
        return (Math.Max(page, 1), Math.Clamp(size, 1, maxSize));
    }

    /// <summary>写分页头。</summary>
    /// <param name="http">请求。</param>
    /// <param name="page">页码。</param>
    /// <param name="pageSize">每页条数。</param>
    /// <param name="total">总条数。</param>
    public static void WriteHeaders(HttpContext http, int page, int pageSize, int total)
    {
        ArgumentNullException.ThrowIfNull(http);
        var totalPages = total == 0 ? 0 : (total + pageSize - 1) / pageSize;
        http.Response.Headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);
        http.Response.Headers["X-Total-Pages"] = totalPages.ToString(CultureInfo.InvariantCulture);
        var links = new List<string>(2);
        if (page > 1)
        {
            links.Add($"<{PageUrl(http, page - 1)}>; rel=\"prev\"");
        }

        if (page < totalPages)
        {
            links.Add($"<{PageUrl(http, page + 1)}>; rel=\"next\"");
        }

        if (links.Count > 0)
        {
            http.Response.Headers.Link = string.Join(", ", links);
        }
    }

    /// <summary>读整数查询参数。</summary>
    /// <param name="value">值。</param>
    /// <param name="fallback">缺省。</param>
    /// <returns>整数。</returns>
    public static int ReadInt(StringValues value, int fallback) =>
        int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static string PageUrl(HttpContext http, int page)
    {
        var query = new Dictionary<string, StringValues>(http.Request.Query, StringComparer.OrdinalIgnoreCase)
        {
            ["page"] = page.ToString(CultureInfo.InvariantCulture),
        };
        return http.Request.Path + QueryString.Create(query.SelectMany(static kv => kv.Value.Select(v => new KeyValuePair<string, string?>(kv.Key, v)))).ToUriComponent();
    }
}

/// <summary>一页资源的响应体。</summary>
/// <typeparam name="T">资源。</typeparam>
/// <param name="Items">本页。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record PageResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total)
{
    /// <summary>总页数。</summary>
    public int TotalPages => Total == 0 ? 0 : (Total + PageSize - 1) / PageSize;
}

/// <summary>ETag 与条件请求：单条资源的 ETag 是弱标签 <c>W/"{version}"</c>，没有版本号的整体响应用内容哈希的强标签。</summary>
public static class Etags
{
    /// <summary>由版本号生成 ETag。</summary>
    /// <param name="version">版本号。</param>
    /// <returns>ETag。</returns>
    public static string Of(int version) => $"W/\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>由响应正文生成强 ETag：<c>"{base64url(SHA-256)}"</c>。</summary>
    /// <param name="payload">已序列化的响应正文。</param>
    /// <returns>ETag。</returns>
    public static string OfContent(ReadOnlySpan<byte> payload)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(payload, hash);
        return $"\"{Base64Url.EncodeToString(hash)}\"";
    }

    /// <summary><c>If-None-Match</c> 是否命中某个标签（<c>*</c> 也算命中；按 RFC 9110 的弱比较，<c>W/</c> 前缀忽略）。</summary>
    /// <param name="http">请求。</param>
    /// <param name="etag">当前标签（含引号）。</param>
    /// <returns>命中为 <see langword="true"/>。</returns>
    public static bool NotModified(HttpContext http, string etag)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrEmpty(etag);
        foreach (var header in http.Request.Headers.IfNoneMatch)
        {
            if (header is null)
            {
                continue;
            }

            foreach (var part in header.Split(','))
            {
                var tag = part.Trim();
                if (tag.StartsWith("W/", StringComparison.Ordinal))
                {
                    tag = tag[2..].Trim();
                }

                if (tag == "*" || string.Equals(tag, etag, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary><c>If-None-Match</c> 是否命中。</summary>
    /// <param name="http">请求。</param>
    /// <param name="version">当前版本。</param>
    /// <returns>命中为 <see langword="true"/>。</returns>
    public static bool NotModified(HttpContext http, int version)
    {
        ArgumentNullException.ThrowIfNull(http);
        var header = http.Request.Headers.IfNoneMatch;
        return header.Count > 0 && header.Any(h => h is not null && Matches(h, version));
    }

    /// <summary><c>If-Match</c> 给了且不是当前版本。</summary>
    /// <param name="http">请求。</param>
    /// <param name="version">当前版本。</param>
    /// <returns>不匹配为 <see langword="true"/>。</returns>
    public static bool PreconditionFails(HttpContext http, int version)
    {
        ArgumentNullException.ThrowIfNull(http);
        var header = http.Request.Headers.IfMatch;
        return header.Count > 0 && !header.Any(h => h is not null && (h == "*" || Matches(h, version)));
    }

    /// <summary>写 ETag 头。</summary>
    /// <param name="http">请求。</param>
    /// <param name="version">版本号。</param>
    public static void Write(HttpContext http, int version)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Response.Headers.ETag = Of(version);
    }

    private static bool Matches(string header, int version)
    {
        foreach (var part in header.Split(','))
        {
            var tag = part.Trim();
            if (tag.StartsWith("W/", StringComparison.Ordinal))
            {
                tag = tag[2..];
            }

            if (tag.Trim('"') == version.ToString(CultureInfo.InvariantCulture))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>请求身份的便捷读法。</summary>
public static class RequestIdentity
{
    /// <summary>当前身份：登录用户、系统或匿名。</summary>
    /// <param name="http">请求。</param>
    /// <returns>身份。</returns>
    public static ClaimsPrincipal Principal(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.User;
    }

    /// <summary>是否已登录（或系统身份）。</summary>
    /// <param name="principal">身份。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool IsAuthenticated(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Identity?.IsAuthenticated == true || principal.IsSystem();
    }
}

/// <summary>JSON 字段字典的读写：请求体里的 <c>fields</c> 是任意 JSON 对象。</summary>
public static class JsonFields
{
    /// <summary>把 JSON 对象转成字段字典。</summary>
    /// <param name="element">对象；<see langword="null"/> 或非对象为空字典。</param>
    /// <returns>字典。</returns>
    public static Dictionary<string, JsonElement> ToDictionary(JsonElement? element)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (var property in obj.EnumerateObject())
            {
                result[property.Name] = property.Value.Clone();
            }
        }

        return result;
    }

    /// <summary>把字段字典转成 JSON 节点。</summary>
    /// <param name="fields">字典。</param>
    /// <returns>对象节点。</returns>
    public static JsonObject ToNode(IReadOnlyDictionary<string, JsonElement> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var node = new JsonObject();
        foreach (var (name, value) in fields)
        {
            node[name] = ToNode(value);
        }

        return node;
    }

    /// <summary>任意 JSON 值转节点（<see cref="JsonValue.Create(JsonElement, System.Text.Json.Nodes.JsonNodeOptions?)"/> 不接受对象与数组）。</summary>
    /// <param name="value">值。</param>
    /// <returns>节点；JSON null 为 <see langword="null"/>。</returns>
    public static JsonNode? ToNode(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => JsonObject.Create(value),
        JsonValueKind.Array => JsonArray.Create(value),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => JsonValue.Create(value),
    };

    /// <summary>把术语字典（分类法 → ID 列表）转成 JSON 节点。</summary>
    /// <param name="terms">字典。</param>
    /// <returns>对象节点。</returns>
    public static JsonObject TermsToNode(IReadOnlyDictionary<string, IReadOnlyList<long>> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var node = new JsonObject();
        foreach (var (taxonomy, ids) in terms)
        {
            node[taxonomy] = new JsonArray([.. ids.Select(static id => (JsonNode?)JsonValue.Create(id))]);
        }

        return node;
    }

    /// <summary>读请求体里的术语对象（分类法 → ID 数组）。</summary>
    /// <param name="element">对象。</param>
    /// <returns>字典。</returns>
    public static Dictionary<string, IReadOnlyList<long>> ToTerms(JsonElement? element)
    {
        var result = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        if (element is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (var property in obj.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Array)
                {
                    result[property.Name] = [.. property.Value.EnumerateArray().Where(static v => v.ValueKind == JsonValueKind.Number).Select(static v => v.GetInt64())];
                }
            }
        }

        return result;
    }
}

/// <summary>将核心和插件的领域异常转换为 REST Problem Details。</summary>
public sealed partial class DomainExceptionFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        object? result;
        try
        {
            result = await next(context);
        }
        catch (Exception exception) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested)
        {
            result = MapException(http, exception);
        }

        if (result is ProblemHttpResult problem)
        {
            Problems.SetProblemMetadata(http, problem.ProblemDetails);
        }
        return result;
    }

    private static IResult MapException(HttpContext http, Exception exception)
    {
        try
        {
            foreach (var mapper in http.RequestServices.GetServices<IExceptionProblemMapper>())
            {
                if (mapper.Map(exception) is not { } problem)
                    continue;
                if (problem.StatusCode is < 400 or > 599 || string.IsNullOrWhiteSpace(problem.Code) ||
                    string.IsNullOrWhiteSpace(problem.Detail) || problem.RetryAfterSeconds is < 0)
                {
                    throw new InvalidOperationException("异常映射器返回的 Problem Details 无效。"); // i18n: ignore — 仅写入宿主异常日志的开发者诊断。
                }

                if (problem.RetryAfterSeconds is { } retryAfter)
                    http.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                var extensions = new Dictionary<string, object?> { ["code"] = problem.Code };
                if (problem.FieldErrors is { Count: > 0 } fields)
                    extensions.Add("fieldErrors", fields);
                return Results.Problem(statusCode: problem.StatusCode, detail: problem.Detail, extensions: extensions);
            }
        }
        catch (Exception mappingFailure) when (!http.RequestAborted.IsCancellationRequested)
        {
            return Unexpected(http, new AggregateException(exception, mappingFailure));
        }

        return exception switch
        {
            ContentNotFoundException or UserNotFoundException => Problems.NotFoundDetail(exception.Message),
            ContentConflictException => Problems.ConflictDetail(exception.Message),
            ContentException or UserException or ArgumentException => Problems.BadRequestDetail(exception.Message),
            JsonException => Problems.BadRequest("ApiSupport.TheRequestBodyIsNotValidJSON", exception.Message),
            _ => Unexpected(http, exception),
        };
    }

    private static IResult Unexpected(HttpContext http, Exception exception)
    {
        var logger = http.RequestServices.GetRequiredService<ILogger<DomainExceptionFilter>>();
        LogUnexpected(logger, Problems.GetTraceId(http), exception);
        return Results.Problem(statusCode: StatusCodes.Status500InternalServerError);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "REST 请求失败，编号 {TraceId}")]
    private static partial void LogUnexpected(ILogger logger, string traceId, Exception exception);
}
