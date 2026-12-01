using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NuGet.Versioning;

namespace NetPress.Cli.Commands;

/// <summary>
/// <c>netpress plugin updates / update / rollback / resume / auto-update / suspend</c>：插件更新与熔断。
/// 更新 = 装新包 → 把站点描述切到新版本 → 重建 Shell；构建失败则描述不动，站点仍在旧版本。
/// 回滚用激活状态里记的上一版本（旧包还在才行）。这几个命令都要先有当前 Shell（回调与构建校验要在它的作用域里跑）。
/// </summary>
internal static class PluginUpdateCommands
{
    public static Command Updates(CommandContext context)
    {
        var check = new Option<bool>("--check") { Description = "先查一遍插件源再列（不加只显示上次检查的结果）" };
        var command = new Command("updates", "列出可用的插件更新");
        command.Options.Add(check);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var updater = runtime.Services.GetRequiredService<IPluginUpdater>();
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                await runtime.Error.WriteLineAsync("没有可用的 Shell，查不了更新。");
                return CliApp.Failed;
            }

            if (parse.GetValue(check))
            {
                _ = await updater.CheckAsync(cancellationToken);
            }

            var available = updater.Available;
            if (available.Count == 0)
            {
                await runtime.Output.WriteLineAsync(parse.GetValue(check) ? "没有可用的更新。" : "没有记录到可用的更新（加 --check 查一遍插件源）。");
            }
            else
            {
                await runtime.Output.WriteLineAsync($"可用更新 {available.Count} 个：");
                foreach (var update in available)
                {
                    await runtime.Output.WriteLineAsync($"  {update.Id} {update.Current.ToNormalizedString()} → {update.Latest.ToNormalizedString()}  （{update.Source}）");
                }
            }

            foreach (var incompatible in updater.Incompatible)
            {
                await runtime.Output.WriteLineAsync($"  [不兼容] {incompatible.Id} {incompatible.Current.ToNormalizedString()} → {incompatible.Latest.ToNormalizedString()}（需要 NetPress {incompatible.RequiredNetPress}，来源 {incompatible.Source}）");
            }

            foreach (var observation in updater.Observations)
            {
                var until = observation.Until.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                await runtime.Output.WriteLineAsync($"  [观察期] {observation.Id} {observation.From.ToNormalizedString()} → {observation.To.ToNormalizedString()}，到 {until}Z 之前出错就回滚");
            }

