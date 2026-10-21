namespace NetPress.Modules.Sitemaps;

/// <summary>站点地图。阶段 4 实现。</summary>
public sealed class SitemapsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
