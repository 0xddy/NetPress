using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Localization;
using NetPress.Settings;

namespace NetPress.Modules.Webhooks;

/// <summary>站点管理员选择要投递的事件。接收地址与 HMAC 密钥由部署方提供。</summary>
public sealed class WebhooksPlugin : Plugin
{
    internal const string Key = "netpress.webhooks";
    internal const string JobType = "webhook.deliver";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddHttpClient(Key, client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                MaxResponseHeadersLength = 16,
                MaxResponseDrainSize = 0,
                ConnectCallback = ConnectAsync,
            });
        services.AddScoped<IContentCommitParticipant, ContentWebhookParticipant>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Admin.Settings.Add(Key, page => page.Title(I18n.Mark("Webhooks.Title"))
            .Description(I18n.Mark("Webhooks.Description")).Fields(fields => fields
                .Boolean("published", I18n.Mark("Webhooks.Published"))
                .Boolean("deleted", I18n.Mark("Webhooks.Deleted"))
                .Boolean("comment", I18n.Mark("Webhooks.Comment"))));
        shell.Jobs.Add<WebhookDelivery, WebhookJob>(JobType);
        shell.Hooks.On(CommentHooks.Saved, static (e, ctx) => e.IsNew
            ? EnqueueAsync(ctx.Services, "comment.created", e.Comment.Id, "comment", ctx.CancellationToken, e.Comment.ContentId)
            : ValueTask.CompletedTask);
    }

    private static async ValueTask EnqueueAsync(IServiceProvider services, string name, long id, string type, CancellationToken cancellationToken, long? contentId = null)
    {
        var target = WebhookTarget.Read(services.GetService<Microsoft.Extensions.Configuration.IConfiguration>());
        if (target is null || !await IsEnabledAsync(services, name, cancellationToken))
        {
            return;
        }

        var payload = new WebhookJob
        {
            Target = target.Fingerprint,
            Event = new WebhookEvent
            {
                DeliveryId = Guid.NewGuid(),
                Name = name,
                ObjectId = id,
                ObjectType = type,
                ContentId = contentId,
                OccurredAt = services.GetRequiredService<TimeProvider>().GetUtcNow(),
            },
        };
        await services.GetRequiredService<IJobQueue>().EnqueueAsync(JobType, payload, cancellationToken: cancellationToken);
    }

    internal static async Task<bool> IsEnabledAsync(IServiceProvider services, string name, CancellationToken cancellationToken)
    {
        var settings = await services.GetRequiredService<ISettingStore>().GetAsync(Key, WebhookJson.Default.WebhookSettings, cancellationToken);
        return name switch
        {
            "content.published" => settings?.Published == true,
            "content.deleted" => settings?.Deleted == true,
            "comment.created" => settings?.Comment == true,
            _ => false,
        };
    }

    /// <summary>内容发布和删除的待投递任务随内容事务一起提交。</summary>
    private sealed class ContentWebhookParticipant(IServiceProvider services) : IContentCommitParticipant
    {
        public ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken) =>
            change.Content.IsPublished && change.Before?.IsPublished != true
                ? EnqueueAsync(services, "content.published", change.Content.Id, change.Content.Type, cancellationToken)
                : ValueTask.CompletedTask;

        public ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken) =>
            EnqueueAsync(services, "content.deleted", content.Id, content.Type, cancellationToken);
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var allowLoopback = context.InitialRequestMessage?.RequestUri?.IsLoopback == true;
        var host = context.DnsEndPoint.Host;
        global::System.Net.IPAddress[] addresses;
        if (global::System.Net.IPAddress.TryParse(host, out var parsed))
        {
            addresses = [parsed];
        }
        else
        {
            addresses = await global::System.Net.Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        }

        var allowed = addresses.Where(ip => IsAllowedAddress(ip, allowLoopback)).ToArray();
        if (allowed.Length == 0)
        {
            throw new HttpRequestException($"Webhook 目标地址「{host}」被网络隔离策略拒绝"); // i18n: ignore — 开发者诊断。
        }

        Exception? lastError = null;
        foreach (var address in allowed)
        {
            var socket = new global::System.Net.Sockets.Socket(address.AddressFamily, global::System.Net.Sockets.SocketType.Stream, global::System.Net.Sockets.ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                return new global::System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                socket.Dispose();
                lastError = exception;
            }
        }

        throw lastError ?? new HttpRequestException($"无法连接到 Webhook 目标「{host}」"); // i18n: ignore — 开发者诊断。
    }

    private static bool IsAllowedAddress(global::System.Net.IPAddress address, bool allowLoopback)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (global::System.Net.IPAddress.IsLoopback(address))
        {
            return allowLoopback;
        }

        if (allowLoopback)
        {
            return false;
        }

        if (address.AddressFamily == global::System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] switch
            {
                0 or 10 or 127 => false,
                >= 224 => false,
                100 when bytes[1] is >= 64 and <= 127 => false,
                169 when bytes[1] == 254 => false,
                172 when bytes[1] is >= 16 and <= 31 => false,
                192 when bytes[1] == 168 => false,
                192 when bytes[1] == 0 && (bytes[2] == 0 || bytes[2] == 2) => false,
                198 when bytes[1] is 18 or 19 => false,
                198 when bytes[1] == 51 && bytes[2] == 100 => false,
                203 when bytes[1] == 0 && bytes[2] == 113 => false,
                _ => true,
            };
        }

        if (address.AddressFamily == global::System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (address.Equals(global::System.Net.IPAddress.IPv6None)
                || address.Equals(global::System.Net.IPAddress.IPv6Any)
                || address.IsIPv6LinkLocal
                || address.IsIPv6Multicast
                || address.IsIPv6SiteLocal
                || address.IsIPv6Teredo
                || address.IsIPv6UniqueLocal)
            {
                return false;
            }

            var bytes = address.GetAddressBytes();
            // Reject NAT64 (64:ff9b::/96, 64:ff9b:1::/48) and documentation (2001:db8::/32).
            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b)
            {
                return false;
            }

            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8)
            {
                return false;
            }

            return true;
        }

        return false;
    }
}
