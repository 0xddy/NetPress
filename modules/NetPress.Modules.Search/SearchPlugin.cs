namespace NetPress.Modules.Search;

/// <summary>搜索。阶段 3 实现。</summary>
public sealed class SearchPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
