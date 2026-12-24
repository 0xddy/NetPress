using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.MySql;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Identity;
using NetPress.Jobs;
using NetPress.Kernel;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Mail;
using NetPress.Media;
using NetPress.Modules.Audit;
using NetPress.Modules.ClassicEditor;
using NetPress.Modules.Comments;
using NetPress.Modules.Feeds;
using NetPress.Modules.Mcp;
using NetPress.Modules.Menus;
using NetPress.Modules.Notifications;
using NetPress.Modules.Posts;
using NetPress.Modules.Search;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Modules.Webhooks;
using NetPress.Routing;
using NetPress.Shells;
using NetPress.Theming;
using NetPress.Transfer;

namespace NetPress.Cli;

/// <summary>命令行的全局参数：数据目录、数据库、连接串、详细日志。配置来源与宿主相同（appsettings.json + 环境变量），这里的参数覆盖它们。</summary>
internal sealed record CliSettings(string? DataDirectory, string? Database, string? ConnectionString, bool Verbose, string? ContentRoot);

/// <summary>
/// 命令行的组合根：与宿主同一套内核、数据层、子系统与内置模块，只是没有 Kestrel。
/// 命令按需起一个 Shell（内容创建、插件启停要走钩子与构建校验），用完释放。
/// </summary>
internal sealed class CliRuntime : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly ApplicationLifetime _lifetime;

    private CliRuntime(ServiceProvider services, string dataDirectory, string database, TextWriter output, TextWriter error)
    {
        _services = services;
        _lifetime = (ApplicationLifetime)services.GetRequiredService<IHostApplicationLifetime>();
        _lifetime.NotifyStarted();
        DataDirectory = dataDirectory;
        Database = database;
        Output = output;
        Error = error;
    }

    /// <summary>数据目录。</summary>
    public string DataDirectory { get; }

    /// <summary>数据库提供者名。</summary>
    public string Database { get; }

    /// <summary>标准输出。</summary>
    public TextWriter Output { get; }

    /// <summary>标准错误。</summary>
    public TextWriter Error { get; }

    /// <summary>宿主容器。</summary>
    public IServiceProvider Services => _services;

    /// <summary>Shell 管理器。</summary>
    public ShellHost ShellHost => _services.GetRequiredService<ShellHost>();

    /// <summary>站点描述存储。</summary>
    public IShellDescriptorStore Descriptors => _services.GetRequiredService<IShellDescriptorStore>();

    /// <summary>插件目录。</summary>
    public IPluginCatalog Catalog => _services.GetRequiredService<IPluginCatalog>();

    /// <summary>主题目录。</summary>
    public ThemeDirectory Themes => _services.GetRequiredService<ThemeDirectory>();

    /// <summary>站点设置。</summary>
    public SiteStore Sites => _services.GetRequiredService<SiteStore>();

    /// <summary>建站：安装命令与安装向导共用的那一套步骤。</summary>
    public SiteInstaller Installer => _services.GetRequiredService<SiteInstaller>();

    /// <summary>单站点写锁协调器。</summary>
    public SiteMutationLock MutationLock => _services.GetRequiredService<SiteMutationLock>();

    /// <summary>在已持站点写锁期间按插件 ID 定向同步共享包并返回已确认移除的插件集合。</summary>
    public async Task<(bool Succeeded, HashSet<string> RemovedIds, string? Error)> SyncPluginsLockedAsync(
        SiteMutationLease lease,
        IReadOnlyCollection<string> pluginIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (pluginIds.Count == 0)
        {
            return (true, [], null);
        }

        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sync in _services.GetServices<IPackageSynchronizer>().OfType<IPluginInstaller>())
        {
            if (sync is not ILockedPackageSynchronizer locked)
            {
                continue;
            }

            var result = await locked.SyncLockedAsync(lease, pluginIds, cancellationToken);
            if (!result.Succeeded)
            {
                return (false, removed, result.StoreError ?? $"同步插件包失败：{string.Join("、", result.FailedIds)}");
            }

            removed.UnionWith(result.RemovedIds);
        }

        return (true, removed, null);
    }

    /// <summary>在已持站点写锁期间沿父主题链逐层同步共享主题包。</summary>
    public async Task<(bool Succeeded, HashSet<string> RemovedIds, string? Error)> SyncThemeChainLockedAsync(
        SiteMutationLease lease,
        string startThemeId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var themeSyncs = _services.GetServices<IPackageSynchronizer>()
            .Where(static s => s is not IPluginInstaller)
            .OfType<ILockedPackageSynchronizer>()
            .ToArray();
        var removed = new HashSet<string>(StringComparer.Ordinal);
        if (themeSyncs.Length == 0 || string.IsNullOrWhiteSpace(startThemeId))
        {
            return (true, removed, null);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = startThemeId;
        for (var depth = 0; depth < 16 && !string.IsNullOrWhiteSpace(currentId) && visited.Add(currentId); depth++)
        {
            foreach (var sync in themeSyncs)
            {
                var result = await sync.SyncLockedAsync(lease, [currentId], cancellationToken);
                if (!result.Succeeded)
                {
                    return (false, removed, result.StoreError ?? $"同步主题包失败：{string.Join("、", result.FailedIds)}");
                }

                removed.UnionWith(result.RemovedIds);
            }

            if (removed.Contains(currentId))
            {
                break;
            }

            if (Themes.Find(currentId)?.Manifest.Parent is not { Length: > 0 } parentId)
            {
                break;
            }

            currentId = parentId;
        }

        return (true, removed, null);
    }

    /// <summary>按设置组合容器。</summary>
    /// <param name="settings">全局参数。</param>
    /// <param name="output">标准输出。</param>
    /// <param name="error">标准错误。</param>
    /// <param name="logToStandardError">是否将全部控制台日志定向至标准错误（供 STDIO 协议命令保护标准输出）。</param>
    /// <param name="disableAuthCache">是否强制关闭跨请求身份快照缓存（供长驻 CLI 会话即时感知跨进程降权）。</param>
    /// <returns>运行时。</returns>
    public static CliRuntime Create(CliSettings settings, TextWriter output, TextWriter error, bool logToStandardError = false, bool disableAuthCache = false)
    {
        var contentRoot = settings.ContentRoot ?? Directory.GetCurrentDirectory();
        var environmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environments.Production;
        var configBuilder = new ConfigurationBuilder()
            .SetBasePath(contentRoot)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environmentName}.json", optional: true)
            .AddEnvironmentVariables();
        if (disableAuthCache)
        {
            configBuilder.AddInMemoryCollection([new KeyValuePair<string, string?>("Identity:AuthCacheSeconds", "0")]);
        }

        var configuration = configBuilder.Build();

        var dataDirectory = settings.DataDirectory ?? configuration["DataDirectory"];
        dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? Path.Combine(contentRoot, "data") : Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(dataDirectory);

        var database = (settings.Database ?? configuration["Database:Provider"] ?? "sqlite").ToUpperInvariant();
        IDatabaseProvider provider = database switch
        {
            "POSTGRESQL" or "POSTGRES" or "NPGSQL" => new PostgreSqlDatabaseProvider(),
            "MYSQL" => new MySqlDatabaseProvider(),
            "" or "SQLITE" => new SqliteDatabaseProvider(configuration),
            _ => throw new InvalidOperationException("数据库提供者必须是 sqlite、postgresql 或 mysql。"),
        };
        var configuredConnectionString = settings.ConnectionString ?? configuration.GetConnectionString("netpress");
        if (provider is not SqliteDatabaseProvider && string.IsNullOrWhiteSpace(configuredConnectionString))
        {
            throw new InvalidOperationException($"数据库提供者 {provider.Name} 必须指定连接串。");
        }

        var connectionString = string.IsNullOrWhiteSpace(configuredConnectionString)
            ? $"Data Source={Path.Combine(dataDirectory, "netpress.db")}"
            : configuredConnectionString;

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(_ => configuration);
        services.AddSingleton<IHostApplicationLifetime, ApplicationLifetime>();
        services.AddSingleton<IHostEnvironment>(_ => new CliHostEnvironment(environmentName, contentRoot));
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(settings.Verbose ? LogLevel.Information : LogLevel.Warning);
            logging.AddSimpleConsole(static console => console.SingleLine = true);
            if (logToStandardError)
            {
                logging.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(
                    static options => options.LogToStandardErrorThreshold = LogLevel.Trace);
            }
        });
        services
            .AddNetPressData(provider, connectionString, configuration)
            .AddNetPressKernel(configuration, kernel => kernel
                .AddBuiltInPlugins(
                    typeof(PostsPlugin).Assembly,
                    typeof(CommentsPlugin).Assembly,
                    typeof(MenusPlugin).Assembly,
                    typeof(SeoPlugin).Assembly,
                    typeof(FeedsPlugin).Assembly,
                    typeof(SitemapsPlugin).Assembly,
                    typeof(SearchPlugin).Assembly,
                    typeof(WebhooksPlugin).Assembly,
                    typeof(McpPlugin).Assembly,
                    typeof(AuditPlugin).Assembly,
                    typeof(NotificationsPlugin).Assembly)
                .AddBuiltInPlugins(enabledByDefault: false, typeof(ClassicEditorPlugin).Assembly)
                .ConfigurePlugins(plugins =>
                {
                    plugins.WatchDevPaths = false;
                    if (string.IsNullOrWhiteSpace(plugins.ShadowCopyDirectory))
                    {
                        plugins.ShadowCopyDirectory = Path.Combine(dataDirectory, "shadow");
                    }

                    if (string.IsNullOrWhiteSpace(plugins.InstallDirectory))
                    {
                        plugins.InstallDirectory = Path.Combine(dataDirectory, "plugins");
                    }
                }))
            .AddNetPressContent()
            .AddNetPressRouting()
            .AddNetPressTheming(configuration, dataDirectory)
            .AddNetPressBlocks()
            .AddNetPressIdentity(identity =>
            {
                identity.KeysDirectory = Path.Combine(dataDirectory, "keys");
                identity.AllowInsecureOAuth = configuration.GetValue<bool>("Identity:AllowInsecureOAuth");
                identity.AuthCacheSeconds = configuration.GetValue<int>("Identity:AuthCacheSeconds");
                identity.BindOAuthLifetimes(configuration);
            })
            // 命令行进程不跑工作者：job run 手动跑一轮，但复用宿主相同的 Jobs 配置（租约、重试与保留期）
            .AddNetPressJobs(jobs =>
            {
                configuration.GetSection(JobsOptions.SectionName).Bind(jobs);
                jobs.Worker = false;
            })
            // 媒体要在任务之后：派生尺寸的任务 media.regenerate 登记进任务注册表
            .AddNetPressMedia(configuration, dataDirectory)
            .AddNetPressMail(mail =>
            {
                configuration.GetSection(MailOptions.SectionName).Bind(mail);
                if (string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(mail.Host)
                    && string.IsNullOrWhiteSpace(mail.PickupDirectory))
                {
                    mail.PickupDirectory = Path.Combine(dataDirectory, "mail");
                }
            })
            .AddNetPressTransfer(transfer => configuration.GetSection(TransferOptions.SectionName).Bind(transfer))
            .AddNetPressLocalization(localization =>
            {
                configuration.GetSection(LocalizationOptions.SectionName).Bind(localization);
                if (string.IsNullOrWhiteSpace(localization.LanguagesDirectory))
                {
                    localization.LanguagesDirectory = Path.Combine(dataDirectory, "languages");
                }
            })
            // 端点不会被请求到，但注册表与 Shell 管线要和宿主一致（插件的 shell.Api 才能用）
            .AddNetPressApi(api => api.Docs = false);
        services.Configure<ThemingOptions>(options =>
        {
            // 同宿主：主题包装到数据目录下的 themes/；配置里没写或写了空串都取默认位置（配置绑定先于这里跑）
            if (string.IsNullOrWhiteSpace(options.InstallDirectory))
            {
                options.InstallDirectory = Path.Combine(dataDirectory, "themes");
            }

            if (string.IsNullOrWhiteSpace(options.Path))
            {
                options.Path = FindThemes(contentRoot, options.InstallDirectory);
            }
        });

        return new CliRuntime(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }), dataDirectory, provider.Name, output, error);
    }

    /// <summary>执行待执行的核心迁移。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行了的迁移名。</returns>
    public async Task<IReadOnlyList<string>> MigrateAsync(CancellationToken cancellationToken)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        await scope.ServiceProvider.GetRequiredService<IDatabaseProvider>().MigrateAsync(db, cancellationToken);

        return pending;
    }

    /// <summary>当前站点描述：库里的，或者含默认启用模块与默认主题的描述（版本 0）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>描述与是否来自库。</returns>
    public async Task<(ShellDescriptor Descriptor, bool Stored)> CurrentDescriptorAsync(CancellationToken cancellationToken)
    {
        // 描述存储已将尚未迁移表达为 null；连接、权限与查询故障必须向命令边界传播。
        var stored = await Descriptors.LoadAsync(cancellationToken);
        return stored is null ? (await ShellHost.CreateDefaultDescriptorAsync(0, cancellationToken), false) : (stored, true);
    }

    /// <summary>没有当前 Shell 时按存着的站点描述建一个（没装站点就用默认描述）；失败只写标准错误，不抛。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否有可用的 Shell。</returns>
    public async Task<bool> EnsureShellAsync(CancellationToken cancellationToken)
    {
        if (ShellHost.IsReady)
        {
            return true;
        }

        var (descriptor, _) = await CurrentDescriptorAsync(cancellationToken);
        return await ActivateAsync(descriptor, cancellationToken);
    }

    /// <summary>用描述构建并切换 Shell；失败时把步骤、插件与原因写到标准错误。</summary>
    /// <param name="descriptor">描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public async Task<bool> ActivateAsync(ShellDescriptor descriptor, CancellationToken cancellationToken)
    {
        var result = await ShellHost.ReloadAsync(descriptor, cancellationToken);
        if (result.Succeeded)
        {
            return true;
        }

        var error = result.Error!;
        await Error.WriteLineAsync($"Shell 构建失败（步骤 {error.Step}，插件 {error.PluginId ?? "-"}）：{error.Message}");
        return false;
    }

    /// <summary>构建并保存新的站点描述，成功后才发布 Shell。</summary>
    public async Task<bool> ApplyAsync(ShellDescriptor descriptor, CancellationToken cancellationToken)
    {
        var result = await ShellSwitch.ApplyAsync(ShellHost, Descriptors, descriptor, cancellationToken);
        if (result.Succeeded)
            return true;
        await Error.WriteLineAsync($"Shell 变更失败（步骤 {result.Step ?? result.Kind.ToString()}，插件 {result.PluginId ?? "-"}）：{result.Message}");
        return false;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _lifetime.StopApplication();
        try
        {
            await _services.DisposeAsync();
        }
        finally
        {
            _lifetime.NotifyStopped();
        }
    }

    /// <summary>随部署的主题根：内容根往上找几级的 <c>themes/</c>，里面要有 <c>theme.json</c>；主题安装根不算（在数据目录里运行时它也叫 themes）。</summary>
    private static string? FindThemes(string contentRoot, string? installDirectory)
    {
        var install = string.IsNullOrWhiteSpace(installDirectory) ? null : Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var directory = new DirectoryInfo(contentRoot);
        for (var i = 0; i < 4 && directory is not null; i++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "themes");
            if (install is not null && string.Equals(Path.GetFullPath(candidate), install, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "theme.json", SearchOption.AllDirectories).Any())
            {
                return candidate;
            }
        }

        return null;
    }

    private sealed class CliHostEnvironment : IHostEnvironment, IDisposable
    {
        private readonly PhysicalFileProvider _fileProvider;

        public CliHostEnvironment(string environmentName, string contentRootPath)
        {
            EnvironmentName = environmentName;
            ContentRootPath = contentRootPath;
            _fileProvider = new PhysicalFileProvider(contentRootPath);
            ContentRootFileProvider = _fileProvider;
        }

        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "NetPress.Cli";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; }

        public void Dispose() => _fileProvider.Dispose();
    }
}
