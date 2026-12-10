using System.CommandLine;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Shells;
using NetPress.Themes;
using NuGet.Versioning;

namespace NetPress.Cli.Commands;

/// <summary>
/// <c>netpress plugin list / enable / disable</c>，加上包管理的 <c>install / uninstall / search / installed / sources</c>（见 <see cref="PluginInstallCommands"/>）
/// 与更新熔断的 <c>updates / update / rollback / resume / suspend / auto-update</c>（见 <see cref="PluginUpdateCommands"/>）。
/// 启停 = 用新描述构建候选 Shell 校验（失败就报出步骤与插件），
/// 成功后把描述写库（版本号 +1）；运行中的宿主按版本号轮询重建，不重启进程。
/// </summary>
internal static class PluginCommands
{
    public static Command Create(CommandContext context)
    {
        var plugin = new Command("plugin", "插件管理");
        plugin.Subcommands.Add(List(context));
        plugin.Subcommands.Add(Toggle(context, enable: true));
        plugin.Subcommands.Add(Toggle(context, enable: false));
        plugin.Subcommands.Add(PluginInstallCommands.Install(context));
        plugin.Subcommands.Add(PluginInstallCommands.Uninstall(context));
        plugin.Subcommands.Add(PluginInstallCommands.Search(context));
        plugin.Subcommands.Add(PluginInstallCommands.Installed(context));
        plugin.Subcommands.Add(PluginInstallCommands.Sources(context));
        plugin.Subcommands.Add(PluginInstallCommands.ClaimSource(context));
        plugin.Subcommands.Add(PluginUpdateCommands.Updates(context));
        plugin.Subcommands.Add(PluginUpdateCommands.Update(context));
        plugin.Subcommands.Add(PluginUpdateCommands.Rollback(context));
        plugin.Subcommands.Add(PluginUpdateCommands.RestoreBundled(context));
        plugin.Subcommands.Add(PluginUpdateCommands.Resume(context));
        plugin.Subcommands.Add(PluginUpdateCommands.Suspend(context));
        plugin.Subcommands.Add(PluginUpdateCommands.AutoUpdate(context));
        return plugin;
    }

    /// <summary>启用插件：持站点写锁定向同步后写进站点描述，构建候选 Shell 校验后保存。<c>plugin enable</c> 与 <c>plugin install --enable</c> 共用。</summary>
    /// <param name="runtime">运行时。</param>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">要启用的版本；空为目录里的第一个（开发目录优先）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>退出码。</returns>
    public static Task<int> EnableAsync(CliRuntime runtime, string pluginId, SemanticVersion? version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return runtime.MutationLock.ExecuteAsync(
            "cli-plugin-enable",
            async (lease, ct) =>
            {
                var sync = await runtime.SyncPluginsLockedAsync(lease, [pluginId], ct);
                if (!sync.Succeeded)
                {
                    await runtime.Error.WriteLineAsync(sync.Error ?? $"同步插件 {pluginId} 失败。");
                    return CliApp.Failed;
                }

                await runtime.Catalog.RefreshAsync(ct);
                var (descriptor, _) = await runtime.CurrentDescriptorAsync(ct);
                if (descriptor.Plugins.Any(p => p.Id == pluginId))
                {
                    await runtime.Output.WriteLineAsync($"插件 {pluginId} 已经是启用状态。");
                    return CliApp.Ok;
                }

                var candidates = runtime.Catalog.Find(pluginId);
                if (sync.RemovedIds.Contains(pluginId))
                {
                    candidates = [.. candidates.Where(static d => d.Origin != PluginOrigin.Installed)];
                }

                if (candidates.Count == 0)
                {
                    await runtime.Error.WriteLineAsync($"插件 {pluginId} 不在目录中（内置模块、随附插件、已安装的包 Plugins:InstallDirectory 与 Plugins:DevPaths）。");
                    return CliApp.Failed;
                }

                if (version is not null && !candidates.Any(c => c.Version == version))
                {
                    await runtime.Error.WriteLineAsync($"插件 {pluginId} 没有 {version.ToNormalizedString()} 这个版本（目录里有 {string.Join("、", candidates.Select(static c => c.Version.ToNormalizedString()))}）。");
                    return CliApp.Failed;
                }

                var plugins = descriptor.Plugins.ToList();
                plugins.Add(new PluginRef(pluginId, version ?? candidates[0].Version));
                return await SaveAsync(runtime, descriptor, plugins, $"已启用 {pluginId}", ct);
            },
            cancellationToken);
    }

