namespace NetPress.Modules.Seo;

/// <summary>SEO。阶段 4 实现。</summary>
public sealed class SeoPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
