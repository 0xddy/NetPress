namespace NetPress.Kernel.Plugins;

/// <summary>插件加载选项，绑定配置节 <c>Plugins</c>。</summary>
public sealed class PluginOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Plugins";

    /// <summary>开发目录：插件项目的输出目录，或若干输出目录的父目录。重新编译后宿主自动重建 Shell。</summary>
    public IList<string> DevPaths { get; } = [];

    /// <summary>是否允许后台在运行期安装插件；关闭即「不可变部署模式」，只能启停预置的插件（阶段 5 生效）。</summary>
    public bool AllowRuntimeInstall { get; set; } = true;

    /// <summary>
    /// 动态加载前先把插件目录复制到影子目录再加载。开发目录必须开：Windows 上被加载的程序集文件处于锁定状态，
    /// 不复制的话 <c>dotnet watch build</c> 写不回输出目录。
    /// </summary>
    public bool ShadowCopy { get; set; } = true;

    /// <summary>影子目录；缺省为系统临时目录下的 <c>netpress/shadow</c>。宿主通常指到数据目录下。</summary>
    public string? ShadowCopyDirectory { get; set; }

    /// <summary>是否监视开发目录的变化并自动重建 Shell。</summary>
    public bool WatchDevPaths { get; set; } = true;

    /// <summary>开发目录变化后等待多久没有新变化才重建（一次编译会写多个文件）。</summary>
    public TimeSpan DevReloadDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>安装目录：插件包解包到 <c>{InstallDirectory}/{id}/{version}/</c>。宿主与命令行默认指到数据目录下的 <c>plugins</c>；空则不能安装。</summary>
    public string? InstallDirectory { get; set; }

    /// <summary>官方市场源的默认名称。</summary>
    public const string OfficialMarketplaceSourceName = "official";

    /// <summary>官方 GitHub 应用市场索引默认地址（托管于公开市场仓 <c>0xddy/NetPress-Marketplace</c>）。</summary>
    public const string DefaultOfficialMarketplaceUrl = "https://0xddy.github.io/NetPress-Marketplace/marketplace/v1/index.json";

    /// <summary>插件源（NuGet v3 源、静态市场索引或本地目录）；后台搜索、按 ID 安装、漏洞库都用它们。</summary>
    public IList<PluginSourceOptions> Sources { get; } = [];

    /// <summary>是否启用预置的官方 GitHub 应用市场源（离线或测试环境设为 <see langword="false"/> 即可彻底断网并保留本地源）。</summary>
    public bool EnableOfficialMarketplace { get; set; }

    /// <summary>预置官方 GitHub 应用市场的静态索引地址。</summary>
    public string OfficialMarketplaceUrl { get; set; } = DefaultOfficialMarketplaceUrl;

    /// <summary>可选：官方市场包体下载的 HTTPS 镜像基址（仅搬运字节，仍强制比对官方索引的 SHA-256）。</summary>
    public string? OfficialMarketplaceDownloadMirrorBaseUrl { get; set; }

    /// <summary>市场静态索引的缓存时长，默认不缓存（<see cref="TimeSpan.Zero"/>，每次按 ETag 条件刷新）；设为正值时在 TTL 内直接复用内存缓存。</summary>
    public TimeSpan SourceIndexCacheDuration { get; set; } = TimeSpan.Zero;

    /// <summary>市场源临时不可用时允许降级复用的旧索引最长宽限期，默认 24 小时；≤0 不使用过期缓存。</summary>
    public TimeSpan SourceIndexStaleGracePeriod { get; set; } = TimeSpan.FromHours(24);

    /// <summary>解析最终生效的插件源列表（显式配置的私有/本地源优先；启用官方开关且未重名时追加官方市场源）。</summary>
    /// <param name="name">只返回指定名字的源（大小写不限）；<see langword="null"/> 为全部。</param>
    /// <returns>生效源列表。</returns>
    public IReadOnlyList<PluginSourceOptions> ResolveEffectiveSources(string? name = null)
    {
        var all = Sources.Where(static s => !string.IsNullOrWhiteSpace(s.Url)).ToList();
        if (EnableOfficialMarketplace
            && !string.IsNullOrWhiteSpace(OfficialMarketplaceUrl)
            && !all.Any(static s => string.Equals(s.Name, OfficialMarketplaceSourceName, StringComparison.OrdinalIgnoreCase)))
        {
            all.Add(new PluginSourceOptions
            {
                Name = OfficialMarketplaceSourceName,
                Url = OfficialMarketplaceUrl,
                Type = PluginSourceTypes.Marketplace,
                DownloadMirrorBaseUrl = OfficialMarketplaceDownloadMirrorBaseUrl,
            });
        }

        return name is null
            ? all
            : all.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>安装时要求包有签名（NuGet 作者 / 仓库签名）；默认不要求。</summary>
    public bool RequireSignedPackages { get; set; }

    /// <summary>受信任发布者的证书 SHA-256 指纹（十六进制，可带冒号）；非空时只接受这些签名者的包。</summary>
    public IList<string> TrustedSigners { get; } = [];

    /// <summary>安装时用插件源的漏洞库检查私有依赖（默认开；没有源就跳过）。</summary>
    public bool AuditVulnerabilities { get; set; } = true;

    /// <summary>包文件大小上限，默认 50 MB。</summary>
    public long MaxPackageSize { get; set; } = 50 * 1024 * 1024;

    /// <summary>
    /// 从地址安装（插件包与主题包共用）时允许下载本机与内网地址（回环、10/8、172.16/12、192.168/16、100.64/10、链路本地、IPv6 ULA、<c>localhost</c> 等）。
    /// 缺省不允许（防 SSRF：后台填进来的地址不可信）；包放在内网文件服务器上时打开。
    /// </summary>
    public bool AllowPrivatePackageUrls { get; set; }

    /// <summary>从地址安装时整次下载（含跳转与包体）的超时，默认 2 分钟；≤0 用默认值。</summary>
    public TimeSpan PackageDownloadTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>解包时包里最多几个文件（防 zip 炸弹），默认 20000；≤0 用默认值。插件包与主题包共用。</summary>
    public int MaxPackageEntries { get; set; } = 20_000;

    /// <summary>解包后的总大小上限（防 zip 炸弹）；≤0 为 <see cref="MaxPackageSize"/> 的 10 倍。插件包与主题包共用。</summary>
    public long MaxExtractedSize { get; set; }

    /// <summary>插件在故障窗口内出错达到阈值（<c>Shell:Hooks:FaultThreshold / FaultWindow</c>）时自动停用它并重建 Shell。关掉只告警。</summary>
    public bool AutoSuspend { get; set; } = true;

    /// <summary>更新后的观察期：期内熔断就回滚到上一版本而不是停用；≤0 不观察。</summary>
    public TimeSpan UpdateObservationPeriod { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>定时检查更新的间隔；≤0 关闭定时检查（仍可手动检查）。</summary>
    public TimeSpan UpdateCheckInterval { get; set; } = TimeSpan.FromHours(24);

    /// <summary>多实例：安装的包存一份在共享存储，其他节点在启动和站点描述变化时把缺的包同步到本地（不可变部署模式下不同步）。</summary>
    public bool SyncPackages { get; set; } = true;
}

/// <summary>支持的插件源协议类型常量。</summary>
public static class PluginSourceTypes
{
    /// <summary>标准 NuGet v3 源或本地目录。</summary>
    public const string NuGet = "nuget";

    /// <summary>NetPress 静态应用市场索引协议（<c>netpress-marketplace/v1</c>）。</summary>
    public const string Marketplace = "marketplace";
}

/// <summary>一个插件源。</summary>
public sealed class PluginSourceOptions
{
    /// <summary>名字（命令行与 API 里引用它）。</summary>
    public string Name { get; set; } = "";

    /// <summary>NuGet v3 索引地址（<c>https://…/index.json</c>）、市场静态索引地址或本地目录。</summary>
    public string Url { get; set; } = "";

    /// <summary>源协议类型：<c>nuget</c>（缺省）或 <c>marketplace</c>。</summary>
    public string Type { get; set; } = PluginSourceTypes.NuGet;

    /// <summary>可选：市场源包体下载的 HTTPS 镜像基址（仅搬运包字节，下载后强制比对官方索引的 SHA-256）。</summary>
    public string? DownloadMirrorBaseUrl { get; set; }

    /// <summary>是否为静态应用市场源。</summary>
    public bool IsMarketplace => string.Equals(Type?.Trim(), PluginSourceTypes.Marketplace, StringComparison.OrdinalIgnoreCase);
}
