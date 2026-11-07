using Microsoft.EntityFrameworkCore;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Theming;

/// <summary><see cref="IRegionStore"/> 的 EF 实现：区块树按当前用户的 <c>html:unfiltered</c> 能力清洗；读取结果按 <c>theme</c> 标签缓存，保存与清空时失效。</summary>
public sealed class RegionStore : IRegionStore
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    private readonly NetPressDbContext _db;
    private readonly IBlockSanitizer _sanitizer;
    private readonly IObjectCache _cache;
    private readonly ICapabilityChecker _capabilities;
    private readonly ICurrentUser _currentUser;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="sanitizer">区块树清洗。</param>
    /// <param name="cache">对象缓存。</param>
    /// <param name="capabilities">能力判定。</param>
    /// <param name="currentUser">当前用户。</param>
    public RegionStore(NetPressDbContext db, IBlockSanitizer sanitizer, IObjectCache cache, ICapabilityChecker capabilities, ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(sanitizer);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(currentUser);
        _db = db;
        _sanitizer = sanitizer;
        _cache = cache;
        _capabilities = capabilities;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RegionContent>> ListAsync(string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var rows = await _db.ThemeRegions.AsNoTracking().Where(r => r.ThemeId == themeId).OrderBy(static r => r.Region).ToListAsync(cancellationToken);
        return [.. rows.Select(Map)];
    }

    /// <summary>读一个区域（走对象缓存，<c>{% region %}</c> 用）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容；没有为 <see langword="null"/>。</returns>
    public ValueTask<RegionContent?> GetCachedAsync(string themeId, string region, CancellationToken cancellationToken = default) =>
        _cache.GetOrCreateAsync(Key(themeId, region), async ct => await GetAsync(themeId, region, ct), [CacheTags.Theme], CacheTtl, cancellationToken);

    /// <inheritdoc />
    public async Task<RegionContent?> GetAsync(string themeId, string region, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        var row = await _db.ThemeRegions.AsNoTracking().SingleOrDefaultAsync(r => r.ThemeId == themeId && r.Region == region, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<RegionContent> SaveAsync(string themeId, string region, BlockTree body, CancellationToken cancellationToken = default) =>
        (await SaveCoreAsync(themeId, region, body, null, false, cancellationToken).ConfigureAwait(false))!;

    /// <inheritdoc />
    public Task<RegionContent?> TrySaveAsync(string themeId, string region, BlockTree body, VisualEntityVersion? expected, CancellationToken cancellationToken = default) =>
        SaveCoreAsync(themeId, region, body, expected, true, cancellationToken);

    private async Task<RegionContent?> SaveCoreAsync(string themeId, string region, BlockTree body, VisualEntityVersion? expected, bool checkVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        ArgumentNullException.ThrowIfNull(body);
        var unfiltered = await _capabilities.HasAsync(_currentUser.Principal, Capabilities.HtmlUnfiltered, cancellationToken);
        var sanitized = _sanitizer.Sanitize(body, new SanitizeContext(unfiltered));
        var row = await _db.ThemeRegions.SingleOrDefaultAsync(r => r.ThemeId == themeId && r.Region == region, cancellationToken);
        if (checkVersion && expected != (row is null ? null : new VisualEntityVersion(row.Id, row.Version)))
        {
            if (row is not null)
                _db.Entry(row).State = EntityState.Detached;
            return null;
        }
        var creating = row is null;
        if (row is null)
        {
            row = new ThemeRegionRecord { ThemeId = themeId, Region = region, Body = sanitized.ToJson() };
            _db.ThemeRegions.Add(row);
        }
        else
        {
            row.Body = sanitized.ToJson();
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException) when (checkVersion)
        {
            return null;
        }
        catch (DbUpdateException) when (checkVersion && creating)
        {
            if (await _db.ThemeRegions.AsNoTracking().AnyAsync(r => r.ThemeId == themeId && r.Region == region, cancellationToken))
                return null;
            throw;
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
        }
        _cache.Remove(Key(themeId, region));
        return Map(row);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string themeId, string region, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        var deleted = await _db.ThemeRegions.Where(r => r.ThemeId == themeId && r.Region == region).ExecuteDeleteAsync(cancellationToken);
        _cache.Remove(Key(themeId, region));
        return deleted > 0;
    }

    private static string Key(string themeId, string region) => $"theme:region:{themeId}:{region}";

    private static RegionContent Map(ThemeRegionRecord row) =>
        new(row.Id, row.ThemeId, row.Region, BlockTree.Parse(row.Body), new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)), row.Version);
}
