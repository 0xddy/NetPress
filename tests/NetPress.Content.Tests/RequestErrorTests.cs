using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Api;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同一真实站点经过请求失败、插件翻译、绑定失败、断流与恢复，公开协议始终安全且可关联日志。</summary>
public sealed class RequestErrorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 请求失败保留安全协议_插件翻译与绑定冲突可恢复_断流取消不追加错误()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(RequestErrorPlugin)], configure: null, theme: null, themesPath: null,
            install: true, cancellationToken: Ct,
            hostServices: static services => services.AddSingleton<IShellPipelineContributor, ErrorPagePipeline>());
        var probe = site.Shell.Services.GetRequiredService<RequestErrorProbe>();
        var prefix = $"/api/{site.Shell.Plugins.Single(static plugin => plugin.Instance is RequestErrorPlugin).Context.Id}/v1";

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.Services.AddLogSink(factory.Logs);
        builder.Services.AddSingleton(site.ShellHost);
        builder.Services.AddProblemDetails();
        builder.WebHost.ConfigureKestrel(static kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.UseNetPressErrors();
        app.UseNetPressShell();
        await app.StartAsync(Ct);
        using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };

        // 成功请求不构造插件翻译器；失败响应的编号与原始异常日志相同。
        using (var success = await client.GetAsync(prefix + "/ok", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
            Assert.Equal(0, probe.MapperCreated);
        }

        using (var unknown = await client.GetAsync(prefix + "/unknown", Ct))
        {
            var problem = await ProblemAsync(unknown, HttpStatusCode.InternalServerError, "Errors.Unexpected");
            Assert.DoesNotContain(RequestErrorProbe.Secret, problem.ToString(), StringComparison.Ordinal);
            var entry = Assert.Single(factory.Logs.Entries, e => ReferenceEquals(e.Exception, probe.Unknown));
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Contains(problem.GetProperty("traceId").GetString()!, entry.Message, StringComparison.Ordinal);
        }
        using (var outputFailed = await client.GetAsync(prefix + "/output-json", Ct))
        {
            var problem = await ProblemAsync(outputFailed, HttpStatusCode.InternalServerError, "Errors.Unexpected");
            Assert.DoesNotContain(RequestErrorProbe.Secret, problem.ToString(), StringComparison.Ordinal);
            Assert.Equal(LogLevel.Error, Assert.Single(factory.Logs.Entries, entry => ReferenceEquals(entry.Exception, probe.OutputJson)).Level);
        }

        // 插件认识的 ArgumentException 必须优先于核心的宽泛 400 映射。
        using (var mapped = await client.GetAsync(prefix + "/plugin", Ct))
        {
            var problem = await ProblemAsync(mapped, HttpStatusCode.UnprocessableEntity, "sample.invalid_slug");
            Assert.Equal("请换一个地址。", problem.GetProperty("detail").GetString());
            Assert.Equal("地址已被使用。", Assert.Single(problem.GetProperty("fieldErrors").GetProperty("slug").EnumerateArray()).GetString());
            Assert.Equal(TimeSpan.FromSeconds(7), mapped.Headers.RetryAfter!.Delta);
        }

        foreach (var path in new[] { "/mapper-failed", "/mapper-invalid" })
        {
            using var failed = await client.GetAsync(prefix + path, Ct);
            var problem = await ProblemAsync(failed, HttpStatusCode.InternalServerError, "Errors.Unexpected");
            Assert.DoesNotContain(RequestErrorProbe.Secret, problem.ToString(), StringComparison.Ordinal);
            var original = path == "/mapper-failed" ? probe.MappingOriginal : probe.InvalidOriginal;
            var entry = Assert.Single(factory.Logs.Entries, e => e.Exception is AggregateException aggregate && aggregate.InnerExceptions.Contains(original));
            var aggregate = Assert.IsType<AggregateException>(entry.Exception);
            Assert.Equal(2, aggregate.InnerExceptions.Count);
            Assert.Contains(aggregate.InnerExceptions, exception => ReferenceEquals(exception, original));
            if (path == "/mapper-failed")
                Assert.Contains(probe.MappingFailure, aggregate.InnerExceptions);
        }

        // 真实端点绑定失败：错误 JSON 与错误媒体类型都保持 Problem Details。
        using (var body = new StringContent("{\"name\":", Encoding.UTF8, "application/json"))
        using (var malformed = await client.PostAsync(prefix + "/bind", body, Ct))
            await ProblemAsync(malformed, HttpStatusCode.BadRequest, "Errors.BadRequest");
        using (var body = new StringContent("plain", Encoding.UTF8, "text/plain"))
        using (var unsupported = await client.PostAsync(prefix + "/bind", body, Ct))
            await ProblemAsync(unsupported, HttpStatusCode.UnsupportedMediaType, "Errors.UnsupportedMediaType");
        using (var badQuery = await client.GetAsync(prefix + "/number?value=wrong", Ct))
            await ProblemAsync(badQuery, HttpStatusCode.BadRequest, "Errors.BadRequest");
        using (var descriptorConflict = await client.GetAsync(prefix + "/descriptor-conflict", Ct))
            await ProblemAsync(descriptorConflict, HttpStatusCode.Conflict, "shell.conflict");
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/failure-page"))
        {
            Assert.True(request.Headers.TryAddWithoutValidation("Accept", "not a media type"));
            using var badAccept = await client.SendAsync(request, Ct);
            await ProblemAsync(badAccept, HttpStatusCode.UnprocessableEntity, "sample.invalid_slug");
        }

        // 用户并发保存走真实 API：旧版本返回 409，随后使用新版本仍能保存。
        var users = await TestUsers.CreateAsync(site, Ct);
        var userPath = $"/api/v1/users/{users.Author.GetUserId()}";
        var first = await ApiClient.SendAsync(site, "PUT", userPath, new { displayName = "第一次修改", version = 0 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        var conflict = await ApiClient.SendAsync(site, "PUT", userPath, new { displayName = "过时修改", version = 0 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal("user.conflict", ApiClient.Json(conflict).GetProperty("code").GetString());
        Assert.Equal(conflict.Headers["X-Request-ID"].ToString(), ApiClient.Json(conflict).GetProperty("traceId").GetString());
        var recovered = await ApiClient.SendAsync(site, "PUT", userPath, new { displayName = "恢复后的修改", version = ApiClient.Json(first).GetProperty("version").GetInt32() }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, recovered.StatusCode);

        // 页面协商 HTML，并转义插件允许公开的文字；HEAD 保留错误头而不写正文。
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/failure-page"))
        {
            request.Headers.Accept.ParseAdd("text/html");
            using var page = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, page.StatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
            var html = await page.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
            Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
            Assert.Contains(Assert.Single(page.Headers.GetValues("X-Request-ID")), html, StringComparison.Ordinal);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Head, prefix + "/unknown"))
        using (var head = await client.SendAsync(request, Ct))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, head.StatusCode);
            Assert.Equal("application/problem+json", head.Content.Headers.ContentType!.MediaType);
            Assert.Empty(await head.Content.ReadAsByteArrayAsync(Ct));
            Assert.Single(head.Headers.GetValues("X-Request-ID"));
        }

        // 已经发出的正文保留原样；故障后连接中止，不能在部分正文后追加 JSON。
        using (var streaming = await client.GetAsync(prefix + "/stream", HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, streaming.StatusCode);
            await using var stream = await streaming.Content.ReadAsStreamAsync(Ct);
            var buffer = new byte["partial".Length];
            await stream.ReadExactlyAsync(buffer, Ct);
            Assert.Equal("partial", Encoding.UTF8.GetString(buffer));
            probe.StreamFailure.TrySetResult();
            using var rest = new MemoryStream();
            await Assert.ThrowsAnyAsync<IOException>(() => stream.CopyToAsync(rest, Ct));
            Assert.Empty(rest.ToArray());
        }
        await WaitAsync(() => site.Shell.ActiveRequests == 0);
        Assert.Single(factory.Logs.Entries, e => ReferenceEquals(e.Exception, probe.StreamException));

        // 浏览器实际取消不计 500；无取消令牌的 OperationCanceledException 仍是服务错误。
        using (var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct))
        {
            var pending = client.GetAsync(prefix + "/cancel", canceled.Token);
            await probe.CancellationEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await canceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            await probe.CancellationExited.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await WaitAsync(() => site.Shell.ActiveRequests == 0);
        }
        Assert.DoesNotContain(factory.Logs.Entries, static e => e.Category == typeof(RequestErrorMiddleware).FullName && e.Message.Contains("/cancel ", StringComparison.Ordinal));
        using (var falseCancel = await client.GetAsync(prefix + "/false-cancel", Ct))
            await ProblemAsync(falseCancel, HttpStatusCode.InternalServerError, "Errors.Unexpected");
        using (var final = await client.GetAsync(prefix + "/ok", Ct))
            Assert.Equal(HttpStatusCode.OK, final.StatusCode);
        await app.StopAsync(Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl!.NoStore);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var problem = document.RootElement.Clone();
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal(Assert.Single(response.Headers.GetValues("X-Request-ID")), problem.GetProperty("traceId").GetString());
        return problem;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private sealed class ErrorPagePipeline : IShellPipelineContributor
    {
        public int Order => -898;

        public void Configure(IApplicationBuilder app, ShellBuildContext context) => app.Use(async (http, next) =>
        {
            if (http.Request.Path == "/failure-page")
                throw new ArgumentException("<script>公开文本</script>");
            await next(http);
        });
    }
}

