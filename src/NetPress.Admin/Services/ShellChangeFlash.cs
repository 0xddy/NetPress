using Microsoft.Extensions.Localization;
using NetPress.Kernel.Shells;

namespace NetPress.Admin.Services;

/// <summary>Shell 变更（重建站点运行时）的结果 → 闪存文案（35 G4）：成功「已生效，描述版本 43」，失败「步骤 Resolve · 插件 acme.x · 原因 …，站点未改动」。</summary>
public static class ShellChangeFlash
{
    /// <summary>文案。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="result">结果。</param>
    /// <returns>一句话。</returns>
    public static string Describe(IStringLocalizer translator, ShellChangeResult result)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(result);
        return result.Kind switch
        {
            ShellChangeKind.Applied => translator["ShellChangeFlash.AppliedDescriptorVersion", result.Version].Value,
            ShellChangeKind.Unchanged => translator["PluginAction.NoChanges"].Value,
            ShellChangeKind.BuildFailed => translator["ShellChangeFlash.StepPluginReasonTheSiteWasNotChanged", (result.Step) ?? string.Empty, result.PluginId ?? "—", (result.Message) ?? string.Empty].Value,
            ShellChangeKind.Blocked => translator["MediaAction.Label", (result.Message) ?? string.Empty].Value,
            _ => result.Message ?? translator["ThemeAction.TheChangeWasNotApplied"].Value,
        };
    }

    /// <summary>色调：生效 success，没变化 info，其余 error。</summary>
    /// <param name="result">结果。</param>
    /// <returns>色调。</returns>
    public static string Tone(ShellChangeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Kind switch
        {
            ShellChangeKind.Applied => "success",
            ShellChangeKind.Unchanged => "info",
            _ => "error",
        };
    }
}
