using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Packages;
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

    /// <summary>被挡住：还有已启用的插件依赖它（<see cref="ShellChangeResult.Dependents"/>），或当前主题链需要它（<see cref="ShellChangeResult.RequiredByTheme"/>）。</summary>
    Blocked,

    /// <summary>新 Shell 构建失败，站点描述未改动。</summary>
    BuildFailed,

    /// <summary>描述保存时版本冲突：候选未生效，本节点尝试接收存储里的较新描述，见 <see cref="ShellChangeResult.Descriptor"/>。</summary>
    Conflict,

    /// <summary>主题的要求没满足（父主题缺失、NetPress 版本不够、必需插件没装或版本不符，见 <see cref="ShellChangeResult.Missing"/>），站点描述未改动。</summary>
    Unmet,
}

/// <summary>一次 Shell 变更的结果。</summary>
/// <param name="Kind">种类。</param>
/// <param name="Version">生效（或当前）的描述版本。</param>
/// <param name="Message">说明（失败原因、冲突原因；启用主题时一并启用了插件也写在这里）。</param>
/// <param name="Step">构建失败在哪一步。</param>
/// <param name="PluginId">构建失败归因的插件。</param>
/// <param name="Dependents">被挡住时依赖它的插件。</param>
public sealed record ShellChangeResult(ShellChangeKind Kind, long Version, string? Message = null, string? Step = null, string? PluginId = null, IReadOnlyList<string>? Dependents = null)
{
    /// <summary>生效了（含不用改）。</summary>
    public bool Succeeded => Kind is ShellChangeKind.Applied or ShellChangeKind.Unchanged;

    /// <summary>生效后（或不用改时）的描述；失败为 <see langword="null"/>。</summary>
    public ShellDescriptor? Descriptor { get; init; }

    /// <summary><see cref="ShellChangeKind.Unmet"/> 时没满足的主题要求；其余为空。</summary>
    public IReadOnlyList<ThemeRequirementProblem> Missing { get; init; } = [];

    /// <summary>启用主题时随它一并启用的插件（主题 <c>requires.plugins</c> 要的、已装而没启用的）；没有为空。</summary>
    public IReadOnlyList<PluginRef> AutoEnabled { get; init; } = [];

    /// <summary>停用插件被挡住是因为当前主题链要它时，提出要求的主题 ID；其余为 <see langword="null"/>。</summary>
    public string? RequiredByTheme { get; init; }
}

/// <summary>
/// 改站点描述并重建 Shell 的几种操作（启用 / 停用插件、批量启停、切换主题），REST 与后台页面共用：
/// 在 <see cref="SiteMutationLock"/> 保护下先对目标插件/主题做锁内定向同步、读取持久化权威站点描述并校验构建，再保存描述并原子切换；
/// 失败时旧 Shell 照常、描述不动（阶段 5 的「失败即回滚」，见 <see cref="ShellSwitch"/>）。请求作用域；在当前 Shell 里调用，调用返回时新 Shell 已生效。
/// </summary>
public sealed class ShellChanges
{
    private const int MaxThemeChainDepth = 16;

    private readonly ShellHost _shells;
    private readonly IShellDescriptorStore _store;
    private readonly IPluginCatalog _catalog;
    private readonly IThemeCatalog _themes;
    private readonly IPackageSynchronizer? _themePackages;
    private readonly SiteMutationLock? _mutationLock;
    private readonly IReadOnlyList<ILockedPackageSynchronizer> _lockedSynchronizers;

    /// <summary>创建站点变更协调器（兼容既有 5 参签名）。</summary>
    /// <param name="shells">Shell 管理器。</param>
    /// <param name="store">描述存储。</param>
    /// <param name="catalog">插件目录。</param>
    /// <param name="themes">主题目录。</param>
    /// <param name="themePackages">主题包同步器（宿主里的主题安装器）；切主题时找不到就先同步一次再找。</param>
    public ShellChanges(
        ShellHost shells,
        IShellDescriptorStore store,
        IPluginCatalog catalog,
        IThemeCatalog themes,
        IPackageSynchronizer? themePackages = null)
        : this(shells, store, catalog, themes, themePackages, mutationLock: null, synchronizers: null)
    {
    }

