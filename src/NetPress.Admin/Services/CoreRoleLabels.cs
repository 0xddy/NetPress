using Microsoft.Extensions.Localization;
using NetPress.Localization;

namespace NetPress.Admin.Services;

/// <summary>
/// 核心角色的显示名：种子值是中文（Identity 的 RoleDirectory 建库时写进角色表），后台显示角色名时经这里按「角色」上下文翻
/// （「编辑」作角色是 Editor，作动作是 Edit），自定义角色的名字原样返回。相当于 WordPress 的 <c>translate_user_role</c>。
/// </summary>
internal static class CoreRoleLabels
{
    /// <summary>翻译一个角色名。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="label">角色表里的显示名。</param>
    /// <returns>当前语言的角色名。</returns>
    public static string Translate(IStringLocalizer translator, string label)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(label);
        return label switch
        {
            "管理员" => translator.TranslateContext("角色", "CoreRoleLabels.Administrator"), // i18n: ignore（左边是种子值，右边已是翻译调用）
            "编辑" => translator.TranslateContext("角色", "CoreRoleLabels.Editor"), // i18n: ignore
            "作者" => translator.TranslateContext("角色", "CoreRoleLabels.Author"), // i18n: ignore
            "投稿者" => translator.TranslateContext("角色", "CoreRoleLabels.Contributor"), // i18n: ignore
            "订阅者" => translator.TranslateContext("角色", "CoreRoleLabels.Subscriber"), // i18n: ignore
            _ => label,
        };
    }
}
