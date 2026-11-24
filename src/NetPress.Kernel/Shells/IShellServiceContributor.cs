using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>构建 Shell 时可见的信息，交给核心服务贡献者与管线组装委托。</summary>
/// <param name="Descriptor">本 Shell 的站点描述（插件已按依赖排序、版本为实际加载的版本）。</param>
/// <param name="Plugins">按加载顺序排列的插件身份。</param>
/// <param name="HostServices">宿主容器，用于以工厂形式转发宿主单例。</param>
public sealed record ShellBuildContext(ShellDescriptor Descriptor, IReadOnlyList<PluginContext> Plugins, IServiceProvider HostServices)
{
    /// <summary>本次是否在构建启动失败后的安全模式 Shell。</summary>
    public bool IsSafeMode { get; init; }

    /// <summary>本次是否为主题预览 Shell（不运行数据库迁移或写操作副作用）。</summary>
    public bool IsPreview { get; init; }

    /// <summary>与 <see cref="Plugins"/> 同序的插件主程序集：后台用它找插件里的 Razor 页面（<c>@page "/admin/…"</c>）。</summary>
    public IReadOnlyList<System.Reflection.Assembly> PluginAssemblies { get; init; } = [];
}

/// <summary>
/// 往每个 Shell 的容器里注册核心服务的贡献者（内容、路由、主题……各子系统各一个，注册在宿主容器里）。
/// 在插件的 <see cref="Plugin.ConfigureServices"/> 之前调用，所以插件可以替换这里注册的服务。
/// </summary>
public interface IShellServiceContributor
{
    /// <summary>注册核心服务。</summary>
    /// <param name="services">本 Shell 的服务集合。</param>
    /// <param name="context">构建信息。</param>
    void ConfigureServices(IServiceCollection services, ShellBuildContext context);
}

/// <summary>以委托实现的贡献者。</summary>
/// <param name="configure">注册委托。</param>
public sealed class DelegateShellServiceContributor(Action<IServiceCollection, ShellBuildContext> configure) : IShellServiceContributor
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, ShellBuildContext context) => configure(services, context);
}

/// <summary>
/// 往每个 Shell 的请求管线里加中间件或端点的贡献者（认证、授权、防伪、输出缓存、插件中间件、端点、兜底的前端控制器），
/// 按 <see cref="Order"/> 从小到大依次调用；<see cref="ShellOptions.ConfigurePipeline"/> 在它们之后。
/// </summary>
public interface IShellPipelineContributor
{
    /// <summary>顺序，越小越靠前。前端控制器是兜底，用 <see cref="int.MaxValue"/>。</summary>
    int Order { get; }

    /// <summary>组装。</summary>
    /// <param name="app">本 Shell 的管线。</param>
    /// <param name="context">构建信息。</param>
    void Configure(IApplicationBuilder app, ShellBuildContext context);
}

/// <summary>
/// 往每个 Shell 的端点表里加端点的贡献者（后台页面、宿主扩展的端点）。Shell 里只有一套端点路由（API 子系统的管线：
/// 路由 → 授权 → 防伪 → 端点，Order 0），所有端点都要在同一个 <c>UseEndpoints</c> 里映射才能共用授权与防伪，
/// 所以由它在映射核心端点之后按 <see cref="Order"/> 依次调用这些贡献者。
/// </summary>
public interface IShellEndpointContributor
{
    /// <summary>顺序，越小越靠前。</summary>
    int Order { get; }

    /// <summary>映射端点。</summary>
    /// <param name="endpoints">本 Shell 的端点表。</param>
    /// <param name="context">构建信息。</param>
    void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, ShellBuildContext context);
}

/// <summary>
/// 在全部插件 <c>Configure</c> 之后、冻结之前参与配置的贡献者（构建的第 7 步「主题配置」）：主题子系统用它执行主题程序集的 <c>Theme.Configure</c>（父先子后）。
/// 抛出的异常让 Shell 构建失败（<see cref="ShellBuildStep.Theme"/>）。
/// </summary>
public interface IShellThemeContributor
{
    /// <summary>配置主题。</summary>
    /// <param name="context">构建信息。</param>
    /// <param name="hooks">钩子表构建器（<c>ForPlugin</c> 取某个主题视角的注册器）。</param>
    /// <param name="registries">注册表集合（还没冻结）。</param>
    void ConfigureTheme(ShellBuildContext context, NetPress.Kernel.Hooks.HookTableBuilder hooks, RegistrySet registries);
}
