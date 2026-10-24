using NetPress.Kernel.Shells;

namespace NetPress.Admin.Services;

/// <summary>Shell 变更（重建站点运行时）的结果 → 闪存文案（35 G4）：成功「已生效，描述版本 43」，失败「步骤 Resolve · 插件 acme.x · 原因 …，站点未改动」。</summary>
public static class ShellChangeFlash
{
    /// <summary>文案。</summary>
    /// <param name="result">结果。</param>
    /// <returns>一句话。</returns>
    public static string Describe(ShellChangeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Kind switch
        {
            ShellChangeKind.Applied => $"已生效，描述版本 {result.Version}。",
            ShellChangeKind.Unchanged => "没有变化。",
            ShellChangeKind.BuildFailed => $"步骤 {result.Step} · 插件 {result.PluginId ?? "—"} · 原因 {result.Message}，站点未改动。",
            ShellChangeKind.Blocked => $"{result.Message}。",
            _ => result.Message ?? "没有改成。",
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
