using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Themes;
using NetPress.Plugins;
using NetPress.Themes;

namespace NetPress.Data.Plugins;

/// <summary><see cref="IPluginPackageStore"/> 的 EF 实现：包内容存 <c>plugin_packages</c> 表（多实例共享一份）。宿主级，自己开作用域。</summary>
public sealed class PluginPackageStore(IServiceScopeFactory scopes) : IPluginPackageStore, IThemePackageSyncHistory, IPluginPackageSyncHistory
{
    /// <summary><c>plugin_packages.source</c> 的长度上限（同 <see cref="NetPressDbContext"/> 里的配置）。</summary>
    private const int SourceMaxLength = 100;

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var rows = await db.PluginPackages.AsNoTracking()
            .OrderBy(static p => p.PluginId).ThenBy(static p => p.Version)
            .Select(static p => new { p.PluginId, p.Version, p.Sha256, p.Source, p.Signer, p.Fingerprint, p.InstalledAt, p.Length })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(static r => new StoredPackageInfo(r.PluginId, r.Version, r.Sha256, r.Source, r.Signer, r.Fingerprint, new DateTimeOffset(r.InstalledAt, TimeSpan.Zero), r.Length))];
    }

    /// <inheritdoc />
    public async Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var content = await db.PluginPackages.AsNoTracking()
            .Where(p => p.PluginId == pluginId && p.Version == version)
            .Select(static p => p.Content)
            .FirstOrDefaultAsync(cancellationToken);
        return content is null ? null : new MemoryStream(content, writable: false);
    }

    /// <inheritdoc />
    public async Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var isPlugin = PluginId.IsValid(info.Id);
        await using var transaction = isPlugin
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        var row = await db.PluginPackages.FirstOrDefaultAsync(p => p.PluginId == info.Id && p.Version == info.Version, cancellationToken);
        if (row is null)
        {
            row = new PluginPackageRecord { PluginId = info.Id, Version = info.Version, Sha256 = info.Sha256, Source = Fit(info.Source), Content = bytes };
            db.PluginPackages.Add(row);
        }

        row.Sha256 = info.Sha256;
        row.Source = Fit(info.Source);
        row.Signer = info.Signer;
        row.Fingerprint = info.Fingerprint;
        row.InstalledAt = info.InstalledAt.UtcDateTime;
        row.Length = bytes.LongLength;
        row.Content = bytes;

        if (isPlugin)
        {
            var active = await db.PluginPackageGenerations
                .SingleOrDefaultAsync(g => g.PluginId == info.Id && g.Version == info.Version && !g.Removed, cancellationToken);
            if (active is null)
            {
                db.PluginPackageGenerations.Add(new PluginPackageGenerationRecord
                {
                    Id = Guid.NewGuid(),
                    PluginId = info.Id,
                    Version = info.Version,
                    Sha256 = info.Sha256,
                    Removed = false,
                });
            }
            else if (!string.Equals(active.Sha256, info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                active.Removed = true;
                await db.SaveChangesAsync(cancellationToken);
                db.PluginPackageGenerations.Add(new PluginPackageGenerationRecord
                {
                    Id = Guid.NewGuid(),
                    PluginId = info.Id,
                    Version = info.Version,
                    Sha256 = info.Sha256,
                    Removed = false,
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var rows = db.PluginPackages.Where(p => p.PluginId == pluginId);
        if (version is not null)
        {
            rows = rows.Where(p => p.Version == version);
        }

        if (PluginId.IsValid(pluginId))
        {
            await using var pluginTx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var pluginRemoved = await rows.ExecuteDeleteAsync(cancellationToken) > 0;
            var gens = db.PluginPackageGenerations.Where(g => g.PluginId == pluginId && !g.Removed);
            if (version is not null)
            {
                gens = gens.Where(g => g.Version == version);
            }

            await gens.ExecuteUpdateAsync(static s => s.SetProperty(static g => g.Removed, true), cancellationToken);
            await pluginTx.CommitAsync(cancellationToken);
            return pluginRemoved;
        }

        if (version is not null || !ThemeManifest.IsValidId(pluginId))
        {
            return await rows.ExecuteDeleteAsync(cancellationToken) > 0;
        }

        // 删除某个旧版本是升级清理；仅明确卸载整个主题时，在同一事务中记录卸载。
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var removed = await rows.ExecuteDeleteAsync(cancellationToken) > 0;
        if (removed)
        {
            await db.ThemePackageGenerations.Where(g => g.ThemeId == pluginId && !g.Removed)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.Removed, true), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return removed;
    }

    /// <inheritdoc />
    public async Task<bool> UpdateSourceAsync(string pluginId, string version, string source, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var fitted = Fit(source);
        return await db.PluginPackages.Where(p => p.PluginId == pluginId && p.Version == version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(static p => p.Source, fitted), cancellationToken) > 0;
    }

    /// <inheritdoc />
    public async Task<Guid?> ObservePluginAsync(string pluginId, string version, string sha256, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var known = await db.PluginPackageGenerations.AsNoTracking()
            .Where(g => g.PluginId == pluginId && g.Version == version && !g.Removed
                && db.PluginPackages.Any(p => p.PluginId == pluginId && p.Version == version && p.Sha256 == sha256))
            .Select(static g => (Guid?)g.Id).SingleOrDefaultAsync(cancellationToken);
        if (known is not null)
        {
            return known;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (!await db.PluginPackages.AnyAsync(p => p.PluginId == pluginId && p.Version == version && p.Sha256 == sha256, cancellationToken))
        {
            return null;
        }

        var generation = await db.PluginPackageGenerations
            .SingleOrDefaultAsync(g => g.PluginId == pluginId && g.Version == version && !g.Removed, cancellationToken);
        if (generation is null)
        {
            generation = new PluginPackageGenerationRecord
            {
                Id = Guid.NewGuid(),
                PluginId = pluginId,
                Version = version,
                Sha256 = sha256,
                Removed = false,
            };
            db.PluginPackageGenerations.Add(generation);
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return generation.Id;
    }

    /// <inheritdoc />
    public async Task<bool> WasPluginRemovedAsync(string pluginId, string version, Guid generation, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        return await db.PluginPackageGenerations.AnyAsync(g =>
            g.Id == generation
            && g.PluginId == pluginId
            && g.Version == version
            && g.Removed
            && !db.PluginPackages.Any(p => p.PluginId == pluginId && p.Version == version), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<string?> GetPluginGenerationTokenAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        if (!await db.GetService<IHistoryRepository>().ExistsAsync(cancellationToken))
        {
            return null;
        }

        var generations = await db.PluginPackageGenerations.AsNoTracking()
            .OrderBy(static g => g.Id)
            .Select(static g => new { g.Id, g.Removed })
            .ToListAsync(cancellationToken);
        var packages = (await db.PluginPackages.AsNoTracking()
            .OrderBy(static p => p.PluginId).ThenBy(static p => p.Version)
            .Select(static p => new { p.PluginId, p.Version, p.Sha256 })
            .ToListAsync(cancellationToken))
            .Where(static p => PluginId.IsValid(p.PluginId))
            .ToList();

        if (generations.Count == 0 && packages.Count == 0)
        {
            return "";
        }

        var builder = new StringBuilder(generations.Count * 36 + packages.Count * 96);
        foreach (var row in generations)
        {
            builder.Append(row.Id.ToString("N"));
            builder.Append(row.Removed ? ":1;" : ":0;");
        }

        foreach (var pkg in packages)
        {
            builder.Append(pkg.PluginId);
            builder.Append('@');
            builder.Append(pkg.Version);
            builder.Append(':');
            builder.Append(pkg.Sha256);
            builder.Append(';');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <inheritdoc />
    public async Task<string?> GetThemeGenerationTokenAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        if (!await db.GetService<IHistoryRepository>().ExistsAsync(cancellationToken))
        {
            return null;
        }

        var generations = await db.ThemePackageGenerations.AsNoTracking()
            .OrderBy(static g => g.Id)
            .Select(static g => new { g.Id, g.Removed })
            .ToListAsync(cancellationToken);
        var packages = (await db.PluginPackages.AsNoTracking()
            .OrderBy(static p => p.PluginId).ThenBy(static p => p.Version)
            .Select(static p => new { p.PluginId, p.Version, p.Sha256 })
            .ToListAsync(cancellationToken))
            .Where(static p => ThemeManifest.IsValidId(p.PluginId))
            .ToList();

        if (generations.Count == 0 && packages.Count == 0)
        {
            return "";
        }

        var builder = new StringBuilder(generations.Count * 36 + packages.Count * 96);
        foreach (var row in generations)
        {
            builder.Append(row.Id.ToString("N"));
            builder.Append(row.Removed ? ":1;" : ":0;");
        }

        foreach (var pkg in packages)
        {
            builder.Append(pkg.PluginId);
            builder.Append('@');
            builder.Append(pkg.Version);
            builder.Append(':');
            builder.Append(pkg.Sha256);
            builder.Append(';');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <inheritdoc />
    public async Task<Guid?> ObserveAsync(string themeId, string sha256, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        // 正常同步只读。只有旧包第一次被确认时才新建安装记录。
        var known = await db.ThemePackageGenerations.AsNoTracking()
            .Where(g => g.ThemeId == themeId && !g.Removed && db.PluginPackages.Any(p => p.PluginId == themeId && p.Sha256 == sha256))
            .Select(g => (Guid?)g.Id).SingleOrDefaultAsync(cancellationToken);
        if (known is not null)
        {
            return known;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (!await db.PluginPackages.AnyAsync(p => p.PluginId == themeId && p.Sha256 == sha256, cancellationToken))
        {
            return null;
        }

        var generation = await db.ThemePackageGenerations.SingleOrDefaultAsync(g => g.ThemeId == themeId && !g.Removed, cancellationToken);
        if (generation is null)
        {
            generation = new ThemePackageGenerationRecord { Id = Guid.NewGuid(), ThemeId = themeId };
            db.ThemePackageGenerations.Add(generation);
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return generation.Id;
    }

    /// <inheritdoc />
    public async Task<bool> WasRemovedAsync(string themeId, Guid generation, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        return await db.ThemePackageGenerations.AnyAsync(g => g.Id == generation && g.ThemeId == themeId && g.Removed
            && !db.PluginPackages.Any(p => p.PluginId == themeId), cancellationToken);
    }

    /// <summary>来源列放不下的截短：从地址装的包来源是整个地址，只作记录（同步按 ID 与版本取包，不看来源）。</summary>
    private static string Fit(string source) => source.Length <= SourceMaxLength ? source : string.Concat(source.AsSpan(0, SourceMaxLength - 1), "…");
}
