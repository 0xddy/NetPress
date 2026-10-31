namespace NetPress.Identity;

/// <summary>身份子系统的宿主级选项：数据保护密钥放哪、应用名。</summary>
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
}
