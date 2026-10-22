using System.CommandLine;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Cli.Commands;

/// <summary>
/// <c>netpress plugin list / enable / disable</c>，加上包管理的 <c>install / uninstall / search / installed / sources</c>（见 <see cref="PluginInstallCommands"/>）。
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
        return plugin;
    }

    /// <summary>启用插件：把它写进站点描述，构建候选 Shell 校验后保存。<c>plugin enable</c> 与 <c>plugin install --enable</c> 共用。</summary>
    /// <param name="runtime">运行时。</param>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">要启用的版本；空为目录里的第一个（开发目录优先）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>退出码。</returns>
    public static async Task<int> EnableAsync(CliRuntime runtime, string pluginId, SemanticVersion? version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        await runtime.Catalog.RefreshAsync(cancellationToken);
        var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
        if (descriptor.Plugins.Any(p => p.Id == pluginId))
        {
            await runtime.Output.WriteLineAsync($"插件 {pluginId} 已经是启用状态。");
            return CliApp.Ok;
        }

        var candidates = runtime.Catalog.Find(pluginId);
        if (candidates.Count == 0)
        {
            await runtime.Error.WriteLineAsync($"插件 {pluginId} 没有安装（目录：内置模块、已安装的包 Plugins:InstallDirectory 与 Plugins:DevPaths）。");
            return CliApp.Failed;
        }

        if (version is not null && !candidates.Any(c => c.Version == version))
        {
            await runtime.Error.WriteLineAsync($"插件 {pluginId} 没有 {version.ToNormalizedString()} 这个版本（目录里有 {string.Join("、", candidates.Select(static c => c.Version.ToNormalizedString()))}）。");
            return CliApp.Failed;
        }

        var plugins = descriptor.Plugins.ToList();
        plugins.Add(new PluginRef(pluginId, version ?? candidates[0].Version));
        return await SaveAsync(runtime, descriptor, plugins, enable: true, pluginId, cancellationToken);
    }

    private static Command List(CommandContext context)
    {
        var command = new Command("list", "列出可用插件与启用状态");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            await runtime.Catalog.RefreshAsync(cancellationToken);
            var (descriptor, stored) = await runtime.CurrentDescriptorAsync(cancellationToken);
            var enabled = descriptor.Plugins.ToDictionary(static p => p.Id, static p => p.Version, StringComparer.Ordinal);
            await runtime.Output.WriteLineAsync(stored ? DescriptorTools.Summarize(descriptor) : "站点尚未安装，显示默认描述（全部内置模块）");
            foreach (var available in runtime.Catalog.Plugins.OrderBy(static p => p.Id, StringComparer.Ordinal))
            {
                var mark = enabled.ContainsKey(available.Id) ? "启用" : "停用";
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
        var command = new Command(enable ? "enable" : "disable", enable ? "启用插件（重建 Shell，不重启进程）" : "停用插件（重建 Shell，不重启进程）");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            return enable
                ? await EnableAsync(runtime, pluginId, null, cancellationToken)
                : await DisableAsync(runtime, pluginId, cancellationToken);
        });
        return command;
    }

    private static async Task<int> DisableAsync(CliRuntime runtime, string pluginId, CancellationToken cancellationToken)
    {
        await runtime.Catalog.RefreshAsync(cancellationToken);
        var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
        var plugins = descriptor.Plugins.ToList();
        var index = plugins.FindIndex(p => p.Id == pluginId);
        if (index < 0)
        {
            await runtime.Output.WriteLineAsync($"插件 {pluginId} 本来就没有启用。");
            return CliApp.Ok;
        }

        plugins.RemoveAt(index);
        return await SaveAsync(runtime, descriptor, plugins, enable: false, pluginId, cancellationToken);
    }

    private static async Task<int> SaveAsync(CliRuntime runtime, ShellDescriptor descriptor, List<PluginRef> plugins, bool enable, string pluginId, CancellationToken cancellationToken)
    {
        var next = descriptor with { Version = descriptor.Version + 1, Plugins = plugins };
        if (!await runtime.ActivateAsync(next, cancellationToken))
        {
            await runtime.Error.WriteLineAsync("站点描述未改动。");
            return CliApp.Failed;
        }

        await runtime.Descriptors.SaveAsync(next, cancellationToken);
        await runtime.Output.WriteLineAsync($"已{(enable ? "启用" : "停用")} {pluginId}；{DescriptorTools.Summarize(next)}。运行中的宿主会在轮询间隔内重建 Shell。");
        return CliApp.Ok;
    }
}

/// <summary><c>netpress theme list / use</c>：纯文件主题切换只改站点描述（宿主重建 Shell 时换模板）；
/// 加上 <c>theme template / region</c>（用户覆盖层、区域内容）与 <c>theme option / variation / styles</c>（选项值、风格变体、用户全局样式）。</summary>
internal static class ThemeCommands
{
    public static Command Create(CommandContext context)
    {
        var theme = new Command("theme", "主题管理");
        theme.Subcommands.Add(List(context));
        theme.Subcommands.Add(Use(context));
        theme.Subcommands.Add(ThemeContentCommands.Templates(context));
        theme.Subcommands.Add(ThemeContentCommands.Regions(context));
        theme.Subcommands.Add(ThemeSettingsCommands.Options(context));
        theme.Subcommands.Add(ThemeSettingsCommands.Variations(context));
        theme.Subcommands.Add(ThemeSettingsCommands.Styles(context));
        return theme;
    }

    private static Command List(CommandContext context)
    {
        var command = new Command("list", "列出主题目录里的主题");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            await runtime.Output.WriteLineAsync($"主题目录：{runtime.Themes.Root}");
            foreach (var info in runtime.Themes.List())
            {
                var mark = info.Id == descriptor.Theme ? "当前" : "    ";
                var parent = info.Manifest.Parent is { } p ? $"，父主题 {p}" : "";
                await runtime.Output.WriteLineAsync($"  [{mark}] {info.Id} {info.Manifest.Version} {info.Manifest.Name}{parent}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command Use(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "主题 ID" };
        var command = new Command("use", "切换主题");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var themeId = parse.GetValue(id)!;
            if (runtime.Themes.Find(themeId) is null)
            {
                await runtime.Error.WriteLineAsync($"主题 {themeId} 不存在（主题目录 {runtime.Themes.Root}）。");
                return CliApp.Failed;
            }

            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (descriptor.Theme == themeId)
            {
                await runtime.Output.WriteLineAsync($"当前主题已经是 {themeId}。");
                return CliApp.Ok;
            }

            var next = descriptor with { Version = descriptor.Version + 1, Theme = themeId };
            if (!await runtime.ActivateAsync(next, cancellationToken))
            {
                return CliApp.Failed;
            }

            await runtime.Descriptors.SaveAsync(next, cancellationToken);
            await runtime.Output.WriteLineAsync($"已切换到主题 {themeId}；{DescriptorTools.Summarize(next)}。");
            return CliApp.Ok;
        });
        return command;
    }
}