/// <summary>请求场景插件，翻译自己的参数错误并提供可控的延迟失败端点。</summary>
public sealed class RequestErrorPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        services.AddSingleton<RequestErrorProbe>();
        services.AddSingleton<IExceptionProblemMapper, RequestScenarioMapper>();
    }

    public override void Configure(IShellBuilder shell) => shell.Api.Map("v1", api =>
    {
        api.MapGet("/ok", static () => Results.Text("ok"));
        api.MapMethods("/unknown", ["GET", "HEAD"], static (RequestErrorProbe probe) => Throw(probe.Unknown));
        api.MapGet("/output-json", static (RequestErrorProbe probe) => new BrokenJsonResult(probe));
        api.MapGet("/plugin", static () => Throw(new ArgumentException("private draft")));
        api.MapGet("/mapper-failed", static (RequestErrorProbe probe) => Throw(probe.MappingOriginal));
        api.MapGet("/mapper-invalid", static (RequestErrorProbe probe) => Throw(probe.InvalidOriginal));
        api.MapGet("/false-cancel", static () => Throw(new OperationCanceledException("没有请求取消")));
        api.MapGet("/descriptor-conflict", static () => Throw(new ShellDescriptorConflictException(1, 2)));
        api.MapGet("/number", static (int value) => Results.Text(value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        api.MapPost("/bind", static (RequestErrorInput input) => Results.Text(input.Name));
        api.MapGet("/stream", static async (HttpContext http, RequestErrorProbe probe) =>
        {
            http.Response.ContentType = "text/plain";
            await http.Response.WriteAsync("partial", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            await probe.StreamFailure.Task.WaitAsync(http.RequestAborted);
            throw probe.StreamException;
        });
        api.MapGet("/cancel", static async (HttpContext http, RequestErrorProbe probe) =>
        {
            probe.CancellationEntered.TrySetResult();
            try
            { await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted); }
            finally { probe.CancellationExited.TrySetResult(); }
        });
    });

    private static IResult Throw(Exception exception) => throw exception;

    private sealed class BrokenJsonResult(RequestErrorProbe probe) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => throw probe.OutputJson;
    }
}

