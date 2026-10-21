namespace NetPress.Modules.Webhooks;

/// <summary>Webhook。阶段 8 实现。</summary>
public sealed class WebhooksPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
