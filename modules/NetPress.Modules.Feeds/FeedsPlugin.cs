namespace NetPress.Modules.Feeds;

/// <summary>RSS / Atom。阶段 4 实现。</summary>
public sealed class FeedsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
