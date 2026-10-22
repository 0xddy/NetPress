using Microsoft.AspNetCore.Http;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Hooks;
using NetPress.Liquid;
using NuGet.Versioning;

namespace NetPress.Themes;

/// <summary>正在配置的主题的身份。</summary>
/// <param name="Id">主题 ID。</param>
/// <param name="Version">版本。</param>
/// <param name="Directory">主题目录。</param>
/// <param name="ParentId">父主题 ID；没有为 <see langword="null"/>。</param>
public sealed record ThemeContext(string Id, SemanticVersion Version, string Directory, string? ParentId);

/// <summary>样板目录注册表：主题程序集把约定目录之外的样板目录也加进查找。</summary>
public interface IPatternRegistry : IRegistry
{
    /// <summary>额外的样板目录（绝对路径），按登记顺序，先于主题的 <c>patterns/</c> 查找。</summary>
    IReadOnlyList<string> Directories { get; }

    /// <summary>加一个目录（相对主题目录）。</summary>
    /// <param name="relativePath">相对路径，如 <c>patterns/extra</c>。</param>
    void AddDirectory(string relativePath);
}

/// <summary>
/// 主题程序集在 <see cref="Theme.Configure"/> 里拿到的构建器，相当于 <c>functions.php</c> 能做的事，但只有呈现相关的入口：
/// 没有内容类型、分类法、API、数据库、任务——主题做不到注册内容类型，换主题不丢内容。需要功能就写插件。
/// </summary>
public interface IThemeBuilder
{
    /// <summary>当前主题。</summary>
    ThemeContext Theme { get; }

    /// <summary>Liquid 过滤器与标签。</summary>
    ILiquidRegistry Liquid { get; }

    /// <summary>区块样式（<c>theme.Blocks.AddStyle("core/button", "outline", "描边")</c>）。</summary>
    IBlockStyleRegistry Blocks { get; }

    /// <summary>样板目录。</summary>
    IPatternRegistry Patterns { get; }

    /// <summary>资源：来源写 <c>assets/x.css</c>（主题目录下的文件，地址带主题版本段）、站内路径或外链。主题的 <c>assets/main.css</c> / <c>main.js</c> 已自动登记成句柄 <c>{id}</c> / <c>{id}-script</c>，可以重新登记覆盖。</summary>
    IAssetRegistry Assets { get; }

    /// <summary>钩子：只能挂呈现类钩子（<c>render.*</c>、<c>assets.*</c>）；子主题可以 <see cref="IHookRegistrar.Remove"/> 父主题的处理器（完整 ID 是 <c>{父主题 ID}.{id}</c>）。</summary>
    IHookRegistrar Hooks { get; }
}

/// <summary>
/// 主题程序集的入口：主题目录里 <c>theme.json</c> 的 <c>assembly</c> 指向的程序集中，唯一一个非抽象子类。
/// 父主题先于子主题执行 <see cref="Configure"/>；主题切换会重建 Shell。
/// </summary>
public abstract class Theme
{
    /// <summary>配置：登记过滤器、标签、区块样式、样板目录、资源、呈现钩子。</summary>
    /// <param name="theme">构建器。</param>
    public virtual void Configure(IThemeBuilder theme)
    {
    }
}

/// <summary>
/// 主题预览：给有 <c>site:themes</c> 能力的管理员签发签名 cookie，该管理员的前台请求由一个只服务预览的临时 Shell（站点描述换成候选主题）渲染；
/// 站点本身不变，其他访客看不到。临时 Shell 在当前 Shell 重建时一并丢弃。
/// </summary>
public interface IThemePreview
{
    /// <summary>开始预览：校验主题存在并能构建（临时 Shell 立刻构建），然后写 cookie。</summary>
    /// <param name="http">当前请求（必须是登录用户）。</param>
    /// <param name="themeId">候选主题。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>cookie 过期时间。</returns>
    /// <exception cref="KeyNotFoundException">主题不存在。</exception>
    /// <exception cref="InvalidOperationException">主题构建失败（消息里有原因），或当前不是登录用户。</exception>
    Task<DateTimeOffset> StartAsync(HttpContext http, string themeId, CancellationToken cancellationToken = default);

    /// <summary>结束预览：删 cookie。</summary>
    /// <param name="http">当前请求。</param>
    void Stop(HttpContext http);

    /// <summary>本次请求正在预览的主题：cookie 有效、未过期、是签发给当前用户的、该用户仍有能力、主题仍存在；否则 <see langword="null"/>。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主题 ID 或 <see langword="null"/>。</returns>
    ValueTask<string?> ResolveAsync(HttpContext http, CancellationToken cancellationToken = default);
}
