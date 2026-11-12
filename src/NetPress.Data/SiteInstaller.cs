using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Data;

/// <summary>当前连的库：提供者名与连接串。连接串只在进程内用，对外一律给 <see cref="Location"/>（不含用户名密码）。</summary>
/// <param name="Provider">提供者名，如 <c>SQLite</c>。</param>
/// <param name="ConnectionString">连接串。</param>
public sealed record DatabaseTarget(string Provider, string ConnectionString)
{
    /// <summary>可以给人看的位置：SQLite 是库文件路径，PostgreSQL 是 <c>主机:端口/库名</c>；认不出来就只给提供者名。</summary>
    public string Location => FilePath ?? Server ?? Provider;

    /// <summary>SQLite 的库文件绝对路径；别的提供者为 <see langword="null"/>。</summary>
    public string? FilePath
    {
        get
        {
            var source = Value("data source") ?? Value("datasource") ?? Value("filename");
            return source is null || source.Contains('=', StringComparison.Ordinal) || source.StartsWith(":memory:", StringComparison.OrdinalIgnoreCase)
                ? null
                : Path.GetFullPath(source);
        }
    }

    /// <summary>网络库的 <c>主机:端口/库名</c>；本地文件库为 <see langword="null"/>。</summary>
    public string? Server
    {
        get
        {
            var host = Value("host") ?? Value("server");
            if (host is null)
            {
                return null;
            }

            var port = Value("port");
            var name = Value("database") ?? Value("initial catalog");
            return host + (port is null ? "" : ":" + port) + (name is null ? "" : "/" + name);
        }
    }

    /// <summary>库文件所在目录（SQLite）；别的提供者为 <see langword="null"/>。</summary>
    public string? DataDirectory => FilePath is { } file ? Path.GetDirectoryName(file) : null;

    private string? Value(string key)
    {
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = ConnectionString };
            return builder.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } text ? text : null;
        }
        catch (ArgumentException)
        {
            // 连接串格式认不出来：当作没有这一项
            return null;
        }
    }
}

/// <summary>安装向导（35 P27）与 <c>netpress install</c> 共用的安装请求。管理员三项要么都给要么都不给（命令行可以只建站点）。</summary>
public sealed record SiteInstallRequest
{
    /// <summary>站点名。</summary>
    public required string Name { get; init; }

    /// <summary>副标题。</summary>
    public string? Description { get; init; }

    /// <summary>主域名的完整基址。</summary>
    public required string Url { get; init; }

    /// <summary>区域性。</summary>
    public string Locale { get; init; } = "zh-CN";

    /// <summary>IANA 时区。</summary>
    public string TimeZone { get; init; } = "Asia/Shanghai";

    /// <summary>启用的主题 ID；<see langword="null"/> 用默认描述里的主题。</summary>
    public string? Theme { get; init; }

    /// <summary>管理员登录名。</summary>
    public string? AdminUserName { get; init; }

    /// <summary>管理员邮箱。</summary>
    public string? AdminEmail { get; init; }

    /// <summary>管理员密码（至少 8 位）。</summary>
    public string? AdminPassword { get; init; }

    /// <summary>已安装时也覆盖（命令行的 <c>--force</c>）。</summary>
    public bool Force { get; init; }
}

/// <summary>一次安装的结局。</summary>
public enum SiteInstallOutcome
{
    /// <summary>装好了。</summary>
    Installed,

    /// <summary>已经装过了（没给 <see cref="SiteInstallRequest.Force"/>），什么也没改。</summary>
    AlreadyInstalled,

    /// <summary>填的内容不对（<see cref="SiteInstallResult.FieldErrors"/>），什么也没改。</summary>
    Invalid,

    /// <summary>某一步失败了（<see cref="SiteInstallResult.Steps"/> 里最后一步带原因）。</summary>
    Failed,
}

/// <summary>安装的一步。</summary>
/// <param name="Key">步骤键（<c>database</c>、<c>migrate</c>、<c>settings</c>、<c>shell</c>、<c>roles</c>、<c>admin</c>）。</param>
/// <param name="Label">界面上的名字。</param>
/// <param name="Detail">一句话说明（迁移几项、主题是哪个）。</param>
/// <param name="Ok">这一步成了。</param>
/// <param name="Error">失败原因。</param>
/// <param name="Elapsed">耗时。</param>
public sealed record SiteInstallStep(string Key, string Label, string? Detail, bool Ok, string? Error, TimeSpan Elapsed);

