using Azure;
using Azure.Identity;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace NetPress.Plugins.TotalCache;

/// <summary>通过 Azure Blob SDK 使用账户密钥或 Azure 托管标识写入对象。</summary>
internal sealed class AzureObjectProvider : ICdnObjectProvider
{
    public bool Handles(string provider) => provider is "azure" or "azuremi";

    public async Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var probe = GetContainer(connection).GetBlobClient(CdnObjectKeys.Probe(connection));
        await using var data = new MemoryStream([1]);
        try
        {
            await probe.UploadAsync(data, new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/octet-stream", CacheControl = "no-store" },
            }, cancellationToken);
            try
            {
                var properties = await probe.GetPropertiesAsync(cancellationToken: cancellationToken);
                if (properties.Value.ContentLength != data.Length)
                    throw new CdnProviderException("Azure Blob Storage 测试对象长度不一致。");
            }
            finally
            {
                await probe.DeleteIfExistsAsync(cancellationToken: cancellationToken);
            }
        }
        catch (RequestFailedException error)
        {
            throw RequestError(error);
        }
        catch (AuthenticationFailedException)
        {
            throw new CdnProviderException("Azure 托管标识认证失败。");
        }
    }

    public async Task UploadAsync(CdnConnection connection, CdnObject file, CancellationToken cancellationToken)
    {
        HttpObjectRequests.SplitKey(file.Key);
        try
        {
            var blob = GetContainer(connection).GetBlobClient(file.Key);
            await blob.UploadAsync(file.Content, new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = file.ContentType, CacheControl = file.CacheControl },
            }, cancellationToken);
        }
        catch (RequestFailedException error)
        {
            throw RequestError(error);
        }
        catch (AuthenticationFailedException)
        {
            throw new CdnProviderException("Azure 托管标识认证失败。");
        }
    }

    public async Task DeleteAsync(CdnConnection connection, string key, CancellationToken cancellationToken)
    {
        HttpObjectRequests.SplitKey(key);
        try
        {
            var blob = GetContainer(connection).GetBlobClient(key);
            await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
        }
        catch (RequestFailedException error)
        {
            throw RequestError(error);
        }
        catch (AuthenticationFailedException)
        {
            throw new CdnProviderException("Azure 托管标识认证失败。");
        }
    }

    private static BlobContainerClient GetContainer(CdnConnection connection)
    {
        var accountName = connection.Require("AccountName");
        if (accountName.Length is < 3 or > 24 || accountName.Any(character => character is not (>= 'a' and <= 'z' or >= '0' and <= '9')))
            throw new CdnProviderException("Azure 存储账户名无效。");

        var endpoint = connection.Endpoint("Endpoint", $"https://{accountName}.blob.core.windows.net");
        var name = connection.Require("Container");
        var options = new BlobClientOptions();
        if (connection.Provider == "azuremi")
        {
            if (endpoint.Scheme != Uri.UriSchemeHttps)
                throw new CdnProviderException("Azure 托管标识要求 HTTPS 存储端点。");
            var identity = connection.Options["ClientId"] is { Length: > 0 } clientId
                ? ManagedIdentityId.FromUserAssignedClientId(clientId)
                : ManagedIdentityId.SystemAssigned;
            return new BlobServiceClient(endpoint, new ManagedIdentityCredential(identity), options).GetBlobContainerClient(name);
        }

        try
        {
            var credential = new StorageSharedKeyCredential(accountName, connection.Require("AccountKey"));
            return new BlobServiceClient(endpoint, credential, options).GetBlobContainerClient(name);
        }
        catch (FormatException)
        {
            throw new CdnProviderException("Azure 存储账户密钥格式无效。");
        }
    }

    private static CdnProviderException RequestError(RequestFailedException error) =>
        new($"Azure Blob Storage 请求失败（HTTP {error.Status}）。");
}
