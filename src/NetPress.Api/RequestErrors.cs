using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Api;

/// <summary>宿主兜底与 Shell 共用的请求错误边界；翻译器只在失败时解析。</summary>
public sealed class RequestErrorMiddleware(RequestDelegate next, ILogger<RequestErrorMiddleware> logger)
{
    private static readonly object Logged = new();

    public async Task InvokeAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var traceId = RequestErrors.TraceId(http);
        if (!http.Response.HasStarted)
            http.Response.Headers[RequestErrors.HeaderName] = traceId;
        try
        {
            await next(http);
            // 绑定失败、授权拒绝等可能只设置状态。已有响应保留其协议与正文。
            if (!http.Response.HasStarted && http.Response.StatusCode >= 400 &&
                http.Response.ContentLength is null or 0 && http.Response.ContentType is null)
            {
                await RequestErrors.WriteAsync(http, new ExceptionProblem(http.Response.StatusCode,
                    RequestErrors.Code(http.Response.StatusCode), RequestErrors.Text(http, RequestErrors.Code(http.Response.StatusCode))));
            }
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            // 浏览器离开或主动取消不是服务器故障，不向已断开的客户端写错误页。
            http.Abort();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ExceptionProblem problem;
            try
            {
                problem = RequestErrors.Map(http, exception);
            }
            catch (Exception mappingFailure) when (mappingFailure is not OutOfMemoryException)
            {
                exception = new AggregateException("异常翻译失败；保留原始异常与翻译异常。", exception, mappingFailure); // i18n: ignore — 仅供开发者日志，不输出给用户。
                problem = RequestErrors.Unexpected(http);
            }

            if ((problem.StatusCode >= 500 || exception is ArgumentException or JsonException || http.Response.HasStarted) &&
                http.Items.TryAdd(Logged, true))
            {
                RequestErrorLog.Failed(logger, problem.StatusCode >= 500 || http.Response.HasStarted ? LogLevel.Error : LogLevel.Warning,
                    exception, traceId, http.Request.Method,
                    http.Request.Path.Value ?? "/", problem.Code, problem.StatusCode);
            }

            if (http.Response.HasStarted)
            {
                http.Abort();
                return;
            }

            http.Response.Clear();
            await RequestErrors.WriteAsync(http, problem);
        }
    }
}

/// <summary>统一的编号、错误翻译及最终输出。</summary>
internal static class RequestErrors
{
    internal const string HeaderName = "X-Request-ID";
    private static readonly object TraceKey = new();

    internal static string TraceId(HttpContext http)
    {
        if (http.Items.TryGetValue(TraceKey, out var existing))
            return (string)existing!;
        var trace = Activity.Current?.Id ?? http.TraceIdentifier;
        if (string.IsNullOrEmpty(trace))
            trace = Guid.NewGuid().ToString("N");
        http.Items[TraceKey] = trace;
        return trace;
    }

    internal static string Text(HttpContext http, string key) =>
        (http.RequestServices.GetService<IStringLocalizer>() ?? I18n.Source)[key].Value;

    internal static void Customize(ProblemDetailsContext context)
    {
        context.ProblemDetails.Extensions.TryAdd("code", Code(context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode));
        context.ProblemDetails.Extensions["traceId"] = TraceId(context.HttpContext);
        context.HttpContext.Response.Headers[HeaderName] = TraceId(context.HttpContext);
    }

    internal static string Code(int status) => status switch
    {
        400 => I18n.Mark("Errors.BadRequest"),
        401 => I18n.Mark("Errors.Unauthenticated"),
        403 => I18n.Mark("Errors.Forbidden"),
        404 => I18n.Mark("Errors.NotFound"),
        409 => I18n.Mark("Errors.Conflict"),
        412 => I18n.Mark("Errors.PreconditionFailed"),
        413 => I18n.Mark("Errors.PayloadTooLarge"),
        415 => I18n.Mark("Errors.UnsupportedMediaType"),
        422 => I18n.Mark("Errors.Rejected"),
        429 => I18n.Mark("Errors.TooManyRequests"),
        503 => I18n.Mark("Errors.Unavailable"),
        _ => status >= 500 ? I18n.Mark("Errors.Unexpected") : I18n.Mark("Errors.BadRequest"),
    };

    internal static ExceptionProblem Unexpected(HttpContext http) =>
        new(500, "Errors.Unexpected", Text(http, "Errors.Unexpected"));

