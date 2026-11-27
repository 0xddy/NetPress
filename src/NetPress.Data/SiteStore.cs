using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Settings;

namespace NetPress.Data;

/// <summary>站点设置的只读快照：名称、描述、主域名、区域性、时区。每个 Shell 一份，第一次用到时从库里读；改设置后随 Shell 重建刷新。</summary>
public sealed record SiteSnapshot
{
    /// <summary>尚未安装时的默认值。</summary>
    public static SiteSnapshot Default { get; } = new()
    {
        IsInstalled = false,
        Name = "NetPress",
        Description = null,
        PrimaryUrl = "http://localhost",
        Locale = "zh-CN",
        TimeZone = "Asia/Shanghai",
    };

    /// <summary>是否已安装（有站点行）。</summary>
    public required bool IsInstalled { get; init; }

    /// <summary>站点持久身份，供共享存储区分不同站点；安装前为空。</summary>
    public Guid Uid { get; init; }

    /// <summary>站点名。</summary>
    public required string Name { get; init; }

    /// <summary>描述（副标题）。</summary>
    public required string? Description { get; init; }

    /// <summary>站点 Logo 的图片附件 ID。</summary>
    public long? LogoId { get; init; }

    /// <summary>站点图标的图片附件 ID。</summary>
    public long? IconId { get; init; }

    /// <summary>主域名的完整基址，不带尾斜杠。</summary>
    public required string PrimaryUrl { get; init; }

    /// <summary>区域性。</summary>
    public required string Locale { get; init; }

    /// <summary>IANA 时区。</summary>
    public required string TimeZone { get; init; }

    /// <summary>多域名模式：有 HTTP 请求时公开输出的基址是否跟随当前请求域名。</summary>
    public bool UrlFromRequest { get; init; } = true;

    /// <summary>由站点行构造。</summary>
    /// <param name="site">站点行。</param>
    /// <returns>快照。</returns>
    public static SiteSnapshot From(SiteRecord site)
    {
        ArgumentNullException.ThrowIfNull(site);
        return new SiteSnapshot
        {
            IsInstalled = true,
            Uid = site.Uid,
            Name = site.Name,
            LogoId = site.LogoId,
            IconId = site.IconId,
            Description = site.Description,
            PrimaryUrl = site.PrimaryUrl.TrimEnd('/'),
            Locale = site.Locale,
            TimeZone = site.TimeZone,
        };
    }
}

/// <summary>每个 Shell 一份的站点快照持有者：延迟从库里读一次（库还没迁移时给默认值）。</summary>
public sealed class SiteSnapshotProvider(IServiceScopeFactory scopes)
{
    private Lazy<SiteSnapshot> _snapshot = new(() => Load(scopes), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>当前快照。</summary>
    public SiteSnapshot Current => Volatile.Read(ref _snapshot).Value;

    /// <summary>快照失效后通知依赖站点地址的运行时配置。</summary>
    public event Action? Refreshed;

    /// <summary>设置改过之后重新读。</summary>
    public void Refresh()
    {
        Volatile.Write(ref _snapshot, new Lazy<SiteSnapshot>(() => Load(scopes), LazyThreadSafetyMode.ExecutionAndPublication));
        Refreshed?.Invoke();
    }

    /// <summary>异步预加载新快照后原子替换，避免后续前台请求同步阻塞查库；若期间已有更新刷新则放弃覆盖。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var before = Volatile.Read(ref _snapshot);
        var loaded = await LoadAsync(scopes, cancellationToken);
        if (ReferenceEquals(Interlocked.CompareExchange(ref _snapshot, new Lazy<SiteSnapshot>(loaded), before), before))
        {
            Refreshed?.Invoke();
        }
    }

