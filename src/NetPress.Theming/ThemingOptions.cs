namespace NetPress.Theming;

/// <summary>主题子系统的选项，绑定配置节 <c>Themes</c>。</summary>
public sealed class ThemingOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Themes";

    /// <summary>随部署的主题目录（只读，不能删）；缺省为内容根下的 <c>themes/</c>（找不到时向上找几级，再退到程序目录）。</summary>
    public string? Path { get; set; }

    /// <summary>
    /// 主题包的安装根（<c>Themes:InstallDirectory</c>）：上传或从源装的主题解到 <c>{InstallDirectory}/{id}/{version}_{sha8}/</c>，
    /// <c>{id}/current</c> 一行写着生效的那个目录名；同 ID 时遮住 <see cref="Path"/> 里随部署的。宿主与命令行缺省指到数据目录下的 <c>themes</c>；空则不能装主题。
    /// </summary>
    public string? InstallDirectory { get; set; }

    /// <summary>缓存模板查找与解析结果（生产默认开）；关掉后改模板文件立即生效，开发环境用。</summary>
    public bool CacheTemplates { get; set; } = true;

    /// <summary>模板执行步数上限（沙箱：防止死循环）。</summary>
    public int MaxSteps { get; set; } = 100_000;

    /// <summary>模板递归上限。</summary>
    public int MaxRecursion { get; set; } = 32;

    /// <summary>
    /// 页面响应的 <c>Content-Security-Policy</c> 头，<c>{nonce}</c> 换成本次请求的随机数（内联的令牌样式、import map、内联片段都带它，模板里是 <c>{{ csp_nonce }}</c>）。
    /// 默认空：不发头。例：<c>default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; img-src * data:; object-src 'none'; base-uri 'self'</c>。
    /// </summary>
    public string? ContentSecurityPolicy { get; set; }

    /// <summary>直接给出主题程序集的入口类型（主题 ID → <c>Theme</c> 的子类），不读 <c>theme.json</c> 的 <c>assembly</c>：内置主题与测试用。</summary>
    public IDictionary<string, Type> AssemblyTypes { get; } = new Dictionary<string, Type>(StringComparer.Ordinal);

    /// <summary>主题预览 cookie 的有效期，默认 1 小时。</summary>
    public TimeSpan PreviewLifetime { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>站点 URL 的部署选项，绑定配置节 <c>NetPress:Site</c>（20「单站点与多域名」）；配置存在时覆盖并锁定后台开关。</summary>
public sealed class SiteOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "NetPress:Site";

    /// <summary>
    /// 模板里的 <c>site.url</c> 与公开输出地址是否随请求的协议与主机名（不校验）。默认开启；
    /// 后台常规设置可切换，在部署配置中显式指定时强制锁定。打开时反向代理必须限制域名。
    /// </summary>
    public bool UrlFromRequest { get; set; } = true;
}
