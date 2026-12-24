using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Hooks;
using NetPress.Identity;
using NetPress.Jobs;
using NetPress.Kernel;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Mail;
using NetPress.Media;
using NetPress.Menus;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Theming;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Testing;

/// <summary>完整站点的选项：SQLite 库、主题、上传目录、后台任务。全部缺省时是一个临时目录里的空站点，释放时删除。</summary>
public sealed class TestSiteOptions
{
    /// <summary>数据与主题子系统配置；空时保持默认注册行为。</summary>
    public IConfiguration? Configuration { get; set; }

    /// <summary>SQLite 库文件；空则每个站点一个临时文件（释放时删除）。</summary>
    public string? DatabasePath { get; set; }

    /// <summary>使用调用方提供的测试数据库。调用方负责创建和释放该数据库；缺省使用独立 SQLite 文件。</summary>
    public (IDatabaseProvider Provider, string ConnectionString)? Database { get; set; }

    /// <summary>主题目录（<c>themes/</c>）；空则不加载主题，页面全部由核心兜底模板渲染。</summary>
    public string? ThemesPath { get; set; }

    /// <summary>启用的主题 ID；空则没有主题。给了 <see cref="ThemesPath"/> 一般写 <c>twentytwentyfive</c>。</summary>
    public string? Theme { get; set; }

    /// <summary>上传目录；空则临时目录（释放时删除）。</summary>
    public string? UploadsDirectory { get; set; }

    /// <summary>是否跑后台任务循环（默认不跑，测试里用 <c>IJobRunner</c> 手动执行）。</summary>
    public bool RunJobsWorker { get; set; }

    /// <summary>
    /// 是否算「已安装」：默认写一行站点设置（名字与地址就是 <c>SiteSnapshot.Default</c> 的那几个值），
    /// 于是 <c>GET /api/v1/settings/site</c> 的 <c>isInstalled</c> 为真、后台照常打开。
    /// 设成 <see langword="false"/> 起一个没装过的站点（没有站点行）：前台与后台都跳安装向导 <c>/setup</c>，测向导用。
    /// </summary>
    public bool Install { get; set; } = true;
}

/// <summary>完整站点：数据层（SQLite）、内容、路由、主题、区块、用户、媒体、任务、API 全部就位，插件作者一行起站。</summary>
public sealed partial class ShellFixture
{
    /// <summary>
    /// 起一个完整站点（相当于宿主的全部子系统 + 一个 SQLite 临时库，迁移已执行）：给出的插件全部可用并全部启用。
    /// 之后用 <see cref="TestSite.Content"/>、<see cref="TestSite.SendAsync(string, System.Threading.CancellationToken)"/> 等断言行为。
    /// </summary>
    /// <param name="options">站点选项。</param>
    /// <param name="plugins">插件入口类。</param>
    /// <param name="configure">调整内核：Shell 选项、管线、核心服务。</param>
    /// <param name="hostServices">往宿主容器里加服务（在子系统之后调用，可以替换服务）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>站点。</returns>
    public async Task<TestSite> CreateSiteAsync(
        TestSiteOptions options,
        IReadOnlyList<TypePluginSource.Entry>? plugins = null,
        Action<KernelBuilder>? configure = null,
        Action<IServiceCollection>? hostServices = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var temporary = options.DatabasePath is null || options.UploadsDirectory is null ? Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N")) : null;
        var databasePath = options.DatabasePath ?? Path.Combine(temporary!, "site.db");
        var uploads = options.UploadsDirectory ?? Path.Combine(temporary!, "uploads");
        // 投递目录每个站点一个（共用数据库目录的站点之间也不串），用完删掉
        var mail = Path.Combine(temporary ?? Path.Combine(Path.GetTempPath(), "netpress-tests"), "mail-" + Guid.NewGuid().ToString("N"));
        // 主题包的安装根同样每个站点一个临时目录（装主题不会写进仓库的 themes/），用完删掉
        var themeInstalls = Path.Combine(temporary ?? Path.Combine(Path.GetTempPath(), "netpress-tests"), "themes-" + Guid.NewGuid().ToString("N"));
        // 站点自己的翻译表目录（{域}-{语言}.po）同样每个站点一个，测试往里放文件就能盖过程序集自带的译文
        var languages = Path.Combine(temporary ?? Path.Combine(Path.GetTempPath(), "netpress-tests"), "languages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var (provider, connectionString) = options.Database ?? (new SqliteDatabaseProvider(), $"Data Source={databasePath}");

        // 先建库：插件的 OnActivatedAsync（授予能力）在 Shell 启动时就要用到表
        await using (var data = new ServiceCollection().AddNetPressData(provider, connectionString, options.Configuration).BuildServiceProvider())
        {
            await using (var migrating = data.CreateAsyncScope())
            {
                await provider.MigrateAsync(migrating.ServiceProvider.GetRequiredService<NetPressDbContext>(), cancellationToken);
            }

            // 站点行：有它才算装好了（安装向导只在没有它的时候出现）
            var sites = data.GetRequiredService<SiteStore>();
            if (options.Install && await sites.LoadAsync(cancellationToken) is null)
            {
                var defaults = SiteSnapshot.Default;
                await sites.SaveAsync(defaults.Name, defaults.PrimaryUrl, defaults.Locale, defaults.TimeZone, cancellationToken: cancellationToken);
            }
        }

        var site = await CreateSiteAsync(
            plugins,
            configure: kernel =>
            {
                kernel.ConfigureShell(o => o.DefaultTheme = options.Theme);
                configure?.Invoke(kernel);
            },
            hostServices: services =>
            {
                if (options.Configuration is not null)
                {
                    services.TryAddSingleton(options.Configuration);
                }

                services
                    .AddNetPressData(provider, connectionString, options.Configuration)
                    .AddNetPressContent()
                    .AddNetPressRouting()
                    .AddNetPressTheming(options.Configuration)
                    .AddNetPressBlocks()
                    .AddNetPressIdentity(identity =>
                    {
                        if (options.Configuration is not null)
                        {
                            if (options.Configuration["Identity:KeysDirectory"] is { Length: > 0 } keysDirectory)
                            {
                                identity.KeysDirectory = keysDirectory;
                            }

                            identity.AllowInsecureOAuth = options.Configuration.GetValue<bool>("Identity:AllowInsecureOAuth");
                            identity.AuthCacheSeconds = options.Configuration.GetValue<int>("Identity:AuthCacheSeconds");
                            identity.BindOAuthLifetimes(options.Configuration);
                        }
                    })
                    .AddNetPressJobs(jobs => jobs.Worker = options.RunJobsWorker)
                    // 媒体要在任务之后：派生尺寸的任务 media.regenerate 登记进任务注册表
                    .AddNetPressMedia(media => media.UploadsDirectory = uploads)
                    .AddNetPressMail(m => m.PickupDirectory = mail)
                    // 测试里的附件下载允许指向本机（E2E 的宿主就在 127.0.0.1）
                    .AddNetPressTransfer(t => t.AllowPrivateAddresses = true)
                    .AddNetPressLocalization(l => l.LanguagesDirectory = languages)
                    .AddNetPressApi()
                    .AddNetPressAdmin();
                if (options.ThemesPath is { } themes)
                {
                    services.Configure<ThemingOptions>(o => o.Path = themes);
                }

                // 在 hostServices 之前登记：调用方还能换成自己的安装根
                services.Configure<ThemingOptions>(o =>
                {
                    if (string.IsNullOrWhiteSpace(o.InstallDirectory))
                    {
                        o.InstallDirectory = themeInstalls;
                    }
                });
                hostServices?.Invoke(services);
            },
            cancellationToken);
        site.TemporaryDirectory = temporary;
        site.ThemeInstallDirectory = themeInstalls;
        site.MailDirectory = mail;
        site.LanguagesDirectory = languages;
        site.DatabasePath = options.Database is null ? databasePath : null;
        return site;
    }
}

/// <summary>完整站点上的便捷入口：一个长期作用域里的核心服务（相当于一个一直开着的请求），Shell 重建后自动换新作用域。</summary>
public sealed partial class TestSite
{
    private IServiceScope? _scope;
    private ShellContext? _scopeShell;

