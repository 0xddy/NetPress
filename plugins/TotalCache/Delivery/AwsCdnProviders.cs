using System.Net;
using Amazon;
using Amazon.CloudFront;
using Amazon.CloudFront.Model;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace NetPress.Plugins.TotalCache;

internal sealed class S3CdnObjectProvider : ICdnObjectProvider
{
    public bool Handles(string provider) => provider is "s3" or "s3_compatible" or "cf";

    public async Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var key = CdnObjectKeys.Probe(connection);
        using var content = new MemoryStream("NetPress"u8.ToArray());
        await UploadAsync(connection, new CdnObject(key, content, "text/plain", content.Length, "no-store"), cancellationToken);
        await DeleteAsync(connection, key, cancellationToken);
    }

    public async Task UploadAsync(CdnConnection connection, CdnObject file, CancellationToken cancellationToken)
    {
        using var client = Client(connection);
        var request = new PutObjectRequest
        {
            BucketName = connection.Require("Bucket"),
            Key = file.Key,
            InputStream = file.Content,
            AutoCloseStream = false,
            ContentType = file.ContentType,
        };
        request.Headers.CacheControl = file.CacheControl;
        await client.PutObjectAsync(request, cancellationToken);
    }

    public async Task DeleteAsync(CdnConnection connection, string key, CancellationToken cancellationToken)
    {
        using var client = Client(connection);
        try
        {
            await client.DeleteObjectAsync(connection.Require("Bucket"), key, cancellationToken);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound && error.ErrorCode == "NoSuchKey")
        {
            // 删除后的状态已经满足。
        }
    }

    private static AmazonS3Client Client(CdnConnection connection)
    {
        var region = connection.Options["Region"] ?? "us-east-1";
        var config = new AmazonS3Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(region),
            ForcePathStyle = connection.Provider == "s3_compatible",
            MaxErrorRetry = 1,
            Timeout = TimeSpan.FromSeconds(30),
        };
        if (connection.Options["Endpoint"] is { } endpoint)
        {
            config.ServiceURL = connection.Endpoint("Endpoint", endpoint).AbsoluteUri;
            config.AuthenticationRegion = region;
        }
        if (bool.TryParse(connection.Options["ForcePathStyle"], out var usePathStyle))
            config.ForcePathStyle = usePathStyle;

        return AwsCdnCredentials.Read(connection) is { } credentials
            ? new AmazonS3Client(credentials, config)
            : new AmazonS3Client(config);
    }
}

internal sealed class CloudFrontCdnEdgeProvider : ICdnEdgeProvider
{
    public bool Handles(string provider) => provider is "cf" or "cf2" or "cloudfront";

    public async Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        using var client = Client(connection);
        await VerifyDistributionAsync(client, connection, cancellationToken);
    }

    public async Task<CdnReceipt> PurgeAsync(CdnConnection connection, CdnEdgeTarget target, CancellationToken cancellationToken)
    {
        using var client = Client(connection);
        await VerifyDistributionAsync(client, connection, cancellationToken);
        var paths = target is { All: true, FullSite: true } ? ["/*"] : target.Paths
            .SelectMany(path => target.All || path.Contains('?', StringComparison.Ordinal) ? [path] : new[] { path, path + "?*" })
            .Distinct(StringComparer.Ordinal).ToArray();
        var receipt = CdnReceipt.Completed;
        foreach (var batch in paths.Chunk(100))
        {
            var response = await client.CreateInvalidationAsync(new CreateInvalidationRequest
            {
                DistributionId = connection.Require("DistributionId"),
                InvalidationBatch = new InvalidationBatch
                {
                    CallerReference = CallerReference(target, batch),
                    Paths = new Paths { Quantity = batch.Length, Items = [.. batch] },
                },
            }, cancellationToken);
            if (response.Invalidation is not { Id.Length: > 0, Status: "Completed" or "InProgress" })
                throw new CdnProviderException("CloudFront 未返回清理任务。");
            if (response.Invalidation.Status != "Completed")
                receipt = CdnReceipt.Accepted;
        }
        return receipt;
    }

    private static string CallerReference(CdnEdgeTarget target, string[] paths)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(target.RequestId + "\n" + string.Join('\n', paths));
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    private static async Task VerifyDistributionAsync(AmazonCloudFrontClient client, CdnConnection connection, CancellationToken token)
    {
        var result = await client.GetDistributionAsync(new GetDistributionRequest
        {
            Id = connection.Require("DistributionId"),
        }, token);
        var host = connection.PublicBase.IdnHost;
        var aliases = result.Distribution?.DistributionConfig?.Aliases?.Items;
        if (!string.Equals(result.Distribution?.DomainName, host, StringComparison.OrdinalIgnoreCase) &&
            aliases?.Contains(host, StringComparer.OrdinalIgnoreCase) != true)
        {
            throw new CdnProviderException("CloudFront 分发未绑定此公开主机。");
        }
        var allowed = (connection.Options["SiteAliases"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (aliases?.Any(alias => alias.Contains('*', StringComparison.Ordinal) ||
                !string.Equals(host, alias, StringComparison.OrdinalIgnoreCase) && !allowed.Contains(alias, StringComparer.OrdinalIgnoreCase)) == true)
        {
            throw new CdnProviderException("CloudFront 缓存清理须使用本站专用分发。");
        }
    }

    private static AmazonCloudFrontClient Client(CdnConnection connection)
    {
        var config = new AmazonCloudFrontConfig { RegionEndpoint = RegionEndpoint.USEast1, MaxErrorRetry = 1, Timeout = TimeSpan.FromSeconds(15) };
        if (connection.Options["CloudFrontEndpoint"] is { } endpoint)
        {
            config.ServiceURL = connection.Endpoint("CloudFrontEndpoint", endpoint).AbsoluteUri;
            config.AuthenticationRegion = "us-east-1";
        }
        return AwsCdnCredentials.Read(connection) is { } credentials
            ? new AmazonCloudFrontClient(credentials, config)
            : new AmazonCloudFrontClient(config);
    }
}

internal static class AwsCdnCredentials
{
    internal static AWSCredentials? Read(CdnConnection connection)
    {
        if (connection.Options["AccessKey"] is null && connection.Options["SecretKey"] is null)
            return null;
        var key = connection.Require("AccessKey");
        var secret = connection.Require("SecretKey");
        return connection.Options["SessionToken"] is { Length: > 0 } token
            ? new SessionAWSCredentials(key, secret, token)
            : new BasicAWSCredentials(key, secret);
    }
}