/// <summary>一次安装的结果。</summary>
public sealed record SiteInstallResult
{
    /// <summary>空错误表。</summary>
    public static IReadOnlyDictionary<string, string> NoErrors { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>结局。</summary>
    public required SiteInstallOutcome Outcome { get; init; }

    /// <summary>执行到的步骤，按执行顺序。</summary>
    public IReadOnlyList<SiteInstallStep> Steps { get; init; } = [];

    /// <summary>按字段名（<c>name</c> / <c>url</c> / <c>locale</c> / <c>timeZone</c> / <c>userName</c> / <c>email</c> / <c>password</c>）的错误整句。</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = NoErrors;

    /// <summary>定位不到字段的原因（用户目录的否决）。</summary>
    public IReadOnlyList<string> Messages { get; init; } = [];

    /// <summary>执行了的迁移名。</summary>
    public IReadOnlyList<string> Migrations { get; init; } = [];

    /// <summary>核心角色名。</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>装好后的站点设置。</summary>
    public SiteSnapshot? Site { get; init; }

    /// <summary>生效的站点描述。</summary>
    public ShellDescriptor? Descriptor { get; init; }

    /// <summary>建好的管理员。</summary>
    public User? Admin { get; init; }

    /// <summary>总耗时。</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>装好了。</summary>
    public bool Succeeded => Outcome == SiteInstallOutcome.Installed;
}

/// <summary>安装前的一项检查。</summary>
/// <param name="Key">检查键。</param>
/// <param name="Label">界面上的名字。</param>
/// <param name="Detail">一句话说明。</param>
/// <param name="Ok">通过。</param>
/// <param name="Required">不通过就不能装。</param>
public sealed record SiteCheckItem(string Key, string Label, string? Detail, bool Ok, bool Required);

/// <summary>安装前的检查结果。</summary>
public sealed record SiteCheck
{
    /// <summary>站点是不是已经装过了。</summary>
    public required bool IsInstalled { get; init; }

    /// <summary>数据库提供者名。</summary>
    public required string Database { get; init; }

    /// <summary>库的位置（不含连接串里的密码）。</summary>
    public required string DatabaseLocation { get; init; }

    /// <summary>各项检查。</summary>
    public required IReadOnlyList<SiteCheckItem> Items { get; init; }

    /// <summary>检测到的 IANA 时区。</summary>
    public required string TimeZone { get; init; }

    /// <summary>检测到的区域性。</summary>
    public required string Locale { get; init; }

    /// <summary>待执行的迁移数。</summary>
    public int PendingMigrations { get; init; }

    /// <summary>必需的检查都过了。</summary>
    public bool CanInstall => !Items.Any(static item => item.Required && !item.Ok);
}

/// <summary>
/// 建站：执行迁移、写站点设置、存站点描述、建核心角色、建管理员、重建 Shell。命令行（<c>netpress install</c>）、
/// REST（<c>POST /api/v1/setup</c>）与安装向导（P27）共用这一份顺序与校验。已安装时拒绝（除非 <see cref="SiteInstallRequest.Force"/>）。
/// 宿主容器里是单例，Shell 容器里是请求作用域；Shell 管理器、站点描述存储、用户目录按需从容器里取（取不到就报这一步失败）。
/// </summary>
/// <param name="services">容器（宿主的或 Shell 的）。</param>
/// <param name="database">数据库提供者。</param>
/// <param name="target">当前连的库。</param>
/// <param name="time">时间源。</param>
public sealed class SiteInstaller(IServiceProvider services, IDatabaseProvider database, DatabaseTarget target, TimeProvider time)
{
    /// <summary>密码最少位数（与 Identity 的 <c>Password.RequiredLength</c> 一致）。</summary>
    public const int MinPasswordLength = 8;