            return CliApp.Ok;
        });
        return command;
    }

    public static Command Update(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var version = new Option<string?>("--version") { Description = "目标版本；缺省为插件源上最新的稳定版" };
        var command = new Command("update", "更新插件（装新包、切描述、重建 Shell）");
        command.Arguments.Add(id);
        command.Options.Add(version);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var wanted = parse.GetValue(version);
            if (wanted is { Length: > 0 } && !SemanticVersion.TryParse(wanted, out _))
            {
                await context.Error.WriteLineAsync($"版本 {wanted} 不是合法的语义化版本");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                return CliApp.Failed;
            }

            var updater = runtime.Services.GetRequiredService<IPluginUpdater>();
            return await ReportAsync(runtime, pluginId, await updater.UpdateAsync(pluginId, wanted, cancellationToken), "已更新");
        });
        return command;
    }

    public static Command Rollback(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var command = new Command("rollback", "回滚插件到上一版本（包必须还装着）");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                return CliApp.Failed;
            }

            var updater = runtime.Services.GetRequiredService<IPluginUpdater>();
            return await ReportAsync(runtime, pluginId, await updater.RollbackAsync(pluginId, cancellationToken), "已回滚");
        });
        return command;
    }

    public static Command RestoreBundled(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var command = new Command("restore-bundled", "恢复随附版本（切换回随附插件并移除已安装覆盖包，保留启用状态与数据）");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                return CliApp.Failed;
            }

            var updater = runtime.Services.GetRequiredService<IPluginUpdater>();
            return await ReportAsync(runtime, pluginId, await updater.RestoreBundledAsync(pluginId, cancellationToken), "已恢复随附版本");
        });
        return command;
    }

    public static Command Resume(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var command = new Command("resume", "恢复被熔断暂停的插件");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                return CliApp.Failed;
            }

            var breaker = runtime.Services.GetRequiredService<PluginCircuitBreaker>();
            return await ReportAsync(runtime, pluginId, await breaker.ResumeAsync(pluginId, cancellationToken), "已恢复");
        });
        return command;
    }

    public static Command Suspend(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var reason = new Option<string?>("--reason") { Description = "暂停原因（记进激活状态）" };
        var command = new Command("suspend", "手动熔断插件：从站点描述里拿掉它与依赖它的插件");
        command.Arguments.Add(id);
        command.Options.Add(reason);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                return CliApp.Failed;
            }

            var why = parse.GetValue(reason) is { Length: > 0 } given ? given : "管理员手动停用并标记";
            var breaker = runtime.Services.GetRequiredService<PluginCircuitBreaker>();
            var result = await breaker.SuspendAsync(pluginId, why, cancellationToken);
            if (!result.Succeeded)
            {
                await runtime.Error.WriteLineAsync($"没有熔断 {pluginId}：{result.Message}");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已熔断 {pluginId}：{why}{(result.Message is null ? "" : $"（{result.Message}）")}。用 plugin resume {pluginId} 恢复。");
            return CliApp.Ok;
        });
        return command;
    }

    public static Command AutoUpdate(CommandContext context)
    {
        var id = new Argument<string>("id") { Description = "插件 ID" };
        var on = new Option<bool>("--on") { Description = "开启自动更新" };
        var off = new Option<bool>("--off") { Description = "关闭自动更新" };
        var command = new Command("auto-update", "开关插件的自动更新（定时检查到新版本就更新）");
        command.Arguments.Add(id);
        command.Options.Add(on);
        command.Options.Add(off);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var enable = parse.GetValue(on);
            if (enable == parse.GetValue(off))
            {
                await context.Error.WriteLineAsync("要给 --on 或 --off 之一");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var pluginId = parse.GetValue(id)!;
            var updater = runtime.Services.GetRequiredService<IPluginUpdater>();
            if (!await updater.SetAutoUpdateAsync(pluginId, enable, cancellationToken))
            {
                await runtime.Error.WriteLineAsync($"插件 {pluginId} 没有激活记录（没启用过就没有），不能设自动更新。");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"插件 {pluginId} 的自动更新已{(enable ? "开启" : "关闭")}。");
            return CliApp.Ok;
        });
        return command;
    }

    /// <summary>更新 / 回滚 / 恢复的结果 → 输出与退出码。</summary>
    private static async Task<int> ReportAsync(CliRuntime runtime, string pluginId, PluginUpdateResult result, string done)
    {
        if (!result.Succeeded)
        {
            await runtime.Error.WriteLineAsync(result.Message ?? $"{done}失败：{pluginId}");
            return CliApp.Failed;
        }

        var from = result.From?.ToNormalizedString() ?? "?";
        var to = result.To?.ToNormalizedString() ?? "?";
        var note = result.Message is { Length: > 0 } message ? $"（{message}）" : "";
        await runtime.Output.WriteLineAsync($"{done} {pluginId}：{from} → {to}{note}。运行中的宿主会在轮询间隔内重建 Shell。");
        return CliApp.Ok;
    }
}

/// <summary><c>netpress diagnostics</c>：当前 Shell 的构建情况、安全模式、钩子错误、插件故障与暂停、加载上下文泄漏、可用更新的文字摘要（对应后台诊断页）。</summary>
internal static class DiagnosticsCommand
{
    /// <summary>钩子错误与耗时各列前几名。</summary>
    private const int Top = 5;

    public static Command Create(CommandContext context)
    {
        var command = new Command("diagnostics", "打印当前 Shell 的诊断摘要（构建、钩子、插件、加载器、更新）");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await runtime.EnsureShellAsync(cancellationToken))
            {
                await runtime.Error.WriteLineAsync("没有可用的 Shell，诊断不了。");
                return CliApp.Failed;
            }

            var shells = runtime.ShellHost;
            var shell = shells.Current;
            var snapshot = shells.Diagnostics();
            var report = snapshot.Report;
            var output = runtime.Output;
            await output.WriteLineAsync($"Shell 版本 {snapshot.Version}：主题 {shell.Descriptor.Theme ?? "-"}，插件 {report.PluginOrder.Count} 个，构建耗时 {Ms(report.Total)}，构建于 {shell.BuiltAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}Z");
            if (shells.SafeMode is { } safeMode)
            {
                await output.WriteLineAsync($"  [安全模式] 步骤 {safeMode.Error.Step}，插件 {safeMode.Error.PluginId ?? "-"}：{safeMode.Error.Message}");
            }

