using NetPress.Hooks;

namespace NetPress;

/// <summary>
/// Shell 构建器：插件在 <see cref="Plugin.Configure"/> 里通过它注册钩子和注册表项。
/// 只在构建期可写，之后所有注册表冻结为只读结构。
/// </summary>
/// <remarks>
/// 内容类型、分类法、字段类型、区块、固定链接、API、后台、设置、能力、任务、资源、中间件等注册表
/// 随后续阶段逐个加入；插件自己开放的注册表通过 <see cref="Registry{TRegistry}"/> 取得。
/// </remarks>
public interface IShellBuilder
{
    /// <summary>当前插件的 ID、版本、目录。所有注册自动记到它名下。</summary>
    PluginContext Plugin { get; }

    /// <summary>钩子注册器。</summary>
    IHookRegistrar Hooks { get; }

    /// <summary>取得其他插件开放的注册表（插件扩展插件）。</summary>
    /// <typeparam name="TRegistry">注册表接口，定义在被依赖插件的契约程序集里。</typeparam>
    /// <returns>注册表实例。</returns>
    /// <exception cref="KeyNotFoundException">没有任何已启用插件提供该注册表。</exception>
    TRegistry Registry<TRegistry>()
        where TRegistry : class, IRegistry;
}
