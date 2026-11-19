using System.Text.Json;
using Microsoft.Extensions.Logging;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal sealed record CdnPublishedFiles
{
    public Guid Generation { get; set; }
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>只有成功发布的对象才参与 URL 改写。发布清单在同站节点之间共享。</summary>
internal sealed class CdnPublication(ISettingStore settings, CdnDeployment deployment)
{
    internal const string Key = TotalCachePlugin.Id + ".cdn.objects";

    internal async Task<CdnPublishedFiles> ReadAsync(ResourceDeliverySettings config, CancellationToken token)
    {
        var index = await settings.GetAsync(Key, ResourceDeliveryJson.Default.CdnPublishedFiles, token);
        return index is not null && index.Generation == config.CdnGeneration ? index : new CdnPublishedFiles { Generation = config.CdnGeneration };
    }

    internal async Task<IReadOnlyDictionary<string, string>?> PublishedAsync(ResourceDeliverySettings config, CancellationToken token) =>
        config.CdnEnabled && CdnProviders.Find(config.CdnProvider) is { Push: true } &&
        deployment.Resolve(config.CdnProvider, config.CdnOrigin) is not null ? (await ReadAsync(config, token)).Files : null;

    internal Task SaveAsync(CdnPublishedFiles index, CancellationToken token) =>
        settings.SaveAsync(Key, JsonSerializer.SerializeToElement(index, ResourceDeliveryJson.Default.CdnPublishedFiles), TotalCachePlugin.Id, token);
}

internal static partial class CdnFailures
{
    internal static bool IsRemote(Exception error) => error is
        IOException or HttpRequestException or OperationCanceledException or JsonException or
        Amazon.Runtime.AmazonClientException or Amazon.Runtime.AmazonServiceException or
        Azure.RequestFailedException or Azure.Identity.AuthenticationFailedException or FluentFTP.Exceptions.FtpException;

    internal static void Log(ILogger logger, string operation, Exception error) => Rejected(logger, operation, error.GetType().Name,
        error switch
        {
            HttpRequestException { StatusCode: { } status } => (int)status,
            Amazon.Runtime.AmazonServiceException aws => (int)aws.StatusCode,
            Azure.RequestFailedException azure => azure.Status,
            _ => null,
        });

    [LoggerMessage(Level = LogLevel.Warning, Message = "CDN 操作 {Operation} 未确认（{FailureType}，HTTP {Status}）。")]
    private static partial void Rejected(ILogger logger, string operation, string failureType, int? status);
}
