using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AngleSharp.Html.Parser;
using NetPress.Api.Models;
using NetPress.Caching;
using NetPress.Kernel.Networking;

namespace NetPress.Api.Endpoints;

/// <summary>正文链接预览只缓存标题和位图。网页与图标的每次连接都使用已检查的实际 IP。</summary>
internal sealed class LinkPreviewReader(IObjectCache cache) : IDisposable
{
    private const int MaxHtmlBytes = 150 * 1024;
    private const int MaxIconBytes = 24 * 1024;
    private readonly SemaphoreSlim _slots = new(6, 6);
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = DownloadConnection.ConnectPublicAsync,
        MaxResponseHeadersLength = 16,
        MaxResponseDrainSize = 0,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    internal static bool TryAddress(string? value, [NotNullWhen(true)] out Uri? address)
    {
        address = null;
        if (value is not { Length: > 0 and <= 4096 } || value.Any(char.IsControl) || value.Contains('\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
        {
            return false;
        }

        address = uri.Fragment.Length == 0 ? uri : new UriBuilder(uri) { Fragment = "" }.Uri;
        return true;
    }

    internal async ValueTask<LinkPreviewResponse?> ReadAsync(Uri address, CancellationToken cancellationToken)
    {
        var key = "link-preview:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)));
        try
        {
            return await cache.GetOrCreateAsync(key, token => FetchAsync(address, token), [], TimeSpan.FromHours(1), cancellationToken);
        }
        catch (Exception error) when (IsFetchFailure(error, cancellationToken))
        {
            return null;
        }
    }

    private async ValueTask<LinkPreviewResponse> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        if (!await _slots.WaitAsync(0, cancellationToken))
            throw new IOException();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var (message, page) = await GetAsync(address, "text/html, application/xhtml+xml", deadline.Token);
            using var response = message;
            response.EnsureSuccessStatusCode();
            var contentType = response.Content.Headers.ContentType;
            if (contentType?.MediaType is not { } type ||
                (!type.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
                    !type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)))
            {
                throw new IOException();
            }

            var bytes = await ReadAsync(response.Content, MaxHtmlBytes, deadline.Token);
            using var document = new HtmlParser().ParseDocument(DecodeHtml(bytes, contentType.CharSet));
            var title = string.Join(' ', (document.Title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (title.Length > 512)
                title = title[..512];

            var iconPath = document.Head?.QuerySelectorAll("link[rel][href]")
                .FirstOrDefault(static link => (link.GetAttribute("rel") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Contains("icon", StringComparer.OrdinalIgnoreCase))?.GetAttribute("href");
            var icon = await ReadIconAsync(page, iconPath, deadline.Token, cancellationToken);
            if (title.Length == 0 && icon is null)
                throw new IOException();

            return new LinkPreviewResponse(title.Length > 0 ? title : null, icon);
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<string?> ReadIconAsync(Uri page, string? path, CancellationToken deadline, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !Uri.TryCreate(page, path, out var candidate) || !TryAddress(candidate.AbsoluteUri, out var address))
            return null;

        try
        {
            var (message, _) = await GetAsync(address, "image/*", deadline);
            using var response = message;
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxIconBytes)
                return null;

            var bytes = await ReadAsync(response.Content, MaxIconBytes + 1, deadline);
            if (bytes.Length > MaxIconBytes || IconType(bytes) is not { } type)
                return null;

            return $"data:{type};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (Exception error) when (IsFetchFailure(error, cancellationToken))
        {
            return null;
        }
    }

    private async Task<(HttpResponseMessage Response, Uri Address)> GetAsync(Uri address, string accept, CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("NetPress-LinkPreview/1.0");
            request.Headers.Accept.ParseAdd(accept);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return (response, address);

            using (response)
            {
                if (redirects == 5 || response.Headers.Location is not { } location || !Uri.TryCreate(address, location, out var next) ||
                    !TryAddress(next.AbsoluteUri, out var safe))
                {
                    throw new IOException();
                }

                address = safe;
            }
        }
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, int limit, CancellationToken cancellationToken)
    {
        var bytes = new byte[limit];
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
        return count == bytes.Length ? bytes : bytes[..count];
    }

    private static string DecodeHtml(byte[] bytes, string? charset)
    {
        var encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
                // 未识别的编码继续使用 UTF-8，并让读取器识别 BOM。
            }
        }

        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string? IconType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith<byte>([0, 0, 1, 0]))
            return "image/x-icon";
        if (bytes.StartsWith<byte>([137, 80, 78, 71, 13, 10, 26, 10]))
            return "image/png";
        if (bytes.StartsWith<byte>([255, 216, 255]))
            return "image/jpeg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return "image/gif";
        return bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8) ? "image/webp" : null;
    }

    private static bool IsFetchFailure(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or IOException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    public void Dispose()
    {
        _http.Dispose();
        _slots.Dispose();
    }
}
