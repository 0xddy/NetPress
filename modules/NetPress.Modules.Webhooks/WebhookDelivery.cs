using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using NetPress.Jobs;

namespace NetPress.Modules.Webhooks;

internal sealed class WebhookSettings
{
    public bool Published { get; set; }
    public bool Deleted { get; set; }
    public bool Comment { get; set; }
}

internal sealed class WebhookEvent
{
    public required Guid DeliveryId { get; set; }
    public required string Name { get; set; }
    public required DateTimeOffset OccurredAt { get; set; }
    public required long ObjectId { get; set; }
    public required string ObjectType { get; set; }
    public long? ContentId { get; set; }
}

internal sealed class WebhookJob
{
    public required string Target { get; set; }
    public required WebhookEvent Event { get; set; }
}

[JsonSerializable(typeof(WebhookEvent))]
[JsonSerializable(typeof(WebhookSettings))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class WebhookJson : JsonSerializerContext;

/// <summary>仅接受部署配置中的目的地址；重试时核对指纹，避免把旧事件交给新接收方。</summary>
internal sealed class WebhookTarget(Uri address, string secret)
{
    public Uri Address { get; } = address;
    public string Secret { get; } = secret;
    public string Fingerprint { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)));

    public static WebhookTarget? Read(IConfiguration? configuration)
    {
        if (configuration?["Webhooks:SigningKey"] is not { Length: > 0 } key
            || !Uri.TryCreate(configuration["Webhooks:Endpoint"], UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
        {
            return null;
        }

        return new(uri, key);
    }
}

/// <summary>每次尝试发送同一事件；非成功响应交给队列按退避规则重试。</summary>
internal sealed class WebhookDelivery(IHttpClientFactory clients, IConfiguration configuration) : IJobHandler<WebhookJob>
{
    public async Task HandleAsync(WebhookJob payload, JobContext context)
    {
        var target = WebhookTarget.Read(configuration);
        if (target is null || target.Fingerprint != payload.Target
            || !await WebhooksPlugin.IsEnabledAsync(context.Services, payload.Event.Name, context.CancellationToken))
        {
            return;
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(payload.Event, WebhookJson.Default.WebhookEvent);
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(target.Secret), body);
        using var request = new HttpRequestMessage(HttpMethod.Post, target.Address);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-NetPress-Signature", "sha256=" + Convert.ToHexStringLower(signature));
        using var client = clients.CreateClient(WebhooksPlugin.Key);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.CancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
