using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Kernel.Plugins;

namespace NetPress.Data.Plugins;

/// <summary><see cref="IPluginPackageStore"/> 的 EF 实现：包内容存 <c>plugin_packages</c> 表（多实例共享一份）。宿主级，自己开作用域。</summary>
public sealed class PluginPackageStore(IServiceScopeFactory scopes) : IPluginPackageStore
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
        await db.SaveChangesAsync(cancellationToken);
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

        return await rows.ExecuteDeleteAsync(cancellationToken) > 0;
    }

    /// <summary>来源列放不下的截短：从地址装的包来源是整个地址，只作记录（同步按 ID 与版本取包，不看来源）。</summary>
    private static string Fit(string source) => source.Length <= SourceMaxLength ? source : string.Concat(source.AsSpan(0, SourceMaxLength - 1), "…");
}
