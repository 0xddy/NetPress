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
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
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
}