    /// <summary>站点标识保存后刷新快照并通知区块绑定的数据消费者。</summary>
    public async Task RefreshAfterSaveAsync()
    {
        await RefreshAsync();
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IHooks>() is { } hooks)
            await hooks.DoAsync(BlockBindingHooks.Changed, new BlockBindingChanged(BlockBindingSources.Site), CancellationToken.None);
    }

    private static async Task<SiteSnapshot> LoadAsync(IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        try
        {
            var site = await db.Sites.AsNoTracking().OrderBy(static s => s.Id).FirstOrDefaultAsync(cancellationToken);
            var snapshot = site is null ? SiteSnapshot.Default : SiteSnapshot.From(site);
            var rawGeneral = await db.Settings.AsNoTracking()
                .Where(static s => s.Key == GeneralSettings.Key)
                .Select(static s => s.Value)
                .FirstOrDefaultAsync(cancellationToken);
            var urlFromRequest = ReadUrlFromRequestSetting(rawGeneral);
            return snapshot with { UrlFromRequest = urlFromRequest };
        }
        catch (System.Data.Common.DbException)
        {
            return SiteSnapshot.Default;
        }
    }

    private static SiteSnapshot Load(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        try
        {
            var site = db.Sites.AsNoTracking().OrderBy(static s => s.Id).FirstOrDefault();
            var snapshot = site is null ? SiteSnapshot.Default : SiteSnapshot.From(site);
            var rawGeneral = db.Settings.AsNoTracking()
                .Where(static s => s.Key == GeneralSettings.Key)
                .Select(static s => s.Value)
                .FirstOrDefault();
            var urlFromRequest = ReadUrlFromRequestSetting(rawGeneral);
            return snapshot with { UrlFromRequest = urlFromRequest };
        }
        catch (System.Data.Common.DbException)
        {
            // 还没迁移（没有表）：按未安装处理
            return SiteSnapshot.Default;
        }
    }

    private static bool ReadUrlFromRequestSetting(string? rawGeneral)
    {
        if (string.IsNullOrWhiteSpace(rawGeneral))
        {
            return true;
        }

        try
        {
            var json = JsonSerializer.Deserialize(rawGeneral, GeneralSettingsJsonContext.Default.GeneralSettingsJson);
            return json?.UrlFromRequest ?? true;
        }
        catch (JsonException)
        {
            return true;
        }
    }
}

/// <summary>按原值提交站点标识后的结果。</summary>
public enum SiteIdentityWrite
{
    /// <summary>所有选中的字段已保存。</summary>
    Saved,
    /// <summary>所选字段的原值已变化。</summary>
    Conflict,
    /// <summary>指定的附件不存在或不是图片。</summary>
    InvalidImage,
}