    /// <summary>长期作用域里的服务提供者：取 <c>IContentStore</c> 这类作用域服务；Shell 重建后自动换新。</summary>
    public IServiceProvider Services
    {
        get
        {
            var shell = Shell;
            if (_scope is null || !ReferenceEquals(_scopeShell, shell))
            {
                _scope?.Dispose();
                _scope = shell.Services.CreateScope();
                _scopeShell = shell;
            }

            return _scope.ServiceProvider;
        }
    }

    /// <summary>内容。</summary>
    public IContentStore Content => Services.GetRequiredService<IContentStore>();

    /// <summary>术语。</summary>
    public ITermStore Terms => Services.GetRequiredService<ITermStore>();

    /// <summary>用户。</summary>
    public IUserDirectory Users => Services.GetRequiredService<IUserDirectory>();

    /// <summary>菜单。</summary>
    public IMenuStore Menus => Services.GetRequiredService<IMenuStore>();

    /// <summary>通用设置。</summary>
    public ISettingStore Settings => Services.GetRequiredService<ISettingStore>();

    /// <summary>媒体库。</summary>
    public IMediaLibrary Media => Services.GetRequiredService<IMediaLibrary>();

    /// <summary>钩子调度（在长期作用域里）。</summary>
    public IHooks Hooks => Services.GetRequiredService<IHooks>();

    /// <summary>SQLite 库文件；只有内核的站点为 <see langword="null"/>。</summary>
    public string? DatabasePath { get; internal set; }

    internal string? TemporaryDirectory { get; set; }

    /// <summary>缺省的主题安装根（每个站点一个临时目录）；调用方换了安装根时不删它。</summary>
    internal string? ThemeInstallDirectory { get; set; }

    /// <summary>邮件投递目录：站点里发的每封邮件都写成这里的一个 .eml 文件（测试据此断言收到了什么）。</summary>
    public string? MailDirectory { get; internal set; }

    /// <summary>站点自己的翻译表目录（<c>{域}-{语言}.po</c>，盖过程序集与插件自带的）；用完删掉。</summary>
    public string? LanguagesDirectory { get; internal set; }

    private void DisposeStack()
    {
        _scope?.Dispose();
        _scope = null;
        if (DatabasePath is not null)
        {
            SqliteConnection.ClearAllPools();
        }

        if (MailDirectory is { } mailDirectory && Directory.Exists(mailDirectory))
        {
            try
            {
                Directory.Delete(mailDirectory, recursive: true);
            }
            catch (IOException)
            {
                // 留着也无妨
            }
        }

        if (LanguagesDirectory is { } languages && Directory.Exists(languages))
        {
            try
            {
                Directory.Delete(languages, recursive: true);
            }
            catch (IOException)
            {
                // 留着也无妨
            }
        }

        if (ThemeInstallDirectory is { } themeInstalls && Directory.Exists(themeInstalls))
        {
            try
            {
                Directory.Delete(themeInstalls, recursive: true);
            }
            catch (IOException)
            {
                // 留给系统临时目录清理
            }
            catch (UnauthorizedAccessException)
            {
                // 同上
            }
        }

        if (TemporaryDirectory is { } directory && Directory.Exists(directory))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // 留给系统临时目录清理
            }
            catch (UnauthorizedAccessException)
            {
                // 同上
            }
        }
    }
}
