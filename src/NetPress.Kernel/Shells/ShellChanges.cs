using NetPress.Kernel.Plugins;
using NetPress.Shells;
using NetPress.Themes;

namespace NetPress.Kernel.Shells;

/// <summary>Shell 变更的结果种类。</summary>
public enum ShellChangeKind
{
    /// <summary>已生效：新描述已构建、切换并保存。</summary>
    Applied,

    /// <summary>不用改（已经是这个状态）。</summary>
    Unchanged,

    /// <summary>目标不存在（插件没安装、主题不存在）。</summary>
    NotFound,

    /// <summary>被挡住：还有已启用的插件依赖它（<see cref="ShellChangeResult.Dependents"/>）。</summary>
    Blocked,

    /// <summary>新 Shell 构建失败，站点描述未改动。</summary>
    BuildFailed,

    /// <summary>描述保存时版本冲突（别的节点刚改过）；新 Shell 已在本节点生效。</summary>
    Conflict,
}

/// <summary>一次 Shell 变更的结果。</summary>
/// <param name="Kind">种类。</param>
/// <param name="Version">生效（或当前）的描述版本。</param>
/// <param name="Message">说明（失败原因、冲突原因）。</param>
/// <param name="Step">构建失败在哪一步。</param>
/// <param name="PluginId">构建失败归因的插件。</param>
/// <param name="Dependents">被挡住时依赖它的插件。</param>
public sealed record ShellChangeResult(ShellChangeKind Kind, long Version, string? Message = null, string? Step = null, string? PluginId = null, IReadOnlyList<string>? Dependents = null)
{
    /// <summary>生效了（含不用改）。</summary>
    public bool Succeeded => Kind is ShellChangeKind.Applied or ShellChangeKind.Unchanged;

    /// <summary>生效后（或不用改时）的描述；失败为 <see langword="null"/>。</summary>
    public ShellDescriptor? Descriptor { get; init; }
}

/// <summary>
/// 改站点描述并重建 Shell 的几种操作（启用 / 停用插件、切换主题），REST 与后台页面共用：新描述先构建，成功才切换并保存，
/// 失败时旧 Shell 照常、描述不动（阶段 5 的「失败即回滚」）。请求作用域；在当前 Shell 里调用，调用返回时新 Shell 已生效。
/// </summary>
public sealed class ShellChanges(ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, IPluginCatalog catalog, IThemeCatalog themes)
{
    /// <summary>启用插件（装了多个版本时取目录里的第一个）。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> EnablePluginAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = context.Descriptor;
        if (descriptor.Plugins.Any(p => p.Id == id))
        {
            return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
        }

        var candidates = catalog.Find(id);
        if (candidates.Count == 0)
        {
            return new ShellChangeResult(ShellChangeKind.NotFound, descriptor.Version, $"插件 {id} 没有安装");
        }

        var plugins = descriptor.Plugins.ToList();
        plugins.Add(new PluginRef(id, candidates[0].Version));
        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, cancellationToken);
    }

    /// <summary>停用插件；还有已启用的插件依赖它时，<paramref name="withDependents"/> 为假则挡住并列出它们，为真则一并停用。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="withDependents">一并停用依赖它的插件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> DisablePluginAsync(string id, bool withDependents, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = context.Descriptor;
        if (!descriptor.Plugins.Any(p => p.Id == id))
        {
            return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
        }

        var dependents = PluginDependents.Of(catalog, descriptor, id);
        if (dependents.Count > 0 && !withDependents)
        {
            return new ShellChangeResult(ShellChangeKind.Blocked, descriptor.Version, $"停用 {id} 会让依赖它的插件启动失败：{string.Join("、", dependents)}", Dependents: dependents);
        }

        var plugins = descriptor.Plugins.Where(p => p.Id != id && !dependents.Contains(p.Id, StringComparer.Ordinal)).ToList();
        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, cancellationToken);
    }

    /// <summary>依赖某个插件的已启用插件。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>依赖者 ID。</returns>
    public IReadOnlyList<string> DependentsOf(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return PluginDependents.Of(catalog, context.Descriptor, id);
    }

    /// <summary>切换主题。</summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> ActivateThemeAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var descriptor = context.Descriptor;
        if (themes.Find(id) is null)
        {
            return new ShellChangeResult(ShellChangeKind.NotFound, descriptor.Version, $"主题 {id} 不存在");
        }

        if (descriptor.Theme == id)
        {
            return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
        }

        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Theme = id }, cancellationToken);
    }

    /// <summary>用一份新描述重建 Shell：成功才切换并保存；失败时旧 Shell 照常、描述不动。</summary>
    /// <param name="next">新描述（版本号已加一）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> ApplyAsync(ShellDescriptor next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(next);
        var result = await shells.ReloadAsync(next, cancellationToken);
        if (!result.Succeeded)
        {
            var error = result.Error!;
            return new ShellChangeResult(ShellChangeKind.BuildFailed, context.Descriptor.Version, error.Message, error.Step.ToString(), error.PluginId);
        }

        try
        {
            // 新 Shell 已生效，保存描述不能再被请求取消打断
            await store.SaveAsync(next, CancellationToken.None);
        }
        catch (ShellDescriptorConflictException exception)
        {
            return new ShellChangeResult(ShellChangeKind.Conflict, next.Version, exception.Message) { Descriptor = next };
        }

        return new ShellChangeResult(ShellChangeKind.Applied, next.Version) { Descriptor = next };
    }
}
