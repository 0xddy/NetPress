using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Networking;

namespace NetPress.Transfer;

/// <summary>下载到的一个附件。</summary>
/// <param name="Content">文件内容（调用方释放）。</param>
/// <param name="FileName">文件名（取自地址最后一段）。</param>
/// <param name="ContentType">响应声称的类型；没有为 <see langword="null"/>。</param>
public sealed record FetchedAttachment(Stream Content, string FileName, string? ContentType) : IDisposable
{
    /// <inheritdoc />
    public void Dispose() => Content.Dispose();
}

/// <summary>导入时按 <c>wp:attachment_url</c> 取回文件。测试与内网迁移可以换一个实现（后注册的赢）。</summary>
public interface IAttachmentFetcher
{
    /// <summary>下载。</summary>
    /// <param name="url">文件地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文件；取不到（地址不允许、404、太大、超时）为 <see langword="null"/>。</returns>
    Task<FetchedAttachment?> FetchAsync(Uri url, CancellationToken cancellationToken = default);
}

/// <summary>
/// HTTP 下载：只认 http / https，缺省拒绝本机与内网地址（WXR 是上传来的文件，里面的地址不可信，防 SSRF），
/// 超过 <see cref="TransferOptions.MaxAttachmentBytes"/> 就放弃。文件先读进内存流，媒体库按魔数识别类型。
/// </summary>
public sealed class HttpAttachmentFetcher : IAttachmentFetcher, IDisposable
{
    private readonly TransferOptions _options;
    private readonly ILogger<HttpAttachmentFetcher> _logger;
    private readonly HttpClient _http;

    /// <summary>创建下载器。</summary>
    /// <param name="options">配置。</param>
    /// <param name="logger">日志。</param>
    public HttpAttachmentFetcher(TransferOptions options, ILogger<HttpAttachmentFetcher> logger)
        : this(options, logger, CreateHandler(options))
    {
    }

    internal HttpAttachmentFetcher(TransferOptions options, ILogger<HttpAttachmentFetcher> logger, SocketsHttpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _logger = logger;
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("NetPress-Importer/1.0");
    }

    internal static SocketsHttpHandler CreateHandler(TransferOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            UseCookies = false,
            UseProxy = options.AllowPrivateAddresses,
            ConnectCallback = options.AllowPrivateAddresses ? null : DownloadConnection.ConnectPublicAsync,
        };
    }

    /// <inheritdoc />
    public async Task<FetchedAttachment?> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        // ResponseHeadersRead 把正文读取交给调用方，超时也须覆盖下载正文的阶段。
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.AttachmentTimeout);
        var token = deadline.Token;
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is { } length && length > _options.MaxAttachmentBytes)
            {
                return null;
            }

            var buffer = new MemoryStream();
            await using (var body = await response.Content.ReadAsStreamAsync(token))
            {
                var chunk = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(chunk, token)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > _options.MaxAttachmentBytes)
                    {
                        await buffer.DisposeAsync();
                        return null;
                    }
                }
            }

            buffer.Position = 0;
            var finalUrl = response.RequestMessage?.RequestUri ?? url;
            var fileName = Uri.UnescapeDataString(finalUrl.Segments[^1].Trim('/'));
            if (fileName.Length == 0)
            {
                fileName = "attachment";
            }

            return new FetchedAttachment(buffer, fileName, response.Content.Headers.ContentType?.MediaType);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or SocketException)
        {
            TransferLog.FetchFailed(_logger, ex, url);
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
