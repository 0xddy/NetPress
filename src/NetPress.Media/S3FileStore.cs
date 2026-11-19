using System.Net;
using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.StaticFiles;

namespace NetPress.Media;

/// <summary>使用 S3 签名请求读写媒体；公开地址可以指向桶或部署方的 CDN。</summary>
internal sealed class S3FileStore : IAtomicFileStore, IDisposable
{
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly string _publicBase;
    private readonly Lazy<IAmazonS3> _client;
    private static readonly FileExtensionContentTypeProvider Types = NativeMediaTypes.ContentTypes();

    public S3FileStore(S3MediaOptions options)
    {
        _bucket = !string.IsNullOrWhiteSpace(options.Bucket) ? options.Bucket : throw new InvalidOperationException("S3 媒体存储缺少桶名。");
        _prefix = string.IsNullOrWhiteSpace(options.KeyPrefix) ? "" : LocalFileStore.Normalize(options.KeyPrefix.TrimEnd('/')) + "/";
        _publicBase = Address(options.PublicBaseUrl, "PublicBaseUrl").AbsoluteUri.TrimEnd('/');
        var config = new AmazonS3Config { ForcePathStyle = options.ForcePathStyle ?? options.Endpoint is not null };
        if (options.Endpoint is { Length: > 0 })
        {
            config.ServiceURL = Address(options.Endpoint, "Endpoint").AbsoluteUri.TrimEnd('/');
            config.AuthenticationRegion = options.Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }
        _client = new Lazy<IAmazonS3>(() => new AmazonS3Client(config));
    }

    public string Name => "s3";

    public async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default) =>
        await _client.Value.PutObjectAsync(Put(path, content), cancellationToken);

    public async Task<bool> TryCreateAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        var request = Put(path, content);
        request.IfNoneMatch = "*";
        try
        {
            await _client.Value.PutObjectAsync(request, cancellationToken);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed || ex.ErrorCode == "ConditionalRequestConflict")
        {
            return false;
        }
    }

    public async Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _client.Value.GetObjectAsync(_bucket, Key(path), cancellationToken);
            var stream = response.ResponseStream;
            response.ResponseStream = null;
            return stream;
        }
        catch (AmazonS3Exception ex) when (Missing(ex))
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.Value.GetObjectMetadataAsync(_bucket, Key(path), cancellationToken);
            return true;
        }
        catch (AmazonS3Exception ex) when (Missing(ex))
        {
            return false;
        }
    }

    public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        await _client.Value.DeleteObjectAsync(_bucket, Key(path), cancellationToken);
    }

    public string PublicUrl(string path) =>
        _publicBase + "/" + string.Join('/', Key(path).Split('/').Select(Uri.EscapeDataString));

    public void Dispose()
    {
        if (_client.IsValueCreated)
            _client.Value.Dispose();
    }

    private string Key(string path) => _prefix + LocalFileStore.Normalize(path);

    private PutObjectRequest Put(string path, Stream content)
    {
        var mime = Types.TryGetContentType(path, out var contentType) ? contentType : "application/octet-stream";
        var request = new PutObjectRequest
        {
            BucketName = _bucket,
            Key = Key(path),
            InputStream = content,
            AutoCloseStream = false,
            AutoResetStreamPosition = false,
            ContentType = mime,
        };
        if (NativeMediaTypes.DownloadOnly(mime))
            request.Headers.ContentDisposition = "attachment";
        return request;
    }

    private static bool Missing(AmazonS3Exception ex) => ex.StatusCode == HttpStatusCode.NotFound && ex.ErrorCode != "NoSuchBucket";

    private static Uri Address(string? text, string setting) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
        && uri.Query.Length == 0 && uri.Fragment.Length == 0 ? uri : throw new InvalidOperationException($"Media:S3:{setting} 需要有效的 HTTP 或 HTTPS 地址。");
}
