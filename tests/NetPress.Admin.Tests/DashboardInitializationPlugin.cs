using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;

namespace NetPress.Admin.Tests;

/// <summary>让布局的菜单初始化真正挂起，检测仪表盘是否提前查询共享请求数据。</summary>
public sealed class DashboardInitializationPlugin : Plugin
{
    private readonly DashboardInitializationProbe _probe = new();

    public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton(_probe);

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.FilterAsync(AdminHooks.Menu, async (entries, _, _) =>
        {
            _probe.MenuCompleted = false;
            // SSR 的同步上下文会先处理父布局的首次渲染，再继续菜单初始化；不依赖计时等待。
            _probe.MenuYielded = SynchronizationContext.Current is not null;
            await Task.Yield();
            _probe.MenuCompleted = true;
            return entries;
        }, id: "dashboard-initialization-menu");
        shell.Hooks.Filter(ContentQueryHooks.Expression, (rows, _) =>
        {
            _probe.ContentQueried = true;
            _probe.ContentQueriedBeforeMenuCompleted |= !_probe.MenuCompleted;
            return rows;
        }, id: "dashboard-initialization-query");
    }
}

/// <summary>一个测试站点内菜单与正文的初始化顺序记录。</summary>
public sealed class DashboardInitializationProbe
{
    public bool MenuYielded { get; set; }

    public bool MenuCompleted { get; set; }

    public bool ContentQueried { get; set; }

    public bool ContentQueriedBeforeMenuCompleted { get; set; }
}
