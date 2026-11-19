using NetPress.Admin;
using NetPress.Api;
using NetPress.Assets;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Liquid;
using NetPress.Media;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress;

/// <summary>
/// Shell 构建器：插件在 <see cref="Plugin.Configure"/> 里通过它注册钩子和注册表项。
/// 只在构建期可写，之后所有注册表冻结为只读结构。
/// </summary>
/// <remarks>
/// 区块、固定链接、API、后台、设置、资源、中间件等注册表
/// 随后续阶段逐个加入；插件自己开放的注册表通过 <see cref="AddRegistry{TRegistry}"/> 登记、
/// 由依赖它的插件通过 <see cref="Registry{TRegistry}"/> 取得。
/// </remarks>
public interface IShellBuilder
{
    /// <summary>当前插件的 ID、版本、目录。所有注册自动记到它名下。</summary>
    PluginContext Plugin { get; }

    /// <summary>钩子注册器。</summary>
    IHookRegistrar Hooks { get; }

    /// <summary>内容类型注册表。</summary>
    IContentTypeRegistry ContentTypes { get; }

    /// <summary>字段类型注册表。</summary>
    IFieldTypeRegistry FieldTypes { get; }

    /// <summary>内容状态注册表。</summary>
    IContentStatusRegistry ContentStatuses { get; }

    /// <summary>分类法注册表。</summary>
    ITaxonomyRegistry Taxonomies { get; }

    /// <summary>能力注册表。</summary>
    ICapabilityRegistry Capabilities { get; }

    /// <summary>可调用操作的注册表，供自动化客户端发现与执行。</summary>
    Abilities.IAbilityRegistry Abilities { get; }

    /// <summary>图片尺寸注册表。</summary>
    IImageSizeRegistry ImageSizes { get; }

    /// <summary>任务注册表。</summary>
    IJobRegistry Jobs { get; }

    /// <summary>API 注册表：<c>shell.Api.Map("v1", api =&gt; …)</c> 挂在 <c>/api/{pluginId}/v1</c> 下。</summary>
    IApiRegistry Api { get; }

    /// <summary>前台表单注册表：<c>{% form 'name' %}</c> 按名字找 action。</summary>
    IFormRegistry Forms { get; }

    /// <summary>资源注册表：<c>shell.Assets.Style / Script / Module</c> 登记样式、脚本、模块（带依赖与版本），每页按需排队。</summary>
    IAssetRegistry Assets { get; }

    /// <summary>Liquid 扩展注册表：<c>shell.Liquid.Filter / Tag</c> 登记模板过滤器与标签。</summary>
    ILiquidRegistry Liquid { get; }

    /// <summary>区块注册表：登记区块定义（<see cref="Blocks.BlockDefinition"/>），编辑器与渲染管线都按它工作。</summary>
    Blocks.IBlockRegistry Blocks { get; }

    /// <summary>图标集合与 SVG 图标注册表；编辑器和主题共用同一份只读目录。</summary>
    Icons.IIconRegistry Icons { get; }

    /// <summary>样板注册表：<c>shell.Patterns.Add(…)</c> 登记插入器「样板」页签里的样板与分类（<see cref="Blocks.BlockPattern"/>）。</summary>
    Blocks.IBlockPatternRegistry Patterns { get; }

    /// <summary>绑定数据源注册表：<c>shell.Bindings.Add(…)</c> 登记区块属性可以绑的数据源（<see cref="Blocks.BlockBindingSource"/>）。</summary>
    Blocks.IBlockBindingRegistry Bindings { get; }

    /// <summary>后台注册表：<c>shell.Admin.Menu.Add(…)</c> 加菜单项、<c>shell.Admin.Commands.Add(…)</c> 加命令面板命令。</summary>
    IAdminBuilder Admin { get; }

    /// <summary>
    /// 开放一个注册表给依赖本插件的插件（插件扩展插件）。注册表随 Shell 冻结，并以
    /// <typeparamref name="TRegistry"/> 及它实现的每个 <see cref="IRegistry"/> 子接口注册进 Shell 容器，运行期可直接注入。
    /// </summary>
    /// <typeparam name="TRegistry">注册表接口，定义在本插件的契约程序集里。</typeparam>
    /// <param name="registry">注册表实例。</param>
    /// <exception cref="InvalidOperationException">已有插件开放了同一个注册表。</exception>
    void AddRegistry<TRegistry>(TRegistry registry)
        where TRegistry : class, IRegistry;

    /// <summary>取得其他插件开放的注册表，或核心注册表。依赖排序保证开放它的插件先配置。</summary>
    /// <typeparam name="TRegistry">注册表接口，定义在被依赖插件的契约程序集里。</typeparam>
    /// <returns>注册表实例。</returns>
    /// <exception cref="KeyNotFoundException">没有任何已启用插件提供该注册表。</exception>
    TRegistry Registry<TRegistry>()
        where TRegistry : class, IRegistry;
}
