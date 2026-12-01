using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Data.Plugins;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Data.Shells;

/// <summary>
/// 站点描述存在 <c>shell_descriptors</c> 单行里；插件列表是 JSON 数组。宿主级单例，每次调用开一个作用域取 <see cref="NetPressDbContext"/>。
/// 数据库还没迁移过（尚未安装）时读取返回 <see langword="null"/>，不让 EF 对着不存在的表报错。
/// </summary>
public sealed class ShellDescriptorStore(IServiceScopeFactory scopes, TimeProvider? time = null) : IShellDescriptorStore
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public bool SupportsAtomicPluginStateMutation => true;
    /// <inheritdoc />
    public async Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        if (!await IsInstalledAsync(db, cancellationToken))
        {
            return null;
        }

        var row = await db.ShellDescriptors.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDescriptor(row);
    }

    /// <inheritdoc />
    public async Task<long?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        if (!await IsInstalledAsync(db, cancellationToken))
        {
            return null;
        }

        return await db.ShellDescriptors.AsNoTracking().Select(static d => (long?)d.Version).SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) =>
        SaveAsync(descriptor, updateMutation: null, cancellationToken);

    /// <inheritdoc />
    public async Task SaveAsync(ShellDescriptor descriptor, PluginUpdateStateMutation? updateMutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        await using var transaction = updateMutation is not null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var row = await db.ShellDescriptors.SingleOrDefaultAsync(cancellationToken);
        var current = row?.Version;
        if (descriptor.Version != (current ?? 0) + 1)
        {
            throw new ShellDescriptorConflictException(descriptor.Version - 1, current);
        }

        var plugins = SerializePlugins(descriptor.Plugins);
        if (row is null)
        {
            db.ShellDescriptors.Add(new ShellDescriptorRecord { Version = descriptor.Version, Plugins = plugins, Theme = descriptor.Theme });
        }
        else
        {
            row.Version = descriptor.Version;
            row.Plugins = plugins;
            row.Theme = descriptor.Theme;
        }

        if (updateMutation is not null)
        {
            var stateRow = await db.PluginStates.FindAsync([updateMutation.PluginId], cancellationToken);
            if (stateRow is null)
            {
                var now = _time.GetUtcNow().UtcDateTime;
                var activeRef = descriptor.Plugins.FirstOrDefault(p => p.Id == updateMutation.PluginId);
                var version = activeRef.Version?.ToNormalizedString()
                    ?? updateMutation.ObservationTo?.ToNormalizedString()
                    ?? "0.0.0";
                stateRow = new PluginStateRecord
                {
                    Id = updateMutation.PluginId,
                    Version = version,
                    FirstActivatedAt = now,
                    ActivatedAt = now,
                    IsActive = activeRef.Id is not null,
                };
                db.PluginStates.Add(stateRow);
            }

            PluginStateStore.ApplyMutation(stateRow, updateMutation);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ShellDescriptorConflictException($"站点描述已被别人修改：{ex.GetBaseException().Message}", ex);
        }
        catch (DbUpdateException ex) when (row is null && scope.ServiceProvider.GetRequiredService<IDatabaseProvider>().IsUniqueViolation(ex))
        {
            // 首次创建时，另一个节点抢先插入了唯一的描述行。
            throw new ShellDescriptorConflictException($"站点描述已被别人修改：{ex.GetBaseException().Message}", ex);
        }
    }

    /// <summary>迁移历史表存在即视为已安装。</summary>
    private static Task<bool> IsInstalledAsync(NetPressDbContext db, CancellationToken cancellationToken) =>
        db.GetService<IHistoryRepository>().ExistsAsync(cancellationToken);

    /// <summary>把持久化行转成描述。</summary>
    /// <param name="row">行。</param>
    /// <returns>描述。</returns>
    public static ShellDescriptor ToDescriptor(ShellDescriptorRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var dtos = JsonSerializer.Deserialize(row.Plugins, ShellDescriptorJsonContext.Default.PluginRefDtoArray) ?? [];
        return new ShellDescriptor
        {
            Version = row.Version,
            Plugins = [.. dtos.Select(static d => new PluginRef(d.Id, SemanticVersion.Parse(d.Version)))],
            Theme = row.Theme,
        };
    }

    /// <summary>把插件列表序列化成行里的 JSON。</summary>
    /// <param name="plugins">插件引用。</param>
    /// <returns>JSON 数组。</returns>
    public static string SerializePlugins(IReadOnlyList<PluginRef> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        return JsonSerializer.Serialize([.. plugins.Select(static p => new PluginRefDto { Id = p.Id, Version = p.Version.ToNormalizedString() })], ShellDescriptorJsonContext.Default.PluginRefDtoArray);
    }
}

/// <summary><c>shell_descriptors.plugins</c> 里一个元素的形状。反序列化 DTO，属性用 <c>set</c>。</summary>
public sealed class PluginRefDto
{
    /// <summary>插件 ID。</summary>
    public string Id { get; set; } = "";

    /// <summary>版本。</summary>
    public string Version { get; set; } = "";
}

/// <summary>站点描述 JSON 的源生成上下文。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PluginRefDto[]))]
public sealed partial class ShellDescriptorJsonContext : JsonSerializerContext;