/// <summary>站点设置的读写，安装命令与安装向导用。</summary>
public sealed class SiteStore(IServiceScopeFactory scopes, TimeProvider timeProvider)
{
    /// <summary>读取站点行；没有为 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>快照。</returns>
    public async Task<SiteSnapshot?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var site = await db.Sites.AsNoTracking().OrderBy(static s => s.Id).FirstOrDefaultAsync(cancellationToken);
        return site is null ? null : SiteSnapshot.From(site);
    }

    /// <summary>创建或更新站点行。</summary>
    /// <param name="name">站点名。</param>
    /// <param name="primaryUrl">主域名基址。</param>
    /// <param name="locale">区域性。</param>
    /// <param name="timeZone">IANA 时区。</param>
    /// <param name="description">描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的快照。</returns>
    public async Task<SiteSnapshot> SaveAsync(string name, string primaryUrl, string locale, string timeZone, string? description = null, CancellationToken cancellationToken = default)
    {
        _ = timeProvider;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        return await SaveCoreAsync(db, name, primaryUrl, locale, timeZone, description, cancellationToken);
    }

    /// <summary>在调用方现有的数据库上下文与事务内创建或更新站点行，供首次安装原子提交使用。</summary>
    internal static async Task<SiteSnapshot> SaveCoreAsync(NetPressDbContext db, string name, string primaryUrl, string locale, string timeZone, string? description = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZone);
        var site = await db.Sites.OrderBy(static s => s.Id).FirstOrDefaultAsync(cancellationToken);
        if (site is null)
        {
            site = new SiteRecord { Uid = Guid.CreateVersion7(), Name = name, PrimaryUrl = primaryUrl.TrimEnd('/'), Locale = locale, TimeZone = timeZone, Description = description };
            db.Sites.Add(site);
        }
        else
        {
            site.Name = name;
            site.PrimaryUrl = primaryUrl.TrimEnd('/');
            site.Locale = locale;
            site.TimeZone = timeZone;
            site.Description = description;
        }

        await db.SaveChangesAsync(cancellationToken);
        return SiteSnapshot.From(site);
    }

    /// <summary>按字段原值一次性更新站点文字、Logo 和图标，保留其它客户端同时修改的独立设置。</summary>
    public Task<SiteIdentityWrite> UpdateIdentityAsync(string? name, string? previousName, string? description, string? previousDescription,
        long? logoId, long? previousLogoId, long? iconId, long? previousIconId, CancellationToken cancellationToken) =>
        UpdateSiteAsync(name, previousName, description, previousDescription, logoId, previousLogoId, iconId, previousIconId, null, null, null, cancellationToken);

    /// <summary>在一次更新中保存常规页的站点字段和图标。只在当前图标仍为表单打开时的值时更新。</summary>
    public Task<SiteIdentityWrite> UpdateGeneralWithIconAsync(string name, string? description, string url, string locale, string timeZone,
        long iconId, long previousIconId, CancellationToken cancellationToken) =>
        UpdateSiteAsync(name, null, description, null, null, null, iconId, previousIconId, url.TrimEnd('/'), locale, timeZone, cancellationToken);

    private async Task<SiteIdentityWrite> UpdateSiteAsync(string? name, string? previousName, string? description, string? previousDescription,
        long? logoId, long? previousLogoId, long? iconId, long? previousIconId, string? url, string? locale, string? timeZone, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var imageIds = new[] { logoId, iconId }.OfType<long>().Where(id => id > 0).Distinct().ToArray();
        var images = db.MediaFiles.Where(f => imageIds.Contains(f.ContentId) && f.MimeType.StartsWith("image/"));
        var general = url is not null;
        if (general)
            images = images.Where(f => f.Width > 0 && f.Width == f.Height);
        var sites = db.Sites.AsQueryable();
        if (imageIds.Length > 0)
            sites = sites.Where(s => images.Count() == imageIds.Length);
        var updated = await sites
            .Where(s => s.Id == db.Sites.Min(row => row.Id) && (general || name == null || s.Name == previousName) &&
                (general || description == null || (s.Description ?? "") == previousDescription) &&
                (logoId == null || (s.LogoId ?? 0) == previousLogoId) && (iconId == null || (s.IconId ?? 0) == previousIconId))
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.Name, s => name ?? s.Name)
                .SetProperty(s => s.Description, s => general ? description : description ?? s.Description)
                .SetProperty(s => s.PrimaryUrl, s => url ?? s.PrimaryUrl)
                .SetProperty(s => s.Locale, s => locale ?? s.Locale)
                .SetProperty(s => s.TimeZone, s => timeZone ?? s.TimeZone)
                .SetProperty(s => s.LogoId, s => logoId == 0 ? null : logoId ?? s.LogoId)
                .SetProperty(s => s.IconId, s => iconId == 0 ? null : iconId ?? s.IconId)
                .SetProperty(s => s.Version, s => s.Version + 1).SetProperty(s => s.UpdatedAt, now), cancellationToken);
        if (updated == 1)
            return SiteIdentityWrite.Saved;
        return imageIds.Length > 0 && await images.CountAsync(cancellationToken) != imageIds.Length
            ? SiteIdentityWrite.InvalidImage : SiteIdentityWrite.Conflict;
    }
}