            await output.WriteLineAsync($"  构建步骤：{string.Join("，", report.Steps.Select(static s => $"{s.Step} {Ms(s.Elapsed)}"))}");
            await output.WriteLineAsync($"  插件顺序：{(report.PluginOrder.Count == 0 ? "（空）" : string.Join("，", report.PluginOrder))}");
            foreach (var replacement in report.ReplacedServices)
            {
                await output.WriteLineAsync($"  [替换] {replacement.ServiceType} ← {replacement.PluginId}{(replacement.Declared ? "" : "（未声明）")}");
            }

            foreach (var migration in report.Migrations)
            {
                await output.WriteLineAsync($"  [迁移] {migration.PluginId} {Ms(migration.Elapsed)}");
            }

            foreach (var warning in report.Warnings)
            {
                await output.WriteLineAsync($"  [告警] {warning}");
            }

            var statistics = shell.Hooks.Statistics();
            await output.WriteLineAsync($"钩子处理器 {shell.Hooks.Handlers.Count} 个（统计{(shell.Hooks.CollectsStatistics ? "已开" : "未开")}）");
            var failing = statistics.Where(static s => s.Errors > 0).OrderByDescending(static s => s.Errors).Take(Top).ToList();
            if (failing.Count == 0)
            {
                await output.WriteLineAsync("  没有出错的处理器");
            }
            else
            {
                foreach (var entry in failing)
                {
                    await output.WriteLineAsync($"  [出错 {entry.Errors} 次] {entry.HandlerId}，调用 {entry.Calls} 次，累计 {Ms(entry.TotalTime)}");
                }
            }

            foreach (var slow in statistics.Where(static s => s.Calls > 0).OrderByDescending(static s => s.TotalTime).Take(Top))
            {
                await output.WriteLineAsync($"  [耗时] {slow.HandlerId}，调用 {slow.Calls} 次，累计 {Ms(slow.TotalTime)}");
            }

            var faulted = shell.Hooks.Faults.FaultedPlugins;
            await output.WriteLineAsync($"故障中的插件：{(faulted.Count == 0 ? "无" : string.Join("、", faulted))}");
            var states = runtime.Services.GetRequiredService<IPluginStateStore>();
            var suspended = (await states.LoadAsync(cancellationToken)).Values.Where(static s => s.IsSuspended).OrderBy(static s => s.Id, StringComparer.Ordinal).ToList();
            var breaker = runtime.Services.GetRequiredService<PluginCircuitBreaker>();
            await output.WriteLineAsync($"被熔断暂停的插件 {suspended.Count} 个（本进程熔断 {breaker.Trips} 次）");
            foreach (var state in suspended)
            {
                var at = state.SuspendedAt?.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-";
                await output.WriteLineAsync($"  [暂停] {state.Id} {state.Version.ToNormalizedString()}，{at}Z：{state.SuspendedReason ?? "未记原因"}");
            }

            var loader = snapshot.Loader;
            var leaked = loader.CountLeaked(runtime.Services.GetRequiredService<TimeProvider>().GetUtcNow(), PluginLoader.LeakGracePeriod);
            await output.WriteLineAsync($"加载器：已加载 {loader.Loaded.Count} 个上下文，已卸载 {loader.Unloaded.Count} 个，疑似泄漏 {leaked} 个{(leaked > 0 ? "（建议重启进程）" : "")}");
            await output.WriteLineAsync($"注册表 {shell.Registries.Entries.Count} 个，已退役未回收的 Shell {snapshot.RetiredAlive} 个");

            var updater = runtime.Services.GetRequiredService<IPluginUpdater>();
            var available = updater.Available;
            await output.WriteLineAsync($"可用更新 {available.Count} 个（plugin updates --check 查一遍插件源）");
            foreach (var update in available)
            {
                await output.WriteLineAsync($"  [更新] {update.Id} {update.Current.ToNormalizedString()} → {update.Latest.ToNormalizedString()}（{update.Source}）");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static string Ms(TimeSpan elapsed) => $"{elapsed.TotalMilliseconds.ToString("0.#", CultureInfo.InvariantCulture)} ms";
}
