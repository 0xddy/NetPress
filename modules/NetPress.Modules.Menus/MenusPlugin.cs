namespace NetPress.Modules.Menus;

/// <summary>菜单。阶段 3 实现。</summary>
public sealed class MenusPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
