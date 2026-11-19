using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Kernel.Http;

namespace NetPress.Kernel.Tests.Http;

/// <summary>同一公开资源在真实 HTTP 连接上的编码协商、条件请求、范围与私密响应。</summary>
public sealed class PublicResponseDeliveryTests
{
    [Fact]
    public async Task 浏览器按偏好读取相同样式的编码表示并尊重范围与私密策略()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(".sample { color: #123; }\n", 128)));
        var tag = new EntityTagHeaderValue("\"sample-style\"", isWeak: true);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IPublicResponsePolicy, AssetPolicy>();
        await using var app = builder.Build();
        app.MapMethods("/sample.css", [HttpMethods.Get, HttpMethods.Head], async (HttpContext http) =>
        {
            var rule = await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Asset, http.RequestAborted);
            await PublicResponseDelivery.ExecuteAsync(http, rule, context =>
            {
                if (context.Request.Query.ContainsKey("private"))
                    context.Response.Headers.CacheControl = "private, no-store";
                return Results.File(source, "text/css", entityTag: tag, enableRangeProcessing: true).ExecuteAsync(context);
            });
        });
        await app.StartAsync(ct);
        using var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None, UseCookies = false })
        {
            BaseAddress = new Uri(app.Urls.Single()),
        };

        async Task<HttpResponseMessage> GetAsync(string accept, string path = "/sample.css", string? header = null, string? value = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add(HeaderNames.AcceptEncoding, accept);
            if (header is not null)
                request.Headers.Add(header, value);
            return await client.SendAsync(request, ct);
        }

        // 通配只覆盖未列出的编码；两种编码解压后都与源文件逐字节相符。
        foreach (var (excluded, expected) in new[] { ("br", "gzip"), ("gzip", "br") })
        {
            using var response = await GetAsync($"{excluded};q=0, *;q=1");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expected, Assert.Single(response.Content.Headers.ContentEncoding));
            Assert.Contains(HeaderNames.AcceptEncoding, response.Headers.Vary);
            Assert.Equal(TimeSpan.FromMinutes(5), response.Headers.CacheControl?.MaxAge);
            Assert.Equal(tag.ToString(), response.Headers.ETag?.ToString());
            await using var encoded = await response.Content.ReadAsStreamAsync(ct);
            await using Stream decoded = expected == "br" ? new BrotliStream(encoded, CompressionMode.Decompress) : new GZipStream(encoded, CompressionMode.Decompress);
            using var plain = new MemoryStream();
            await decoded.CopyToAsync(plain, ct);
            Assert.Equal(source, plain.ToArray());
        }

        using var identity = await GetAsync("identity;q=1, br;q=0.4");
        Assert.Empty(identity.Content.Headers.ContentEncoding);
        Assert.Contains(HeaderNames.AcceptEncoding, identity.Headers.Vary);
        Assert.Equal(source, await identity.Content.ReadAsByteArrayAsync(ct));

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/sample.css");
        headRequest.Headers.Add(HeaderNames.AcceptEncoding, "br");
        using var head = await client.SendAsync(headRequest, ct);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal("br", Assert.Single(head.Content.Headers.ContentEncoding));
        Assert.Equal(tag.ToString(), head.Headers.ETag?.ToString());
        Assert.Null(head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(ct));

        using var validated = await GetAsync("br", header: HeaderNames.IfNoneMatch, value: identity.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.NotModified, validated.StatusCode);
        Assert.Equal(tag.ToString(), validated.Headers.ETag?.ToString());
        Assert.Contains(HeaderNames.AcceptEncoding, validated.Headers.Vary);
        Assert.Empty(await validated.Content.ReadAsByteArrayAsync(ct));

        using var range = await GetAsync("gzip", header: HeaderNames.Range, value: "bytes=2-7");
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Empty(range.Content.Headers.ContentEncoding);
        Assert.Equal($"bytes 2-7/{source.Length}", range.Content.Headers.ContentRange?.ToString());
        Assert.Equal(source[2..8], await range.Content.ReadAsByteArrayAsync(ct));
        using var refused = await GetAsync("identity;q=0, *;q=0");
        Assert.Equal(HttpStatusCode.NotAcceptable, refused.StatusCode);
        Assert.True(refused.Headers.CacheControl?.NoStore);
        Assert.Empty(await refused.Content.ReadAsByteArrayAsync(ct));

        using var personalized = await GetAsync("br", header: HeaderNames.Cookie, value: "session=fixture");
        Assert.Null(personalized.Headers.CacheControl);
        Assert.Empty(personalized.Content.Headers.ContentEncoding);
        Assert.DoesNotContain(HeaderNames.AcceptEncoding, personalized.Headers.Vary);
        using var restricted = await GetAsync("br", path: "/sample.css?private");
        Assert.True(restricted.Headers.CacheControl?.Private);
        Assert.True(restricted.Headers.CacheControl?.NoStore);
        Assert.Null(restricted.Headers.CacheControl?.MaxAge);
        Assert.Empty(restricted.Content.Headers.ContentEncoding);
        Assert.DoesNotContain(HeaderNames.AcceptEncoding, restricted.Headers.Vary);
    }

    private sealed class AssetPolicy : IPublicResponsePolicy
    {
        public ValueTask<PublicResponseRule?> EvaluateAsync(HttpContext http, PublicResponseKind kind, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<PublicResponseRule?>(new() { Brotli = true, Gzip = true, MaxAge = TimeSpan.FromMinutes(5) });
    }
}