/// <summary>测试端点绑定输入。</summary>
public sealed class RequestErrorInput
{
    public string Name { get; set; } = "";
}

/// <summary>单站点错误原件与断流信号。</summary>
public sealed class RequestErrorProbe
{
    public const string Secret = "password=private-db-secret";
    public Exception Unknown { get; } = new InvalidOperationException(Secret);
    public JsonException OutputJson { get; } = new(Secret);
    public Exception MappingOriginal { get; } = new InvalidOperationException("original " + Secret);
    public Exception InvalidOriginal { get; } = new InvalidOperationException("invalid " + Secret);
    public Exception MappingFailure { get; } = new InvalidOperationException("mapper " + Secret);
    public Exception StreamException { get; } = new InvalidOperationException("stream " + Secret);
    public TaskCompletionSource StreamFailure { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource CancellationEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource CancellationExited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int MapperCreated { get; set; }
}

/// <summary>按引用识别受控失败，其他异常留给核心翻译。</summary>
public sealed class RequestScenarioMapper : IExceptionProblemMapper
{
    private readonly RequestErrorProbe _probe;

    public RequestScenarioMapper(RequestErrorProbe probe)
    {
        _probe = probe;
        probe.MapperCreated++;
    }

    public ExceptionProblem? Map(Exception exception)
    {
        if (ReferenceEquals(exception, _probe.MappingOriginal))
            throw _probe.MappingFailure;
        if (ReferenceEquals(exception, _probe.InvalidOriginal))
            return new ExceptionProblem(200, "invalid", "不应公开");
        return exception is ArgumentException { Message: "private draft" or "<script>公开文本</script>" } argument
            ? new ExceptionProblem(422, "sample.invalid_slug", argument.Message == "private draft" ? "请换一个地址。" : argument.Message)
            {
                FieldErrors = new Dictionary<string, string[]> { ["slug"] = ["地址已被使用。"] },
                RetryAfterSeconds = 7,
            }
            : null;
    }
}