    private static Command List(CommandContext context)
    {
        var command = new Command("list", "列出可用插件与启用状态");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            await runtime.Catalog.RefreshAsync(cancellationToken);
            var (descriptor, stored) = await runtime.CurrentDescriptorAsync(cancellationToken);
            var enabled = new HashSet<PluginDescriptor>();
            foreach (var plugin in descriptor.Plugins)
            {
                var candidates = runtime.Catalog.Find(plugin.Id);
                if (candidates.Count > 0)
                {
                    enabled.Add(candidates.FirstOrDefault(p => p.Version == plugin.Version) ?? candidates[0]);
                }
            }
            await runtime.Output.WriteLineAsync(stored ? DescriptorTools.Summarize(descriptor) : "站点尚未安装，显示默认描述");
            foreach (var available in runtime.Catalog.Plugins.OrderBy(static p => p.Id, StringComparer.Ordinal))
            {
                var mark = enabled.Contains(available) ? "启用" : "停用";
                await runtime.Output.WriteLineAsync($"  [{mark}] {available.Id} {available.Version} ({available.Origin}) {available.Manifest.Name}");
            }

            foreach (var missing in descriptor.Plugins.Where(p => runtime.Catalog.Find(p.Id).Count == 0))
            {
                await runtime.Output.WriteLineAsync($"  [缺失] {missing.Id} {missing.Version}：描述里启用了，但目录里没有");
            }

            foreach (var problem in runtime.Catalog.Problems)
            {
                await runtime.Output.WriteLineAsync($"  [问题] {problem.Path}：{problem.Message}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command Toggle(CommandContext context, bool enable)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var withDependents = new Option<bool>("--with-dependents") { Description = "把依赖它的已启用插件一并停用（不加就只提示并退出）" };
        var command = new Command(enable ? "enable" : "disable", enable ? "启用插件（重建 Shell，不重启进程）" : "停用插件（重建 Shell，不重启进程）");
        command.Arguments.Add(id);
        if (!enable)
        {
            command.Options.Add(withDependents);
        }

        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            return enable
                ? await EnableAsync(runtime, pluginId, null, cancellationToken)
                : await DisableAsync(runtime, pluginId, parse.GetValue(withDependents), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// 停用插件：依赖它的已启用插件要么一并停用，要么拒绝（否则下次构建会在 Resolve 步失败）；
    /// 当前主题链（<c>requires.plugins</c>）要的插件不能停用（一并停用的依赖者也算），同后台与 REST。
    /// </summary>
    private static Task<int> DisableAsync(CliRuntime runtime, string pluginId, bool withDependents, CancellationToken cancellationToken) =>
        runtime.MutationLock.ExecuteAsync(
            "cli-plugin-disable",
            async (lease, ct) =>
            {
                var (descriptor, _) = await runtime.CurrentDescriptorAsync(ct);
                if (!descriptor.Plugins.Any(p => p.Id == pluginId))
                {
                    await runtime.Output.WriteLineAsync($"插件 {pluginId} 本来就没有启用。");
                    return CliApp.Ok;
                }

                if (descriptor.Theme is { Length: > 0 } currentTheme)
                {
                    var chainSync = await runtime.SyncThemeChainLockedAsync(lease, currentTheme, ct);
                    if (!chainSync.Succeeded)
                    {
                        await runtime.Error.WriteLineAsync(chainSync.Error ?? $"同步当前主题 {currentTheme} 失败。");
                        return CliApp.Failed;
                    }
                }

                await runtime.Catalog.RefreshAsync(ct);
                (descriptor, _) = await runtime.CurrentDescriptorAsync(ct);
                var plugins = descriptor.Plugins.ToList();
                if (!plugins.Any(p => p.Id == pluginId))
                {
                    await runtime.Output.WriteLineAsync($"插件 {pluginId} 本来就没有启用。");
                    return CliApp.Ok;
                }

                var dependents = PluginDependents.Of(runtime.Catalog, descriptor, pluginId);
                if (descriptor.Theme is { Length: > 0 } activeTheme)
                {
                    var required = ThemeRequirementResolver.RequiredPluginsOf(activeTheme, runtime.Themes);
                    foreach (var removing in withDependents ? [pluginId, .. dependents] : new List<string> { pluginId })
                    {
                        if (required.TryGetValue(removing, out var declaredBy))
                        {
                            var declaring = string.IsNullOrWhiteSpace(declaredBy.Name) ? declaredBy.Id : declaredBy.Name;
                            var by = declaredBy.Id == activeTheme ? $"当前主题「{declaring}」" : $"当前主题 {activeTheme} 的父主题「{declaring}」";
                            await runtime.Error.WriteLineAsync($"{by}需要插件 {removing}，切换到别的主题（theme use）之前不能停用它");
                            return CliApp.Failed;
                        }
                    }
                }

                if (dependents.Count > 0 && !withDependents)
                {
                    await runtime.Error.WriteLineAsync($"停用 {pluginId} 会让依赖它的插件启动失败：{string.Join("、", dependents)}；加 --with-dependents 一并停用");
                    return CliApp.Failed;
                }

                _ = plugins.RemoveAll(p => p.Id == pluginId || dependents.Contains(p.Id, StringComparer.Ordinal));
                var also = dependents.Count > 0 ? $"，一并停用 {string.Join("、", dependents)}" : "";
                return await SaveAsync(runtime, descriptor, plugins, $"已停用 {pluginId}{also}", ct);
            },
            cancellationToken);

    /// <summary>写新描述：先构建候选 Shell 校验，成功后落库并报告。</summary>
    /// <param name="runtime">运行时。</param>
    /// <param name="descriptor">当前描述。</param>
    /// <param name="plugins">新的插件列表。</param>
    /// <param name="done">成功时的第一句（「已启用 x」「已停用 x，一并停用 y」）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> SaveAsync(CliRuntime runtime, ShellDescriptor descriptor, List<PluginRef> plugins, string done, CancellationToken cancellationToken)
    {
        var next = descriptor with { Version = descriptor.Version + 1, Plugins = plugins };
        if (!await runtime.ApplyAsync(next, cancellationToken))
        {
            return CliApp.Failed;
        }

        await runtime.Output.WriteLineAsync($"{done}；{DescriptorTools.Summarize(next)}。运行中的宿主会在轮询间隔内重建 Shell。");
        return CliApp.Ok;
    }
}

/// <summary><c>netpress theme list / use</c>：纯文件主题切换只改站点描述（宿主重建 Shell 时换模板），切换前核对主题的 <c>requires.*</c>；
/// 加上 <c>theme template / region</c>（用户覆盖层、区域内容）、<c>theme option / variation / styles</c>（选项值、风格变体、用户全局样式）
/// 与主题包的 <c>install / delete / installed / search / updates / update / pack</c>（见 <see cref="ThemePackageCommands"/>）。</summary>
internal static class ThemeCommands
{
    public static Command Create(CommandContext context)
    {
        var theme = new Command("theme", "主题管理");
        theme.Subcommands.Add(List(context));
        theme.Subcommands.Add(Use(context));
        theme.Subcommands.Add(ThemePackageCommands.Install(context));
        theme.Subcommands.Add(ThemePackageCommands.Delete(context));
        theme.Subcommands.Add(ThemePackageCommands.Installed(context));
        theme.Subcommands.Add(ThemePackageCommands.Search(context));
        theme.Subcommands.Add(ThemePackageCommands.Updates(context));
        theme.Subcommands.Add(ThemePackageCommands.Update(context));
        theme.Subcommands.Add(ThemePackageCommands.Pack(context));
        theme.Subcommands.Add(ThemeContentCommands.Templates(context));
        theme.Subcommands.Add(ThemeContentCommands.Regions(context));
        theme.Subcommands.Add(ThemeSettingsCommands.Options(context));
        theme.Subcommands.Add(ThemeSettingsCommands.Variations(context));
        theme.Subcommands.Add(ThemeSettingsCommands.Styles(context));
        return theme;
    }

    /// <summary>
    /// 切换主题：核对主题链的要求（<see cref="ThemeRequirementResolver"/>，与后台、REST 的启用同一套）——父主题缺失、NetPress 版本不够、
    /// 必需插件没装或版本不符时列出原因并拒绝；必需插件装着而没启用的随主题一并启用。构建候选 Shell 校验后写库。<c>theme use</c> 与 <c>theme install --activate</c> 共用。
    /// </summary>
    /// <param name="runtime">运行时。</param>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>退出码。</returns>
    public static Task<int> UseAsync(CliRuntime runtime, string themeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return runtime.MutationLock.ExecuteAsync(
            "cli-theme-use",
            async (lease, ct) =>
            {
                var themeSync = await runtime.SyncThemeChainLockedAsync(lease, themeId, ct);
                if (!themeSync.Succeeded)
                {
                    await runtime.Error.WriteLineAsync(themeSync.Error ?? $"同步主题 {themeId} 失败。");
                    return CliApp.Failed;
                }

                IThemeCatalog effectiveThemes = themeSync.RemovedIds.Count == 0
                    ? runtime.Themes
                    : new CliFilteringThemeCatalog(runtime.Themes, themeSync.RemovedIds);
                var themeManifest = effectiveThemes.Find(themeId);
                if (themeManifest is null)
                {
                    var install = runtime.Themes.InstallRoot is { } installRoot ? $"，安装目录 {installRoot}" : "";
                    await runtime.Error.WriteLineAsync($"主题 {themeId} 不存在（主题目录 {runtime.Themes.Root}{install}）。");
                    return CliApp.Failed;
                }

                var requiredPlugins = ThemeRequirementResolver.RequiredPluginsOf(themeId, effectiveThemes).Keys.ToArray();
                var pluginSync = await runtime.SyncPluginsLockedAsync(lease, requiredPlugins, ct);
                if (!pluginSync.Succeeded)
                {
                    await runtime.Error.WriteLineAsync(pluginSync.Error ?? "同步主题所需插件失败。");
                    return CliApp.Failed;
                }

                await runtime.Catalog.RefreshAsync(ct);
                var (descriptor, _) = await runtime.CurrentDescriptorAsync(ct);
                IPluginCatalog effectiveCatalog = pluginSync.RemovedIds.Count == 0
                    ? runtime.Catalog
                    : new CliFilteringPluginCatalog(runtime.Catalog, pluginSync.RemovedIds);

                var resolution = ThemeRequirementResolver.Resolve(descriptor, themeId, effectiveThemes, effectiveCatalog);
                if (descriptor.Theme == themeId && (!resolution.Satisfied || resolution.AutoEnabled.Count == 0))
                {
                    await runtime.Output.WriteLineAsync($"当前主题已经是 {themeId}。");
                    return CliApp.Ok;
                }

                var name = string.IsNullOrWhiteSpace(themeManifest.Name) ? themeId : themeManifest.Name;
                if (!resolution.Satisfied)
                {
                    await runtime.Error.WriteLineAsync($"无法启用主题「{name}」：");
                    foreach (var missing in resolution.Missing)
                    {
                        await runtime.Error.WriteLineAsync($"  [{missing.Code}] {missing.Message}");
                    }

                    await runtime.Error.WriteLineAsync("站点描述未改动。");
                    return CliApp.Failed;
                }

                var next = resolution.Next;
                if (!await runtime.ApplyAsync(next, ct))
                {
                    return CliApp.Failed;
                }

                await runtime.Output.WriteLineAsync($"已切换到主题 {themeId}；{DescriptorTools.Summarize(next)}。");
                if (resolution.AutoEnabled.Count > 0)
                {
                    await runtime.Output.WriteLineAsync($"已一并启用主题「{name}」所需的插件：{string.Join("、", resolution.AutoEnabled.Select(static p => p.Id))}。");
                }

                return CliApp.Ok;
            },
            cancellationToken);
    }

    private sealed class CliFilteringThemeCatalog(IThemeCatalog inner, HashSet<string> removedIds) : IThemeCatalog
    {
        public IReadOnlyList<ThemeManifest> List() =>
            [.. inner.List().Where(m => !removedIds.Contains(m.Id))];

        public ThemeManifest? Find(string id) =>
            removedIds.Contains(id) ? null : inner.Find(id);
    }

    private sealed class CliFilteringPluginCatalog(IPluginCatalog inner, HashSet<string> removedInstalledIds) : IPluginCatalog
    {
        public IReadOnlyList<PluginDescriptor> Plugins =>
            [.. inner.Plugins.Where(d => d.Origin != PluginOrigin.Installed || !removedInstalledIds.Contains(d.Id))];

        public IReadOnlyList<PluginDiscoveryProblem> Problems => inner.Problems;

        public Task RefreshAsync(CancellationToken cancellationToken = default) => inner.RefreshAsync(cancellationToken);

        public IReadOnlyList<PluginDescriptor> Find(string id) =>
            [.. inner.Find(id).Where(d => d.Origin != PluginOrigin.Installed || !removedInstalledIds.Contains(d.Id))];
    }

    private static Command List(CommandContext context)
    {
        var command = new Command("list", "列出主题（随部署的与装进安装根的）");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            await runtime.Output.WriteLineAsync($"主题目录：{runtime.Themes.Root}");
            await runtime.Output.WriteLineAsync($"主题安装目录：{runtime.Themes.InstallRoot ?? "（未配置 Themes:InstallDirectory）"}");
            foreach (var info in runtime.Themes.List())
            {
                var mark = info.Id == descriptor.Theme ? "当前" : "    ";
                var origin = info.Origin == ThemeOrigin.Installed ? "已安装" : "随部署";
                var parent = info.Manifest.Parent is { } p ? $"，父主题 {p}" : "";
                var shadows = info.ShadowsBundled ? "，遮住了随部署的同名主题" : "";
                await runtime.Output.WriteLineAsync($"  [{mark}] {info.Id} {info.Manifest.Version} {info.Manifest.Name}  {origin}{parent}{shadows}");
            }

            foreach (var problem in runtime.Themes.Problems())
            {
                await runtime.Output.WriteLineAsync($"  [损坏] {problem.Id}（{problem.Directory}）：{problem.Message}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command Use(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "主题 ID" };
        var command = new Command("use", "切换主题（核对主题的要求，要的插件已装就一并启用）");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            return await UseAsync(runtime, parse.GetValue(id)!, cancellationToken);
        });
        return command;
    }
}
