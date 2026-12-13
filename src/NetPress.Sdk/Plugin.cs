using Microsoft.Extensions.DependencyInjection;
using NuGet.Versioning;

namespace NetPress;

/// <summary>
/// 插件入口。每个插件程序集有且只有一个非抽象子类，由 SDK 自带的源生成器登记为程序集级
/// <see cref="Plugins.PluginEntryAttribute"/>，内核加载时直接读取，不做反射扫描。
/// </summary>
/// <remarks>
/// 内置模块与第三方插件使用完全相同的入口。<see cref="ConfigureServices"/> 与 <see cref="Configure"/>
/// 只在 Shell 构建期各调用一次；生命周期回调在插件启用、升级、停用、卸载时调用。
/// </remarks>
public abstract class Plugin
{
    /// <summary>注册服务；可以替换核心服务（比如换掉文件存储）。</summary>
    /// <param name="services">本 Shell 的服务集合。</param>
    /// <param name="context">当前插件的 ID、版本与目录。</param>
    public virtual void ConfigureServices(IServiceCollection services, PluginContext context)
    {
    }

    /// <summary>注册钩子和注册表项。此后进入内容模型扩展阶段。</summary>
    /// <param name="shell">Shell 构建器，所有注册自动记到当前插件名下。</param>
    public virtual void Configure(IShellBuilder shell)
    {
    }

    /// <summary>
    /// 在全部插件完成 <see cref="Configure"/> 后、注册表冻结前，基于最终内容模型为既有内容类型与分类法追加字段或配置后台列表。
    /// 此阶段内容类型、分类法及其挂接关系已锁定，不能新增或替换模型结构。
    /// </summary>
    /// <param name="model">内容模型扩展构建器，所有登记自动记到当前插件名下。</param>
    public virtual void ExtendContentModel(IContentModelExtensionBuilder model)
    {
    }

    /// <summary>插件启用后调用；首次启用时 <see cref="PluginLifecycleContext.IsFirstActivation"/> 为 <see langword="true"/>。</summary>
    /// <param name="context">生命周期上下文。</param>
    public virtual Task OnActivatedAsync(PluginLifecycleContext context) => Task.CompletedTask;

    /// <summary>插件从 <paramref name="from"/> 升级到 <paramref name="to"/> 后调用。</summary>
    /// <param name="context">生命周期上下文。</param>
    /// <param name="from">升级前的版本。</param>
    /// <param name="to">升级后的版本。</param>
    public virtual Task OnUpgradedAsync(PluginLifecycleContext context, SemanticVersion from, SemanticVersion to) => Task.CompletedTask;

    /// <summary>插件停用前调用。</summary>
    /// <param name="context">生命周期上下文。</param>
    public virtual Task OnDeactivatingAsync(PluginLifecycleContext context) => Task.CompletedTask;

    /// <summary>插件卸载前调用。</summary>
    /// <param name="context">生命周期上下文。</param>
    /// <param name="deleteData">管理员是否选择一并删除插件数据。</param>
    public virtual Task OnUninstallingAsync(PluginLifecycleContext context, bool deleteData) => Task.CompletedTask;
}
