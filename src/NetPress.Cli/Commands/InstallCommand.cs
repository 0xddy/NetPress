using System.CommandLine;
using NetPress.Shells;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress install</c>：建库（跑迁移）、写站点设置、写站点描述（全部内置模块 + 主题）。等价于安装向导的命令行形态；管理员账号随身份模块（阶段 3）加入。</summary>
internal static class InstallCommand
{
    public static Command Create(CommandContext context)
    {
        var name = new Option<string>("--name") { Description = "站点名", Required = true };
        var url = new Option<string>("--url") { Description = "主域名基址，如 https://example.com", DefaultValueFactory = static _ => "http://localhost:5080" };
        var locale = new Option<string>("--locale") { Description = "区域性", DefaultValueFactory = static _ => "zh-CN" };
        var timeZone = new Option<string>("--time-zone") { Description = "IANA 时区", DefaultValueFactory = static _ => "Asia/Shanghai" };
        var description = new Option<string?>("--description") { Description = "站点描述（副标题）" };
        var theme = new Option<string>("--theme") { Description = "主题 ID", DefaultValueFactory = static _ => "aurora" };
        var force = new Option<bool>("--force") { Description = "已安装时也覆盖站点设置与主题" };

        var command = new Command("install", "初始化站点：建库、写站点设置与站点描述");
        command.Options.Add(name);
        command.Options.Add(url);
        command.Options.Add(locale);
        command.Options.Add(timeZone);
        command.Options.Add(description);
        command.Options.Add(theme);
        command.Options.Add(force);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var migrated = await runtime.MigrateAsync(cancellationToken);
            if (migrated.Count > 0)
            {
                await runtime.Output.WriteLineAsync($"已执行 {migrated.Count} 个迁移：{string.Join(", ", migrated)}");
            }

            var themeId = parse.GetValue(theme)!;
            if (runtime.Themes.Find(themeId) is null)
            {
                await runtime.Error.WriteLineAsync($"主题 {themeId} 不存在（主题目录 {runtime.Themes.Root}）");
                return CliApp.Failed;
            }

            var existing = await runtime.Sites.LoadAsync(cancellationToken);
            var (descriptor, stored) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (existing is not null && stored && !parse.GetValue(force))
            {
                await runtime.Output.WriteLineAsync($"站点已安装：{existing.Name}（{existing.PrimaryUrl}），描述版本 {descriptor.Version}，主题 {descriptor.Theme ?? "（无）"}。要覆盖请加 --force。");
                return CliApp.Ok;
            }

            var site = await runtime.Sites.SaveAsync(parse.GetValue(name)!, parse.GetValue(url)!, parse.GetValue(locale)!, parse.GetValue(timeZone)!, parse.GetValue(description), cancellationToken);
            var next = descriptor with { Version = descriptor.Version + 1, Theme = themeId };
            if (!await runtime.ActivateAsync(next, cancellationToken))
            {
                return CliApp.Failed;
            }

            await runtime.Descriptors.SaveAsync(next, cancellationToken);
            await runtime.Output.WriteLineAsync($"已安装：{site.Name}（{site.PrimaryUrl}，{site.Locale}，{site.TimeZone}）");
            await runtime.Output.WriteLineAsync($"数据库：{runtime.Database}；数据目录：{runtime.DataDirectory}");
            await runtime.Output.WriteLineAsync($"站点描述版本 {next.Version}：主题 {next.Theme}，插件 {string.Join(", ", next.Plugins.Select(static p => p.Id))}");
            return CliApp.Ok;
        });
        return command;
    }
}

/// <summary><c>netpress migrate</c>：执行核心与插件的待执行迁移（插件迁移随阶段 5 加入）。</summary>
internal static class MigrateCommand
{
    public static Command Create(CommandContext context)
    {
        var command = new Command("migrate", "执行待执行的核心迁移");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var migrated = await runtime.MigrateAsync(cancellationToken);
            await runtime.Output.WriteLineAsync(migrated.Count == 0 ? "没有待执行的迁移。" : $"已执行 {migrated.Count} 个迁移：{string.Join(", ", migrated)}");
            return CliApp.Ok;
        });
        return command;
    }
}

/// <summary><c>netpress user create</c>：随身份模块（阶段 3）实现。</summary>
internal static class UserCommands
{
    public static Command Create(CommandContext context)
    {
        var user = new Command("user", "用户管理");
        var create = new Command("create", "创建用户（阶段 3 身份模块提供）");
        create.SetAction(async (parse, _) =>
        {
            await context.Error.WriteLineAsync("netpress user create：用户与角色随阶段 3 的身份模块实现，见 docs/plan/30-roadmap.html。");
            return CliApp.NotImplemented;
        });
        user.Subcommands.Add(create);
        return user;
    }
}

/// <summary>命令间共用的描述工具。</summary>
internal static class DescriptorTools
{
    /// <summary>描述的一行摘要。</summary>
    /// <param name="descriptor">描述。</param>
    /// <returns>文本。</returns>
    public static string Summarize(ShellDescriptor descriptor) =>
        $"描述版本 {descriptor.Version}，主题 {descriptor.Theme ?? "（无）"}，插件 {descriptor.Plugins.Count} 个";
}