    /// <summary>创建站点变更协调器并接入单站点写锁与全部包同步器。</summary>
    /// <param name="shells">Shell 管理器。</param>
    /// <param name="store">描述存储。</param>
    /// <param name="catalog">插件目录。</param>
    /// <param name="themes">主题目录。</param>
    /// <param name="themePackages">主题包同步器。</param>
    /// <param name="mutationLock">单站点写锁协调器。</param>
    /// <param name="synchronizers">宿主登记的全部包同步器。</param>
    [ActivatorUtilitiesConstructor]
    public ShellChanges(
        ShellHost shells,
        IShellDescriptorStore store,
        IPluginCatalog catalog,
        IThemeCatalog themes,
        IPackageSynchronizer? themePackages,
        SiteMutationLock? mutationLock,
        IEnumerable<IPackageSynchronizer>? synchronizers = null)
    {
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(themes);
        _shells = shells;
        _store = store;
        _catalog = catalog;
        _themes = themes;
        _themePackages = themePackages;
        _mutationLock = mutationLock;

        var ordered = new List<ILockedPackageSynchronizer>();
        foreach (var sync in (synchronizers ?? []).OrderBy(static s => s is IPluginInstaller ? 0 : 1))
        {
            if (sync is ILockedPackageSynchronizer locked && !ordered.Any(existing => ReferenceEquals(existing, locked)))
            {
                ordered.Add(locked);
            }
        }

        if (themePackages is ILockedPackageSynchronizer themeLocked
            && !ordered.Any(existing => ReferenceEquals(existing, themeLocked)))
        {
            ordered.Add(themeLocked);
        }

        _lockedSynchronizers = ordered;
    }

    /// <summary>当前生效的权威站点描述：优先读取持久化存储，尚未落库时回落到安全模式目标或当前运行时描述。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标站点描述。</returns>
    public async Task<ShellDescriptor> EffectiveDescriptorAsync(CancellationToken cancellationToken = default) =>
        await _store.LoadAsync(cancellationToken) ?? FallbackDescriptor;

    private ShellDescriptor FallbackDescriptor =>
        _shells.Current.IsSafeMode ? _shells.SafeMode?.Requested ?? _shells.Current.Descriptor : _shells.Current.Descriptor;

    private ShellDescriptor EffectiveDescriptor => FallbackDescriptor;

