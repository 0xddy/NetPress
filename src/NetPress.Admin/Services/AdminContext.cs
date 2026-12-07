using System.Security.Claims;
using Microsoft.Extensions.Localization;
using NetPress.Shells;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>一次后台请求里的共享状态：当前用户、能力集合、站点信息、站点描述。请求作用域，各组件注入同一个实例，能力只查一次。</summary>
public sealed class AdminContext(ICurrentUser currentUser, ICapabilityChecker capabilities, ISiteInfo site, ShellDescriptor descriptor, IStringLocalizerFactory localizers)
{
    private IReadOnlySet<string>? _capabilities;
    private User? _user;
    private bool _userLoaded;

    /// <summary>使用声明所属模块读取标签，用户自定义文本缺译时原样返回。</summary>
    /// <param name="pluginId">声明所属模块。</param>
    /// <param name="key">资源键或自定义标签。</param>
    /// <returns>当前请求语言的显示文本。</returns>
    public string Localize(string pluginId, string key) => localizers.Create(pluginId, string.Empty)[key].Value;

    /// <summary>按插件所属文本域优先本地化能力说明，缺译时回退至核心翻译表。</summary>
    /// <param name="registry">能力注册表。</param>
    /// <param name="name">能力名。</param>
    /// <param name="coreTranslator">核心翻译器。</param>
    /// <returns>当前请求语言的能力说明。</returns>
    public string DescribeCapability(ICapabilityRegistry registry, string name, IStringLocalizer coreTranslator) =>
        DescribeCapability(registry, localizers, name, coreTranslator);

    /// <summary>按插件所属文本域优先本地化能力说明，缺译时回退至核心翻译表。</summary>
    /// <param name="registry">能力注册表。</param>
    /// <param name="localizers">翻译器工厂。</param>
    /// <param name="name">能力名。</param>
    /// <param name="coreTranslator">核心翻译器。</param>
    /// <returns>当前请求语言的能力说明。</returns>
    public static string DescribeCapability(ICapabilityRegistry registry, IStringLocalizerFactory localizers, string name, IStringLocalizer coreTranslator)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(localizers);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(coreTranslator);
        if (registry.Find(name) is { Description.Length: > 0, PluginId: { Length: > 0 } pluginId } cap
            && !string.Equals(pluginId, "netpress", StringComparison.Ordinal))
        {
            var localized = localizers.Create(pluginId, string.Empty)[cap.Description];
            if (!localized.ResourceNotFound)
            {
                return localized.Value;
            }
        }

        return registry.GetDescription(name, coreTranslator);
    }

    /// <summary>当前身份。</summary>
    public ClaimsPrincipal Principal => currentUser.Principal;

    /// <summary>是否已登录。</summary>
    public bool IsAuthenticated => currentUser.IsAuthenticated;

    /// <summary>用户 ID；匿名为 <see langword="null"/>。</summary>
    public long? UserId => currentUser.Id;

    /// <summary>站点信息快照。</summary>
    public SiteInfo Site => site.Current;

    /// <summary>当前站点描述（版本、主题、插件）。</summary>
    public ShellDescriptor Descriptor => descriptor;

    /// <summary>当前用户资料；匿名或系统身份为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户。</returns>
    public async ValueTask<User?> GetUserAsync(CancellationToken cancellationToken = default)
    {
        if (!_userLoaded)
        {
            _user = await currentUser.GetUserAsync(cancellationToken);
            _userLoaded = true;
        }

        return _user;
    }

    /// <summary>当前用户拥有的全部能力（请求内只查一次）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>能力集合。</returns>
    public async ValueTask<IReadOnlySet<string>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        _capabilities ??= await capabilities.CapabilitiesAsync(Principal, cancellationToken);

    /// <summary>是否拥有某个能力。</summary>
    /// <param name="capability">能力名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>有则为 <see langword="true"/>。</returns>
    public async ValueTask<bool> HasAsync(string capability, CancellationToken cancellationToken = default) =>
        (await GetCapabilitiesAsync(cancellationToken)).Contains(capability);

    /// <summary>是否拥有这些能力里的任一个；空列表视为满足。</summary>
    /// <param name="required">能力名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>满足为 <see langword="true"/>。</returns>
    public async ValueTask<bool> HasAnyAsync(IReadOnlyList<string> required, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(required);
        if (required.Count == 0)
        {
            return true;
        }

        var owned = await GetCapabilitiesAsync(cancellationToken);
        foreach (var capability in required)
        {
            if (owned.Contains(capability))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>某个能力集合是否满足「任一」要求（给已取到能力集合的调用方用）。</summary>
    /// <param name="owned">拥有的能力。</param>
    /// <param name="required">要求的能力（任一）。</param>
    /// <returns>满足为 <see langword="true"/>。</returns>
    public static bool Satisfies(IReadOnlySet<string> owned, IReadOnlyList<string> required)
    {
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(required);
        if (required.Count == 0)
        {
            return true;
        }

        foreach (var capability in required)
        {
            if (owned.Contains(capability))
            {
                return true;
            }
        }

        return false;
    }
}
