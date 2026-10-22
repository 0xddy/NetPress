namespace NetPress.Modules.Menus;

/// <summary>
/// 菜单模块：菜单与菜单项的存储在核心内容子系统里（表由核心迁移管理，见 17），位置由主题的 <c>theme.json</c> 声明，模板用 <c>{% menu 'primary' %}</c> 或 <c>menus.primary</c>；
/// 本模块是启停开关与扩展点的落脚处（后台菜单编辑页、菜单项字段随后加入）。
/// </summary>
public sealed class MenusPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