    internal static ExceptionProblem Map(HttpContext http, Exception exception)
    {
        foreach (var mapper in http.RequestServices.GetServices<IExceptionProblemMapper>())
        {
            if (mapper.Map(exception) is not { } mapped)
                continue;
            if (mapped.StatusCode is < 400 or > 599 || string.IsNullOrWhiteSpace(mapped.Code) ||
                string.IsNullOrWhiteSpace(mapped.Detail) || mapped.RetryAfterSeconds < 0)
            {
                throw new InvalidOperationException("异常翻译器返回了无效的公开错误说明。"); // i18n: ignore — 仅供开发者日志，不输出给用户。
            }
            return mapped;
        }

        return exception switch
        {
            ContentNotFoundException => new(404, "content.not_found", exception.Message),
            UserNotFoundException => new(404, "user.not_found", exception.Message),
            ContentConflictException => new(409, "content.conflict", exception.Message),
            UserConflictException => new(409, "user.conflict", exception.Message),
            ShellDescriptorConflictException => new(409, "shell.conflict", Text(http, "Errors.Conflict")),
            ContentException => new(400, "content.invalid", exception.Message),
            UserException => new(400, "user.invalid", exception.Message),
            BadHttpRequestException { StatusCode: 400, InnerException: JsonException } =>
                new(400, Code(400), Text(http, I18n.Mark("ApiSupport.TheRequestBodyIsNotValidJSON"))),
            BadHttpRequestException bad => new(bad.StatusCode, Code(bad.StatusCode), Text(http, Code(bad.StatusCode))),
            ArgumentException => new(400, "request.invalid", Text(http, "Errors.BadRequest")),
            ShellNotReadyException => new(503, "Errors.Unavailable", Text(http, "Errors.Unavailable")) { RetryAfterSeconds = 2 },
            _ => Unexpected(http),
        };
    }

    internal static async Task WriteAsync(HttpContext http, ExceptionProblem problem)
    {
        var response = http.Response;
        response.StatusCode = problem.StatusCode;
        // 空错误响应可能已经带有端点的私有缓存策略，保留已有 no-store 指令。
        if (!CacheControlHeaderValue.TryParse(response.Headers.CacheControl.ToString(), out var cache) || !cache.NoStore)
            response.Headers.CacheControl = "no-store";
        response.Headers[HeaderName] = TraceId(http);
        if (problem.RetryAfterSeconds is { } seconds)
            response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        var html = !http.Request.Path.StartsWithSegments("/api") &&
            MediaTypeHeaderValue.TryParseList([http.Request.Headers.Accept.ToString()], out var accepted) &&
            accepted.Any(static accept => accept.Quality.GetValueOrDefault(1) > 0 && accept.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase));
        response.ContentType = html ? "text/html; charset=utf-8" : "application/problem+json";
        if (HttpMethods.IsHead(http.Request.Method))
            return;
        var title = Text(http, Code(problem.StatusCode));
        if (html)
        {
            var encode = HtmlEncoder.Default;
            await response.WriteAsync($"<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{encode.Encode(title)}</title></head><body><main><h1>{encode.Encode(title)}</h1><p>{encode.Encode(problem.Detail)}</p><p>{encode.Encode(Text(http, I18n.Mark("Errors.Reference")))}: <code>{encode.Encode(TraceId(http))}</code></p></main></body></html>", http.RequestAborted);
            return;
        }

        var details = new ProblemDetails { Status = problem.StatusCode, Title = title, Detail = problem.Detail };
        details.Extensions["code"] = problem.Code;
        details.Extensions["traceId"] = TraceId(http);
        if (problem.FieldErrors is not null)
            details.Extensions["fieldErrors"] = problem.FieldErrors;
        await Results.Problem(details).ExecuteAsync(http);
    }
}

internal static partial class RequestErrorLog
{
    [LoggerMessage(EventId = 1000, Message = "请求 {TraceId} {Method} {Path} 失败：{Code}（HTTP {StatusCode}）")]
    internal static partial void Failed(ILogger logger, LogLevel level, Exception exception, string traceId, string method, string path, string code, int statusCode);
}

/// <summary>宿主在 Shell 之前安装最终错误边界。</summary>
public static class RequestErrorApplicationBuilderExtensions
{
    public static IApplicationBuilder UseNetPressErrors(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<RequestErrorMiddleware>();
    }
}
