using NetPress.Hooks;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>安装向导测试用：站点一激活就触发一个回调（模拟请求在安装中途被取消）；按开关否决建用户（模拟管理员建不成）。</summary>
public sealed class SetupProbePlugin : Plugin
{
    /// <summary>新 Shell 激活时调用。</summary>
    public static Action? OnActivated { get; set; }

    /// <summary>不为空时否决所有用户保存，值即原因。</summary>
    public static string? VetoUsers { get; set; }

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.On(ShellHooks.Activated, static (ShellLifecycleArgs _, HookContext _) =>
        {
            OnActivated?.Invoke();
            return ValueTask.CompletedTask;
        }, id: "setup-probe-activated");
        shell.Hooks.On(UserHooks.Saving, static (UserSaving e, HookContext _) =>
        {
            if (VetoUsers is { } reason)
            {
                e.Veto(reason);
            }

            return ValueTask.CompletedTask;
        }, id: "setup-probe-veto");
    }
}
