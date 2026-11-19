using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>验证插件异常映射、回退路径及响应关联编号。</summary>
public sealed class ApiExceptionMapperTests
{
    [Fact]
    public async Task 插件异常映射优先_未知异常及映射器失败返回安全响应()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ExceptionProbePlugin)], cancellationToken: ct);
        var id = site.Shell.Plugins.Single(static plugin => plugin.Instance is ExceptionProbePlugin).Context.Id;
        var prefix = $"/api/{id}/v1";
        var probe = site.Shell.Services.GetRequiredService<ExceptionProbe>();

        Assert.Equal(200, (await ApiClient.GetAsync(site, prefix + "/ok", cancellationToken: ct)).StatusCode);
        Assert.Equal(0, probe.MapperCreations);

        // ASP.NET Core 在 Accept 不匹配时会走 Results.Problem 自身的 JSON 写入。
        var headers = ApiClient.Headers(("Accept", "text/html"));
        var mapped = await ApiClient.GetAsync(site, prefix + "/mapped", headers: headers, cancellationToken: ct);
        var problem = ApiClient.Json(mapped);
        Assert.Equal(422, mapped.StatusCode);
        Assert.Equal("probe.invalid_slug", problem.GetProperty("code").GetString());
        Assert.Equal("already used", problem.GetProperty("fieldErrors").GetProperty("slug")[0].GetString());
        Assert.Equal("7", Assert.Single(mapped.Headers.RetryAfter));
        Assert.Equal(problem.GetProperty("traceId").GetString(), Assert.Single(mapped.Headers["X-Request-ID"]));

        var fallback = await ApiClient.GetAsync(site, prefix + "/core-bad-request", cancellationToken: ct);
        var fallbackProblem = ApiClient.Json(fallback);
        Assert.Equal(400, fallback.StatusCode);
        Assert.Equal("Errors.BadRequest", fallbackProblem.GetProperty("code").GetString());
        Assert.Equal("existing bad request", fallbackProblem.GetProperty("detail").GetString());

        foreach (var path in new[] { "/unknown", "/invalid", "/mapper-failed" })
        {
            var failed = await ApiClient.GetAsync(site, prefix + path, cancellationToken: ct);
            Assert.Equal(500, failed.StatusCode);
            Assert.DoesNotContain(PrivateDetail, failed.Body, StringComparison.Ordinal);
            var payload = ApiClient.Json(failed);
            Assert.Equal("Errors.Unexpected", payload.GetProperty("code").GetString());
            var traceId = Assert.Single(failed.Headers["X-Request-ID"]);
            Assert.Equal(traceId, payload.GetProperty("traceId").GetString());
            Assert.Contains(factory.Logs.Entries, entry => entry.Exception is not null && entry.Message.Contains(traceId!, StringComparison.Ordinal));
        }
    }

    private const string PrivateDetail = "private diagnostic detail";

    public sealed class ExceptionProbePlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddSingleton<ExceptionProbe>();
            services.AddScoped<IExceptionProblemMapper, ProbeMapper>();
        }

        public override void Configure(IShellBuilder shell) => shell.Api.Map("v1", api =>
        {
            api.MapGet("/ok", static () => Results.Ok());
            api.MapGet("/mapped", static IResult () => throw new ProbeArgumentException("slug"));
            api.MapGet("/unknown", static IResult () => throw new InvalidOperationException(PrivateDetail));
            api.MapGet("/core-bad-request", static IResult () => throw new ArgumentException("existing bad request"));
            api.MapGet("/invalid", static IResult () => throw new ProbeArgumentException("invalid"));
            api.MapGet("/mapper-failed", static IResult () => throw new ProbeArgumentException("failure"));
        });
    }

    private sealed class ExceptionProbe
    {
        public int MapperCreations { get; set; }
    }

    private sealed class ProbeArgumentException(string scenario) : ArgumentException(PrivateDetail)
    {
        public string Scenario { get; } = scenario;
    }

    private sealed class ProbeMapper : IExceptionProblemMapper
    {
        public ProbeMapper(ExceptionProbe probe) => probe.MapperCreations++;

        public ExceptionProblem? Map(Exception exception) => (exception as ProbeArgumentException)?.Scenario switch
        {
            "slug" => new ExceptionProblem(422, "probe.invalid_slug", "Choose a different slug.")
            {
                FieldErrors = new Dictionary<string, string[]> { ["slug"] = ["already used"] },
                RetryAfterSeconds = 7,
            },
            "invalid" => new ExceptionProblem(200, "probe.invalid", PrivateDetail),
            "failure" => throw new InvalidOperationException(PrivateDetail),
            _ => null,
        };
    }
}