    /// <summary>启用插件（持写锁并在锁内定向同步该插件，避免启用已被其他节点卸载的本地幽灵包）。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellChangeResult> EnablePluginAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return EnablePluginsCoreAsync([id], singleTarget: true, cancellationToken);
    }

    /// <summary>批量启用多个插件：在单次站点写锁保护下定向同步目标包并合并提交一次 Shell 变更。</summary>
    /// <param name="ids">插件 ID 列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；无任何可新增启用的插件时返回 <see cref="ShellChangeKind.Unchanged"/>。</returns>
    public Task<ShellChangeResult> EnablePluginsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return EnablePluginsCoreAsync(ids, singleTarget: false, cancellationToken);
    }

    private Task<ShellChangeResult> EnablePluginsCoreAsync(IReadOnlyList<string> ids, bool singleTarget, CancellationToken cancellationToken)
    {
        var distinct = ids.Where(static i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.Ordinal).ToArray();
        return ExecuteMutationAsync(
            singleTarget ? "plugin-enable" : "plugin-bulk-enable",
            async (lease, ct) =>
            {
                var sync = await SyncPluginsLockedAsync(lease, distinct, ct);
                if (!sync.Succeeded)
                {
                    var latest = await EffectiveDescriptorAsync(ct);
                    return new ShellChangeResult(ShellChangeKind.Conflict, latest.Version, $"启用前同步插件包失败：{sync.Error}");
                }

                await _catalog.RefreshAsync(ct);
                var descriptor = await EffectiveDescriptorAsync(ct);
                if (singleTarget)
                {
                    var id = distinct[0];
                    if (descriptor.Plugins.Any(p => p.Id == id))
                    {
                        return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
                    }

                    var candidates = FilterPluginCandidates(_catalog.Find(id), sync.RemovedIds);
                    if (candidates.Count == 0)
                    {
                        return new ShellChangeResult(ShellChangeKind.NotFound, descriptor.Version, $"插件 {id} 没有安装");
                    }

                    var singleNext = descriptor.Plugins.ToList();
                    singleNext.Add(new PluginRef(id, candidates[0].Version));
                    return await ApplyLockedAsync(descriptor with { Version = descriptor.Version + 1, Plugins = singleNext }, ct);
                }

                var plugins = descriptor.Plugins.ToList();
                var added = false;
                foreach (var pluginId in distinct)
                {
                    if (plugins.Any(p => p.Id == pluginId))
                    {
                        continue;
                    }

                    var candidates = FilterPluginCandidates(_catalog.Find(pluginId), sync.RemovedIds);
                    if (candidates.Count > 0)
                    {
                        plugins.Add(new PluginRef(pluginId, candidates[0].Version));
                        added = true;
                    }
                }

                if (!added)
                {
                    return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
                }

                return await ApplyLockedAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, ct);
            },
            cancellationToken);
    }

    /// <summary>
    /// 停用插件；还有已启用的插件依赖它时，<paramref name="withDependents"/> 为假则挡住并列出它们，为真则一并停用。
    /// 当前主题链（<c>requires.plugins</c>）要的插件不能停用（一并停用的依赖者也算），先切换主题。
    /// </summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="withDependents">一并停用依赖它的插件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellChangeResult> DisablePluginAsync(string id, bool withDependents, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return ExecuteMutationAsync(
            "plugin-disable",
            async (lease, ct) =>
            {
                var descriptor = await EffectiveDescriptorAsync(ct);
                if (!descriptor.Plugins.Any(p => p.Id == id))
                {
                    return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
                }

                if (descriptor.Theme is { Length: > 0 } activeTheme)
                {
                    var chainSync = await SyncThemeChainLockedAsync(lease, activeTheme, ct);
                    if (!chainSync.Succeeded)
                    {
                        return new ShellChangeResult(ShellChangeKind.Conflict, descriptor.Version, $"同步当前主题链失败：{chainSync.Error}");
                    }
                }

                await _catalog.RefreshAsync(ct);
                descriptor = await EffectiveDescriptorAsync(ct);
                if (!descriptor.Plugins.Any(p => p.Id == id))
                {
                    return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
                }

                var dependents = PluginDependents.Of(_catalog, descriptor, id);
                var removing = withDependents ? [id, .. dependents] : new List<string> { id };
                if (BlockedByTheme(descriptor, removing) is { } blocked)
                {
                    return blocked;
                }

                if (dependents.Count > 0 && !withDependents)
                {
                    return new ShellChangeResult(ShellChangeKind.Blocked, descriptor.Version, $"停用 {id} 会让依赖它的插件启动失败：{string.Join("、", dependents)}", Dependents: dependents);
                }

                var plugins = descriptor.Plugins.Where(p => !removing.Contains(p.Id, StringComparer.Ordinal)).ToList();
                return await ApplyLockedAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, ct);
            },
            cancellationToken);
    }

    /// <summary>批量停用多个插件：在写锁内复核当前主题链与跨插件依赖，并合并提交一次 Shell 变更。</summary>
    /// <param name="ids">插件 ID 列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；被依赖或当前主题阻挡时返回 <see cref="ShellChangeKind.Blocked"/>，无变化返回 <see cref="ShellChangeKind.Unchanged"/>。</returns>
    public Task<ShellChangeResult> DisablePluginsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var distinct = ids.Where(static i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.Ordinal).ToArray();
        return ExecuteMutationAsync(
            "plugin-bulk-disable",
            async (lease, ct) =>
            {
                var descriptor = await EffectiveDescriptorAsync(ct);
                if (descriptor.Theme is { Length: > 0 } activeTheme)
                {
                    var chainSync = await SyncThemeChainLockedAsync(lease, activeTheme, ct);
                    if (!chainSync.Succeeded)
                    {
                        return new ShellChangeResult(ShellChangeKind.Conflict, descriptor.Version, $"同步当前主题链失败：{chainSync.Error}");
                    }
                }

                await _catalog.RefreshAsync(ct);
                descriptor = await EffectiveDescriptorAsync(ct);

                var selected = distinct.Where(id => descriptor.Plugins.Any(p => p.Id == id)).ToArray();
                if (selected.Length == 0)
                {
                    return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
                }

                if (BlockedByTheme(descriptor, selected) is { } required)
                {
                    return required;
                }

                var blocked = selected
                    .SelectMany(pluginId => PluginDependents.Of(_catalog, descriptor, pluginId))
                    .Where(d => !selected.Contains(d, StringComparer.Ordinal))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (blocked.Count > 0)
                {
                    return new ShellChangeResult(
                        ShellChangeKind.Blocked,
                        descriptor.Version,
                        $"停用选中的插件会让以下已启用插件启动失败：{string.Join("、", blocked)}",
                        Dependents: blocked);
                }

                var plugins = descriptor.Plugins.Where(p => !selected.Contains(p.Id, StringComparer.Ordinal)).ToList();
                return await ApplyLockedAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, ct);
            },
            cancellationToken);
    }

    /// <summary>依赖某个插件的已启用插件。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>依赖者 ID。</returns>
    public IReadOnlyList<string> DependentsOf(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return PluginDependents.Of(_catalog, EffectiveDescriptor, id);
    }

    /// <summary>
    /// 要停用的插件里有当前主题链（<c>requires.plugins</c>）要的：返回挡住的结果（<see cref="ShellChangeKind.Blocked"/>，带 <see cref="ShellChangeResult.RequiredByTheme"/>），
    /// 没有为 <see langword="null"/>。<see cref="DisablePluginAsync"/> 与后台的批量停用共用。
    /// </summary>
    /// <param name="removing">要停用的插件 ID。</param>
    /// <returns>挡住的结果，或 <see langword="null"/>。</returns>
    public ShellChangeResult? BlockedByTheme(IEnumerable<string> removing) =>
        BlockedByTheme(EffectiveDescriptor, removing);

    /// <summary>按指定站点描述检查待停用插件是否被其主题链要求。</summary>
    /// <param name="descriptor">站点描述。</param>
    /// <param name="removing">要停用的插件 ID。</param>
    /// <returns>挡住的结果，或 <see langword="null"/>。</returns>
    public ShellChangeResult? BlockedByTheme(ShellDescriptor descriptor, IEnumerable<string> removing)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(removing);
        if (descriptor.Theme is not { Length: > 0 } activeTheme)
        {
            return null;
        }

        var required = ThemeRequirementResolver.RequiredPluginsOf(activeTheme, _themes);
        foreach (var pluginId in removing)
        {
            if (required.TryGetValue(pluginId, out var declaredBy))
            {
                return new ShellChangeResult(ShellChangeKind.Blocked, descriptor.Version, RequiredMessage(pluginId, declaredBy, activeTheme), Dependents: []) { RequiredByTheme = declaredBy.Id };
            }
        }

        return null;
    }

    /// <summary>切换主题，主题要的插件装着而没启用的一并启用（受信的调用方：命令行、测试；HTTP 端点用带 <c>enablePlugins</c> 的重载按 <c>site:plugins</c> 传）。</summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellChangeResult> ActivateThemeAsync(string id, CancellationToken cancellationToken = default) =>
        ActivateThemeAsync(id, enablePlugins: true, cancellationToken);

    /// <summary>
    /// 切换主题：在站点写锁内逐层同步主题父链与主题链要求的插件，防止多节点激活已被卸载的本地幽灵副本或读到过时父链；
    /// 核对主题链的要求——父主题缺失、NetPress 版本不够、必需插件没装或版本不符时结果为 <see cref="ShellChangeKind.Unmet"/>（不切）；
    /// 必需插件装着而没启用的，<paramref name="enablePlugins"/> 时随主题一并启用（<see cref="ShellChangeResult.AutoEnabled"/>），否则也算没满足（<c>plugin-inactive</c>）。
    /// </summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="enablePlugins">能不能随主题启用插件：启用插件等于执行它的代码，调用方在用户没有 <c>site:plugins</c> 时传 <see langword="false"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellChangeResult> ActivateThemeAsync(string id, bool enablePlugins, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return ExecuteMutationAsync(
            "theme-activate",
            async (lease, ct) =>
            {
                var descriptor = await EffectiveDescriptorAsync(ct);

                // 旧 5 参测试路径没有锁内同步器，沿用外层 IPackageSynchronizer 全量兜底逻辑。
                if (lease is null && _themes.Find(id) is null && _themePackages is not null)
                {
                    try
                    {
                        await _themePackages.SyncAsync(ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        ShellLog.PackageSyncFailed(_shells.Logger, _themePackages.GetType().Name, ex.Message);
                    }
                }

                var themeSync = await SyncThemeChainLockedAsync(lease, id, ct);
                if (!themeSync.Succeeded)
                {
                    return new ShellChangeResult(ShellChangeKind.Conflict, descriptor.Version, $"同步主题包失败：{themeSync.Error}");
                }

                var effectiveThemes = themeSync.RemovedIds.Count == 0
                    ? _themes
                    : new FilteringThemeCatalog(_themes, themeSync.RemovedIds);
                var manifest = effectiveThemes.Find(id);
                if (manifest is null)
                {
                    return new ShellChangeResult(ShellChangeKind.NotFound, descriptor.Version, $"主题 {id} 不存在");
                }

                var requiredPluginIds = ThemeRequirementResolver.RequiredPluginsOf(id, effectiveThemes).Keys.ToArray();
                var pluginSync = await SyncPluginsLockedAsync(lease, requiredPluginIds, ct);
                if (!pluginSync.Succeeded)
                {
                    return new ShellChangeResult(ShellChangeKind.Conflict, descriptor.Version, $"同步主题所需插件失败：{pluginSync.Error}");
                }

                await _catalog.RefreshAsync(ct);
                descriptor = await EffectiveDescriptorAsync(ct);
                var effectivePlugins = pluginSync.RemovedIds.Count == 0
                    ? _catalog
                    : new FilteringPluginCatalog(_catalog, pluginSync.RemovedIds);

                var resolution = ThemeRequirementResolver.Resolve(descriptor, id, effectiveThemes, effectivePlugins, enablePlugins);
                if (descriptor.Theme == id && (!resolution.Satisfied || resolution.AutoEnabled.Count == 0))
                {
                    return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
                }

                var name = string.IsNullOrWhiteSpace(manifest.Name) ? id : manifest.Name;
                if (!resolution.Satisfied)
                {
                    return new ShellChangeResult(ShellChangeKind.Unmet, descriptor.Version, $"无法启用主题「{name}」：{string.Concat(resolution.Missing.Select(static m => m.Message))}") { Missing = resolution.Missing };
                }

                var result = await ApplyLockedAsync(resolution.Next, ct);
                if (result.Kind != ShellChangeKind.Applied || resolution.AutoEnabled.Count == 0)
                {
                    return result;
                }

                return result with
                {
                    Message = $"已一并启用主题「{name}」所需的插件：{string.Join("、", resolution.AutoEnabled.Select(static p => p.Id))}。",
                    AutoEnabled = resolution.AutoEnabled,
                };
            },
            cancellationToken);
    }

    /// <summary>用一份新描述重建 Shell：在站点写锁内同步目标引用后构建、保存再切换；失败时旧 Shell 照常（见 <see cref="ShellSwitch.ApplyAsync"/>）。</summary>
    /// <param name="next">新描述（版本号已加一）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellChangeResult> ApplyAsync(ShellDescriptor next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(next);
        return ExecuteMutationAsync(
            "shell-apply",
            async (lease, ct) =>
            {
                if (next.Theme is { Length: > 0 } targetTheme)
                {
                    var themeSync = await SyncThemeChainLockedAsync(lease, targetTheme, ct);
                    if (!themeSync.Succeeded)
                    {
                        var latest = await EffectiveDescriptorAsync(ct);
                        return new ShellChangeResult(ShellChangeKind.Conflict, latest.Version, $"同步目标主题链失败：{themeSync.Error}");
                    }
                }

                var pluginIds = next.Plugins.Select(static p => p.Id).Distinct(StringComparer.Ordinal).ToArray();
                var pluginSync = await SyncPluginsLockedAsync(lease, pluginIds, ct);
                if (!pluginSync.Succeeded)
                {
                    var latest = await EffectiveDescriptorAsync(ct);
                    return new ShellChangeResult(ShellChangeKind.Conflict, latest.Version, $"同步目标插件包失败：{pluginSync.Error}");
                }

                await _catalog.RefreshAsync(ct);
                if (pluginSync.RemovedIds.Count > 0)
                {
                    foreach (var removedId in pluginSync.RemovedIds)
                    {
                        if (next.Plugins.Any(p => p.Id == removedId) && !_catalog.Find(removedId).Any(static d => d.Origin != PluginOrigin.Installed))
                        {
                            var serving = _shells.IsReady ? _shells.Current.Descriptor.Version : next.Version - 1;
                            return new ShellChangeResult(ShellChangeKind.BuildFailed, serving, $"插件 {removedId} 已被其他节点卸载。", nameof(ShellBuildStep.Resolve), removedId);
                        }
                    }
                }

                return await ApplyLockedAsync(next, ct);
            },
            cancellationToken);
    }

    private Task<ShellChangeResult> ApplyLockedAsync(ShellDescriptor next, CancellationToken cancellationToken) =>
        ShellSwitch.ApplyAsync(_shells, _store, next, cancellationToken);

    private Task<T> ExecuteMutationAsync<T>(string operation, Func<SiteMutationLease?, CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        _mutationLock is null
            ? action(null, cancellationToken)
            : _mutationLock.ExecuteAsync(operation, (lease, ct) => action(lease, ct), cancellationToken);

    private async Task<SyncCheckOutcome> SyncPluginsLockedAsync(SiteMutationLease? lease, string[] pluginIds, CancellationToken cancellationToken)
    {
        if (lease is null || pluginIds.Length == 0)
        {
            return SyncCheckOutcome.Success;
        }

        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sync in _lockedSynchronizers.OfType<IPluginInstaller>())
        {
            if (sync is not ILockedPackageSynchronizer locked)
            {
                continue;
            }

            var result = await locked.SyncLockedAsync(lease, pluginIds, cancellationToken);
            if (!result.Succeeded)
            {
                return SyncCheckOutcome.Fail(result.StoreError ?? $"插件包同步失败：{string.Join("、", result.FailedIds)}");
            }

            removed.UnionWith(result.RemovedIds);
        }

        return new SyncCheckOutcome(true, removed, null);
    }

    private async Task<SyncCheckOutcome> SyncThemeChainLockedAsync(SiteMutationLease? lease, string startThemeId, CancellationToken cancellationToken)
    {
        if (lease is null)
        {
            return SyncCheckOutcome.Success;
        }

        var themeSynchronizers = _lockedSynchronizers.Where(static s => s is not IPluginInstaller).ToArray();
        if (themeSynchronizers.Length == 0)
        {
            return SyncCheckOutcome.Success;
        }

        var removed = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = startThemeId;
        for (var depth = 0; depth < MaxThemeChainDepth && !string.IsNullOrWhiteSpace(currentId) && visited.Add(currentId); depth++)
        {
            foreach (var sync in themeSynchronizers)
            {
                var result = await sync.SyncLockedAsync(lease, [currentId], cancellationToken);
                if (!result.Succeeded)
                {
                    return SyncCheckOutcome.Fail(result.StoreError ?? $"主题包同步失败：{string.Join("、", result.FailedIds)}");
                }

                removed.UnionWith(result.RemovedIds);
            }

            if (removed.Contains(currentId))
            {
                break;
            }

            var manifest = _themes.Find(currentId);
            if (manifest?.Parent is not { Length: > 0 } parentId)
            {
                break;
            }

            currentId = parentId;
        }

        return new SyncCheckOutcome(true, removed, null);
    }

    private static IReadOnlyList<PluginDescriptor> FilterPluginCandidates(IReadOnlyList<PluginDescriptor> candidates, HashSet<string> removedPluginIds)
    {
        if (removedPluginIds.Count == 0 || candidates.Count == 0)
        {
            return candidates;
        }

        return [.. candidates.Where(d => d.Origin != PluginOrigin.Installed || !removedPluginIds.Contains(d.Id))];
    }

    private string RequiredMessage(string pluginId, ThemeManifest declaredBy, string activeTheme)
    {
        var declaring = string.IsNullOrWhiteSpace(declaredBy.Name) ? declaredBy.Id : declaredBy.Name;
        if (declaredBy.Id == activeTheme)
        {
            return $"当前主题「{declaring}」需要插件 {pluginId}，切换到别的主题之前不能停用它";
        }

        var active = _themes.Find(activeTheme) is { } manifest && !string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Name : activeTheme;
        return $"当前主题「{active}」的父主题「{declaring}」需要插件 {pluginId}，切换到别的主题之前不能停用它";
    }

    private readonly record struct SyncCheckOutcome(bool Succeeded, HashSet<string> RemovedIds, string? Error)
    {
        public static readonly SyncCheckOutcome Success = new(true, new HashSet<string>(StringComparer.Ordinal), null);

        public static SyncCheckOutcome Fail(string error) => new(false, new HashSet<string>(StringComparer.Ordinal), error);
    }

    private sealed class FilteringPluginCatalog(IPluginCatalog inner, HashSet<string> removedInstalledIds) : IPluginCatalog
    {
        public IReadOnlyList<PluginDescriptor> Plugins =>
            [.. inner.Plugins.Where(d => d.Origin != PluginOrigin.Installed || !removedInstalledIds.Contains(d.Id))];

        public IReadOnlyList<PluginDiscoveryProblem> Problems => inner.Problems;

        public Task RefreshAsync(CancellationToken cancellationToken = default) => inner.RefreshAsync(cancellationToken);

        public IReadOnlyList<PluginDescriptor> Find(string id) =>
            FilterPluginCandidates(inner.Find(id), removedInstalledIds);
    }

    private sealed class FilteringThemeCatalog(IThemeCatalog inner, HashSet<string> removedIds) : IThemeCatalog
    {
        public IReadOnlyList<ThemeManifest> List() =>
            [.. inner.List().Where(m => !removedIds.Contains(m.Id))];

        public ThemeManifest? Find(string id) =>
            removedIds.Contains(id) ? null : inner.Find(id);
    }
}
