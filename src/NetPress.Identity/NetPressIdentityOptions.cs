using Microsoft.Extensions.Configuration;

namespace NetPress.Identity;

/// <summary>身份子系统的宿主级选项：数据保护密钥放哪、应用名与 OAuth 令牌生命周期。</summary>
public sealed class NetPressIdentityOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Identity";

    /// <summary>数据保护密钥目录（cookie 票据、令牌都靠它）；<see langword="null"/> 时用临时密钥（重启即失效，只适合测试）。</summary>
    public string? KeysDirectory { get; set; }

    /// <summary>数据保护的应用名：同一站点的多个实例必须相同。</summary>
    public string ApplicationName { get; set; } = "NetPress";

    /// <summary>登录 cookie 名。</summary>
    public string CookieName { get; set; } = "np_auth";

    /// <summary>登录有效期。</summary>
    public TimeSpan SessionLength { get; set; } = TimeSpan.FromDays(14);

    /// <summary>仅供本地开发允许 OAuth 使用 HTTP；部署时保持关闭并使用 HTTPS。</summary>
    public bool AllowInsecureOAuth { get; set; }

    /// <summary>OAuth 访问令牌有效期，默认 15 分钟。</summary>
    public TimeSpan OAuthAccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>OAuth 刷新令牌滑动不活跃有效期，默认 30 天。</summary>
    public TimeSpan OAuthRefreshTokenLifetime { get; set; } = TimeSpan.FromDays(30);

    /// <summary>
    /// 单次 OAuth 离线授权的绝对最长有效期，默认 180 天；
    /// 设为 <see langword="null"/> 或不超过 <see cref="TimeSpan.Zero"/> 时仅按滑动不活跃期限控制。
    /// </summary>
    public TimeSpan? OAuthRefreshAbsoluteLifetime { get; set; } = TimeSpan.FromDays(180);

    /// <summary>
    /// 进程内身份快照缓存秒数；默认 <c>0</c> 表示每次请求直接查主库（零撤权窗口）。
    /// 高并发登录社区站点若接受短时间跨节点撤权窗口，可显式配置正整数秒数（本节点改密、锁定、删人或改角色仍立即驱逐）。
    /// </summary>
    public int AuthCacheSeconds { get; set; }

    /// <summary>从 <c>Identity</c> 配置节绑定 OAuth 令牌生命周期项；未显式配置时保留安全默认值。</summary>
    /// <param name="configuration">宿主配置。</param>
    public void BindOAuthLifetimes(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetValue<TimeSpan?>($"{SectionName}:{nameof(OAuthAccessTokenLifetime)}") is { } accessLifetime)
        {
            OAuthAccessTokenLifetime = accessLifetime;
        }

        if (configuration.GetValue<TimeSpan?>($"{SectionName}:{nameof(OAuthRefreshTokenLifetime)}") is { } refreshLifetime)
        {
            OAuthRefreshTokenLifetime = refreshLifetime;
        }

        var section = configuration.GetSection(SectionName);
        if (section.GetChildren().Any(static child => string.Equals(child.Key, nameof(OAuthRefreshAbsoluteLifetime), StringComparison.OrdinalIgnoreCase)))
        {
            var absoluteSection = section.GetSection(nameof(OAuthRefreshAbsoluteLifetime));
            OAuthRefreshAbsoluteLifetime = string.IsNullOrWhiteSpace(absoluteSection.Value)
                ? null
                : absoluteSection.Get<TimeSpan?>();
        }
    }
}
