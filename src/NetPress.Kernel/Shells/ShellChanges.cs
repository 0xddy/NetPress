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
/// 改站点描述并重建 Shell 的几种操作（启用 / 停用插件、切换主题），REST 与后台页面共用：新描述先构建并保存，成功才切换，
/// 失败时旧 Shell 照常、描述不动（阶段 5 的「失败即回滚」，见 <see cref="ShellSwitch"/>）。请求作用域；在当前 Shell 里调用，调用返回时新 Shell 已生效。
/// 切主题时核对主题的 <c>requires.*</c>（<see cref="ThemeRequirementResolver"/>）：没满足就不切，要的插件已装就一并启用；停用插件时挡住当前主题链要的插件。
/// </summary>
/// <param name="shells">Shell 管理器。</param>
/// <param name="store">描述存储。</param>
/// <param name="catalog">插件目录。</param>
/// <param name="themes">主题目录。</param>
/// <param name="themePackages">主题包同步器（宿主里的主题安装器）；切主题时找不到就先同步一次再找（主题在别的节点装的）。</param>
public sealed class ShellChanges(ShellHost shells, IShellDescriptorStore store, IPluginCatalog catalog, IThemeCatalog themes, IPackageSynchronizer? themePackages = null)
{
    /// <summary>当前生效的站点描述；安全模式下优先读取持久化的目标描述，避免基于降级副本覆盖原插件与主题列表。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标站点描述。</returns>
    public async Task<ShellDescriptor> EffectiveDescriptorAsync(CancellationToken cancellationToken = default) =>
        shells.Current.IsSafeMode
            ? await store.LoadAsync(cancellationToken) ?? shells.SafeMode?.Requested ?? shells.Current.Descriptor
            : shells.Current.Descriptor;

    private ShellDescriptor EffectiveDescriptor =>
        shells.Current.IsSafeMode ? shells.SafeMode?.Requested ?? shells.Current.Descriptor : shells.Current.Descriptor;

    /// <summary>启用插件（装了多个版本时取目录里的第一个）。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> EnablePluginAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = await EffectiveDescriptorAsync(cancellationToken);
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

    /// <summary>
    /// 停用插件；还有已启用的插件依赖它时，<paramref name="withDependents"/> 为假则挡住并列出它们，为真则一并停用。
    /// 当前主题链（<c>requires.plugins</c>）要的插件不能停用（一并停用的依赖者也算），先切换主题。
    /// </summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="withDependents">一并停用依赖它的插件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> DisablePluginAsync(string id, bool withDependents, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = await EffectiveDescriptorAsync(cancellationToken);
        if (!descriptor.Plugins.Any(p => p.Id == id))
        {
            return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
        }

        var dependents = PluginDependents.Of(catalog, descriptor, id);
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
        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, cancellationToken);
    }

    /// <summary>依赖某个插件的已启用插件。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>依赖者 ID。</returns>
    public IReadOnlyList<string> DependentsOf(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return PluginDependents.Of(catalog, EffectiveDescriptor, id);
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

        var required = ThemeRequirementResolver.RequiredPluginsOf(activeTheme, themes);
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
    /// 切换主题：找不到时（有主题包同步器）先同步一次再找；核对主题链的要求——父主题缺失、NetPress 版本不够、必需插件没装或版本不符时
    /// 结果是 <see cref="ShellChangeKind.Unmet"/>（不切）；必需插件装着而没启用的，<paramref name="enablePlugins"/> 时随主题一并启用（<see cref="ShellChangeResult.AutoEnabled"/>），
    /// 否则也算没满足（<c>plugin-inactive</c>）。
    /// </summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="enablePlugins">能不能随主题启用插件：启用插件等于执行它的代码，调用方在用户没有 <c>site:plugins</c> 时传 <see langword="false"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ShellChangeResult> ActivateThemeAsync(string id, bool enablePlugins, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var descriptor = await EffectiveDescriptorAsync(cancellationToken);
        var manifest = themes.Find(id);
        if (manifest is null && themePackages is not null)
        {
            // 多实例：主题可能是在别的节点装的，本节点还没同步（只装不启用不改描述，轮询不会触发同步）
            try
            {
                await themePackages.SyncAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShellLog.PackageSyncFailed(shells.Logger, themePackages.GetType().Name, ex.Message);
            }

            manifest = themes.Find(id);
        }

        if (manifest is null)
        {
            return new ShellChangeResult(ShellChangeKind.NotFound, descriptor.Version, $"主题 {id} 不存在");
        }

        await catalog.RefreshAsync(cancellationToken);
        var resolution = ThemeRequirementResolver.Resolve(descriptor, id, themes, catalog, enablePlugins);
        if (descriptor.Theme == id && (!resolution.Satisfied || resolution.AutoEnabled.Count == 0))
        {
            return new ShellChangeResult(ShellChangeKind.Unchanged, descriptor.Version) { Descriptor = descriptor };
        }

        var name = string.IsNullOrWhiteSpace(manifest.Name) ? id : manifest.Name;
        if (!resolution.Satisfied)
        {
            return new ShellChangeResult(ShellChangeKind.Unmet, descriptor.Version, $"无法启用主题「{name}」：{string.Concat(resolution.Missing.Select(static m => m.Message))}") { Missing = resolution.Missing };
        }

        var result = await ApplyAsync(resolution.Next, cancellationToken);
        if (result.Kind != ShellChangeKind.Applied || resolution.AutoEnabled.Count == 0)
        {
            return result;
        }

        return result with
        {
            Message = $"已一并启用主题「{name}」所需的插件：{string.Join("、", resolution.AutoEnabled.Select(static p => p.Id))}。",
            AutoEnabled = resolution.AutoEnabled,
        };
    }

    /// <summary>用一份新描述重建 Shell：构建成功后先保存再切换；失败时旧 Shell 照常（见 <see cref="ShellSwitch.ApplyAsync"/>）。</summary>
    /// <param name="next">新描述（版本号已加一）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellChangeResult> ApplyAsync(ShellDescriptor next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(next);
        return ShellSwitch.ApplyAsync(shells, store, next, cancellationToken);
    }

    private string RequiredMessage(string pluginId, ThemeManifest declaredBy, string activeTheme)
    {
        var declaring = string.IsNullOrWhiteSpace(declaredBy.Name) ? declaredBy.Id : declaredBy.Name;
        if (declaredBy.Id == activeTheme)
        {
            return $"当前主题「{declaring}」需要插件 {pluginId}，切换到别的主题之前不能停用它";
        }

        var active = themes.Find(activeTheme) is { } manifest && !string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Name : activeTheme;
        return $"当前主题「{active}」的父主题「{declaring}」需要插件 {pluginId}，切换到别的主题之前不能停用它";
    }
}
