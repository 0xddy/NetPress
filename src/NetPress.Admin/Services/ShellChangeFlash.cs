using NetPress.Kernel.Shells;
using NetPress.Localization;

namespace NetPress.Admin.Services;

/// <summary>Shell 变更（重建站点运行时）的结果 → 闪存文案（35 G4）：成功「已生效，描述版本 43」，失败「步骤 Resolve · 插件 acme.x · 原因 …，站点未改动」。</summary>
public static class ShellChangeFlash
{
    /// <summary>文案。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="result">结果。</param>
    /// <returns>一句话。</returns>
    public static string Describe(ITranslator translator, ShellChangeResult result)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(result);
        return result.Kind switch
        {
            ShellChangeKind.Applied => translator["已生效，描述版本 {0}。", result.Version],
            ShellChangeKind.Unchanged => translator["没有变化。"],
            ShellChangeKind.BuildFailed => translator["步骤 {0} · 插件 {1} · 原因 {2}，站点未改动。", result.Step, result.PluginId ?? "—", result.Message],
            ShellChangeKind.Blocked => translator["{0}。", result.Message],
            _ => result.Message ?? translator["没有改成。"],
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