    /// <summary>站点有没有装好（有站点行就算装好，与 <c>GET /api/v1/settings/site</c> 的 <c>isInstalled</c> 同义）。库还没迁移时为假。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>装好了为 <see langword="true"/>。</returns>
    public async Task<bool> IsInstalledAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await Sites().LoadAsync(cancellationToken) is not null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or DbException)
        {
            // 还没迁移（没有表）：按未安装处理
            return false;
        }
    }

    /// <summary>安装前的检查：数据库连接与位置、数据 / 上传 / 插件目录可写、检测到的时区与语言。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>检查结果。</returns>
    public async Task<SiteCheck> CheckAsync(CancellationToken cancellationToken = default)
    {
        var items = new List<SiteCheckItem>();
        var connected = false;
        var pending = 0;
        string? reason = null;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            try
            {
                connected = await db.Database.CanConnectAsync(cancellationToken);
                if (connected)
                {
                    pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).Count();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                reason = ex.GetBaseException().Message;
            }
        }

        items.Add(new SiteCheckItem("database", "数据库连接", connected ? $"{database.Name} · {target.Location}" : reason ?? "连不上", connected, true));
        items.Add(new SiteCheckItem("migrations", "数据表", pending == 0 ? "已是最新" : $"待执行 {pending} 个迁移", true, false));
        foreach (var (key, label, path) in Directories())
        {
            items.Add(Writable(key, label, path));
        }

        return new SiteCheck
        {
            IsInstalled = await IsInstalledAsync(cancellationToken),
            Database = database.Name,
            DatabaseLocation = target.Location,
            Items = items,
            TimeZone = LocalTimeZone(),
            Locale = CultureInfo.CurrentUICulture.Name is { Length: > 0 } name ? name : "zh-CN",
            PendingMigrations = pending,
        };
    }

    /// <summary>检测到的本机 IANA 时区（换不出 IANA id 就给 <c>Asia/Shanghai</c>）。</summary>
    /// <returns>时区 id。</returns>
    public static string LocalTimeZone()
    {
        var local = TimeZoneInfo.Local;
        return local.HasIanaId ? local.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out var iana) ? iana : "Asia/Shanghai";
    }

    /// <summary>校验一份安装请求：站点名、地址、语言、时区、管理员三项。</summary>
    /// <param name="request">请求。</param>
    /// <returns>按字段名的错误整句；空表示都对。</returns>
    public static IReadOnlyDictionary<string, string> Validate(SiteInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            errors["name"] = "要填站点名。";
        }

        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            errors["url"] = "站点地址必须是 http(s) 绝对地址。";
        }

        if (string.IsNullOrWhiteSpace(request.Locale) || Culture(request.Locale) is null)
        {
            errors["locale"] = $"语言 {request.Locale} 不存在。";
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone, out _))
        {
            errors["timeZone"] = $"时区 {request.TimeZone} 不存在。";
        }

        if (request.AdminUserName is null && request.AdminEmail is null && request.AdminPassword is null)
        {
            // 命令行可以不建管理员
            return errors;
        }

        var userName = request.AdminUserName?.Trim() ?? "";
        if (userName.Length == 0)
        {
            errors["userName"] = "要填登录名。";
        }
        else if (userName.Length > 100 || userName.Any(char.IsWhiteSpace))
        {
            errors["userName"] = "登录名不能含空白，最长 100 个字符。";
        }

        var email = request.AdminEmail?.Trim() ?? "";
        if (email.Length == 0 || !MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            errors["email"] = "邮箱不合法。";
        }

        if (string.IsNullOrEmpty(request.AdminPassword))
        {
            errors["password"] = "设一个密码。";
        }
        else if (request.AdminPassword.Length < MinPasswordLength)
        {
            errors["password"] = $"密码至少 {MinPasswordLength} 位。";
        }

        return errors;
    }

    /// <summary>
    /// 装站：校验 → 建库（连上）→ 执行迁移 → 构建并保存站点描述 → 建核心角色 → 建管理员 → 写站点设置。
    /// 每一步记一条结果；中途失败就停下，之前的步骤已经生效（迁移与描述不回滚）。站点行最后才写：有站点行才算装好，
    /// 没装完的站点还是「未安装」，能再来一次。开始写库之后不再理会请求取消——中途停下只会留下半装的站点。
    /// </summary>
    /// <param name="request">安装请求。</param>
    /// <param name="cancellationToken">取消令牌（只在开始写库之前有效）。</param>
    /// <returns>结果。</returns>
    public async Task<SiteInstallResult> InstallAsync(SiteInstallRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return new SiteInstallResult { Outcome = SiteInstallOutcome.Invalid, FieldErrors = errors, Elapsed = Stopwatch.GetElapsedTime(started) };
        }

        var steps = new List<SiteInstallStep>();
        var sites = Sites();

        // 建库：连上（SQLite 这一步会建出库文件）
        var step = Stopwatch.GetTimestamp();
        try
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<NetPressDbContext>().Database.OpenConnectionAsync(cancellationToken);
            steps.Add(Done("database", "建库", $"{database.Name} · {target.Location}", step));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Stop(steps, Failed("database", "建库", ex, step), started);
        }

        // 开始写库之后不再理会请求取消：中途停下会留下半装的站点（有描述没角色、有角色没管理员），不如做完
        cancellationToken = CancellationToken.None;

        // 执行迁移
        IReadOnlyList<string> migrated;
        step = Stopwatch.GetTimestamp();
        try
        {
            migrated = await MigrateAsync(cancellationToken);
            steps.Add(Done("migrate", "执行迁移", migrated.Count == 0 ? "已是最新" : $"{migrated.Count} 项", step));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Stop(steps, Failed("migrate", "执行迁移", ex, step), started);
        }

        var installed = await sites.LoadAsync(cancellationToken);
        if (!request.Force && installed is not null)
        {
            var current = Descriptors() is { } store ? await store.LoadAsync(cancellationToken) : null;
            return new SiteInstallResult
            {
                Outcome = SiteInstallOutcome.AlreadyInstalled,
                Steps = steps,
                Migrations = migrated,
                Site = installed,
                Descriptor = current,
                Elapsed = Stopwatch.GetElapsedTime(started),
            };
        }

        // 构建站点：默认描述先构建成功，再保存描述
        step = Stopwatch.GetTimestamp();
        var shells = services.GetService<ShellHost>();
        var descriptors = Descriptors();
        if (shells is null || descriptors is null)
        {
            return Stop(steps, new SiteInstallStep("shell", "构建站点", null, false, "容器里没有 Shell 管理器或站点描述存储", Stopwatch.GetElapsedTime(step)), started);
        }

        ShellDescriptor next;
        try
        {
            var stored = await descriptors.LoadAsync(cancellationToken);
            var current = stored ?? await shells.CreateDefaultDescriptorAsync(0, cancellationToken);
            next = current with { Version = current.Version + 1, Theme = request.Theme ?? current.Theme };
            var reload = await shells.ReloadAsync(next, cancellationToken);
            if (!reload.Succeeded)
            {
                var error = reload.Error!;
                return Stop(steps, new SiteInstallStep("shell", "构建站点", null, false, $"步骤 {error.Step}，插件 {error.PluginId ?? "-"}：{error.Message}", Stopwatch.GetElapsedTime(step)), started);
            }

            // 新 Shell 已生效，保存描述不能再被打断
            await descriptors.SaveAsync(next, CancellationToken.None);
            steps.Add(Done("shell", "构建站点", $"主题 {next.Theme ?? "（无）"} · 插件 {next.Plugins.Count} 个", step));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Stop(steps, Failed("shell", "构建站点", ex, step), started);
        }

        // 核心角色与管理员：要在新 Shell 的作用域里（用户目录是 Shell 服务）
        await using var shell = shells.Current.CreateScope();
        IReadOnlyList<string> roles;
        step = Stopwatch.GetTimestamp();
        try
        {
            var directory = shell.ServiceProvider.GetRequiredService<IRoleDirectory>();
            await directory.EnsureCoreRolesAsync(cancellationToken);
            roles = [.. (await directory.AllAsync(cancellationToken)).Where(static role => role.IsCore).Select(static role => role.Name)];
            steps.Add(Done("roles", "建核心角色", string.Join(", ", roles), step));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Stop(steps, Failed("roles", "建核心角色", ex, step), started);
        }

        // 建管理员（命令行可以不建）
        User? admin = null;
        if (request.AdminUserName is not null || request.AdminEmail is not null || request.AdminPassword is not null)
        {
            step = Stopwatch.GetTimestamp();
            UserSaveResult saved;
            try
            {
                saved = await shell.ServiceProvider.GetRequiredService<IUserDirectory>().SaveAsync(
                    new UserDraft
                    {
                        UserName = request.AdminUserName ?? "",
                        Email = request.AdminEmail ?? "",
                        Roles = [CoreRoles.Administrator],
                    },
                    request.AdminPassword,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Stop(steps, Failed("admin", "建管理员", ex, step), started);
            }

            if (saved.Vetoed)
            {
                var reason = string.Join("；", saved.Messages);
                steps.Add(new SiteInstallStep("admin", "建管理员", null, false, reason, Stopwatch.GetElapsedTime(step)));
                return new SiteInstallResult
                {
                    Outcome = SiteInstallOutcome.Failed,
                    Steps = steps,
                    Messages = saved.Messages,
                    Migrations = migrated,
                    Roles = roles,
                    Descriptor = next,
                    Elapsed = Stopwatch.GetElapsedTime(started),
                };
            }

            admin = saved.User!;
            steps.Add(Done("admin", "建管理员", $"{admin.DisplayName}（{admin.UserName}）", step));
        }

        // 写站点设置：放在最后——有站点行才算装好，前面哪一步失败都不会留下半装的站点
        SiteSnapshot site;
        step = Stopwatch.GetTimestamp();
        try
        {
            // 站点已经换成新 Shell，旧 Shell 的服务可能已被回收：站点存储与快照都从新 Shell 的作用域拿
            if (installed is null && shell.ServiceProvider.GetService<NetPress.Settings.ISiteOptions>() is { } options)
            {
                var media = await options.MediaAsync(cancellationToken);
                await options.SaveMediaAsync(media with { AttachmentPagesEnabled = false }, cancellationToken);
            }
            site = await Sites(shell.ServiceProvider).SaveAsync(request.Name.Trim(), request.Url.Trim(), request.Locale, request.TimeZone, string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(), cancellationToken);
            shell.ServiceProvider.GetService<SiteSnapshotProvider>()?.Refresh();
            steps.Add(Done("settings", "写设置", "站点名、主域名地址、语言、时区", step));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Stop(steps, Failed("settings", "写设置", ex, step), started);
        }

        await shell.ServiceProvider.GetRequiredService<DefaultTermSeeder>().StartAsync(cancellationToken);

        return new SiteInstallResult
        {
            Outcome = SiteInstallOutcome.Installed,
            Steps = steps,
            Migrations = migrated,
            Roles = roles,
            Site = site,
            Descriptor = next,
            Admin = admin,
            Elapsed = Stopwatch.GetElapsedTime(started),
        };
    }

    /// <summary>执行待执行的核心迁移。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行了的迁移名。</returns>
    public async Task<IReadOnlyList<string>> MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        if (pending.Length > 0)
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        return pending;
    }

    /// <summary>要检查可写的目录：数据目录（SQLite 的库文件所在处）、上传目录、插件安装目录。</summary>
    private IEnumerable<(string Key, string Label, string? Path)> Directories()
    {
        var configuration = services.GetService<IConfiguration>();
        var data = Setting(configuration, "DataDirectory") ?? target.DataDirectory;
        yield return ("data", "数据目录", data);
        yield return ("uploads", "上传目录", Setting(configuration, "Media:UploadsDirectory") ?? Combine(data, "uploads"));
        yield return ("plugins", "插件目录", services.GetService<IOptions<PluginOptions>>()?.Value.InstallDirectory ?? Combine(data, "plugins"));
    }

    private static string? Setting(IConfiguration? configuration, string key) =>
        configuration?[key] is { Length: > 0 } value ? value : null;

    private static string? Combine(string? directory, string name) => directory is null ? null : Path.Combine(directory, name);

    /// <summary>目录在不在、写得进去不：没有就建出来，建好写一个临时文件再删掉。</summary>
    private static SiteCheckItem Writable(string key, string label, string? path)
    {
        if (path is null)
        {
            return new SiteCheckItem(key, label, "没有配置", true, false);
        }

        try
        {
            Directory.CreateDirectory(path);
            // 同一目录可以同时被多个宿主检查；每个请求只创建和清理自己的探测文件。
            var probe = Path.Combine(path, $".netpress-write-probe-{Guid.NewGuid():N}");
            using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            file.WriteByte(1);
            return new SiteCheckItem(key, label, path, true, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new SiteCheckItem(key, label, $"{path}：{ex.Message}", false, true);
        }
    }

    private SiteStore Sites(IServiceProvider? provider = null) =>
        (provider ?? services).GetService<SiteStore>() ?? new SiteStore((provider ?? services).GetRequiredService<IServiceScopeFactory>(), time);

    private IShellDescriptorStore? Descriptors() => services.GetService<IShellDescriptorStore>();

    private static SiteInstallStep Done(string key, string label, string? detail, long started) =>
        new(key, label, detail, true, null, Stopwatch.GetElapsedTime(started));

    private static SiteInstallStep Failed(string key, string label, Exception exception, long started) =>
        new(key, label, null, false, exception.GetBaseException().Message, Stopwatch.GetElapsedTime(started));

    private static SiteInstallResult Stop(List<SiteInstallStep> steps, SiteInstallStep failed, long started)
    {
        steps.Add(failed);
        return new SiteInstallResult { Outcome = SiteInstallOutcome.Failed, Steps = steps, Messages = failed.Error is null ? [] : [failed.Error], Elapsed = Stopwatch.GetElapsedTime(started) };
    }

    private static CultureInfo? Culture(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        try
        {
            return CultureInfo.GetCultureInfo(name, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
