using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Routing;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress install</c>：建库（跑迁移）、写站点设置与默认描述、建核心角色，可顺带建管理员。等价于安装向导的命令行形态。</summary>
internal static class InstallCommand
{
    public static Command Create(CommandContext context)
    {
        var name = new Option<string>("--name") { Description = "站点名", Required = true };
        var url = new Option<string>("--url") { Description = "主域名基址，如 https://example.com", DefaultValueFactory = static _ => "http://localhost:5080" };
        var locale = new Option<string>("--locale") { Description = "区域性", DefaultValueFactory = static _ => "zh-CN" };
        var timeZone = new Option<string>("--time-zone") { Description = "IANA 时区", DefaultValueFactory = static _ => "Asia/Shanghai" };
        var description = new Option<string?>("--description") { Description = "站点描述（副标题）" };
        var theme = new Option<string>("--theme") { Description = "主题 ID", DefaultValueFactory = static _ => "twentytwentyfive" };
        var force = new Option<bool>("--force") { Description = "已安装时也覆盖站点设置与主题" };
        var adminUser = new Option<string?>("--admin-user") { Description = "顺带创建的管理员登录名（与 --admin-email、--admin-password 一起给）" };
        var adminEmail = new Option<string?>("--admin-email") { Description = "管理员邮箱" };
        var adminPassword = new Option<string?>("--admin-password") { Description = "管理员密码（至少 8 位）" };

        var command = new Command("install", "初始化站点：建库、写站点设置与站点描述");
        command.Options.Add(name);
        command.Options.Add(url);
        command.Options.Add(locale);
        command.Options.Add(timeZone);
        command.Options.Add(description);
        command.Options.Add(theme);
        command.Options.Add(force);
        command.Options.Add(adminUser);
        command.Options.Add(adminEmail);
        command.Options.Add(adminPassword);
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

            // 建站的顺序与校验在 SiteInstaller 里，与 REST 的 POST /api/v1/setup 和安装向导（P27）共用
            var result = await runtime.Installer.InstallAsync(new SiteInstallRequest
            {
                Name = parse.GetValue(name)!,
                Description = parse.GetValue(description),
                Url = parse.GetValue(url)!,
                Locale = parse.GetValue(locale)!,
                TimeZone = parse.GetValue(timeZone)!,
                Theme = themeId,
                AdminUserName = parse.GetValue(adminUser),
                AdminEmail = parse.GetValue(adminEmail),
                AdminPassword = parse.GetValue(adminPassword),
                Force = parse.GetValue(force),
            }, cancellationToken);

            if (result.Outcome == SiteInstallOutcome.AlreadyInstalled)
            {
                var descriptor = result.Descriptor ?? (await runtime.CurrentDescriptorAsync(cancellationToken)).Descriptor;
                await runtime.Output.WriteLineAsync($"站点已安装：{result.Site!.Name}（{result.Site.PrimaryUrl}），描述版本 {descriptor.Version}，主题 {descriptor.Theme ?? "（无）"}。要覆盖请加 --force。");
                return CliApp.Ok;
            }

            if (result.Outcome == SiteInstallOutcome.Invalid)
            {
                await runtime.Error.WriteLineAsync("安装请求不合法：" + string.Join("；", result.FieldErrors.Values));
                return CliApp.Failed;
            }

            if (result.Site is { } site)
            {
                await runtime.Output.WriteLineAsync($"已安装：{site.Name}（{site.PrimaryUrl}，{site.Locale}，{site.TimeZone}）");
                await runtime.Output.WriteLineAsync($"数据库：{runtime.Database}；数据目录：{runtime.DataDirectory}");
            }

            if (result.Descriptor is { } next)
            {
                await runtime.Output.WriteLineAsync($"站点描述版本 {next.Version}：主题 {next.Theme}，插件 {string.Join(", ", next.Plugins.OrderBy(static p => p.Id, StringComparer.Ordinal).Select(static p => p.Id))}");
            }

            if (result.Roles.Count > 0)
            {
                await runtime.Output.WriteLineAsync($"核心角色：{string.Join(", ", result.Roles)}");
            }

            if (result.Admin is { } admin)
            {
                await runtime.Output.WriteLineAsync($"管理员 {admin.UserName} 已创建（#{admin.Id}）");
            }

            if (!result.Succeeded)
            {
                var failed = result.Steps.FirstOrDefault(static s => !s.Ok);
                await runtime.Error.WriteLineAsync(failed?.Key switch
                {
                    "admin" => "管理员没有创建：" + string.Join("；", result.Messages),
                    "shell" => $"Shell 构建失败（{failed.Error}）",
                    _ => $"{(failed is null ? "安装" : NetPress.Localization.I18n.Source[failed.Label].Value)}失败：{failed?.Error}",
                });
                return CliApp.Failed;
            }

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
/// <summary><c>netpress user create / list / roles</c>：起当前描述的 Shell，经 <see cref="IUserDirectory"/> 读写用户。</summary>
internal static class UserCommands
{
    public static Command Create(CommandContext context)
    {
        var user = new Command("user", "用户管理");
        user.Subcommands.Add(CreateUser(context));
        user.Subcommands.Add(ListUsers(context));
        user.Subcommands.Add(SetRoles(context));
        return user;
    }

    private static Command CreateUser(CommandContext context)
    {
        var name = new Option<string>("--name") { Description = "登录名", Required = true };
        var email = new Option<string>("--email") { Description = "邮箱", Required = true };
        var password = new Option<string>("--password") { Description = "密码（至少 8 位）", Required = true };
        var displayName = new Option<string?>("--display-name") { Description = "显示名；缺省为登录名" };
        var role = new Option<string[]>("--role") { Description = "角色，可重复；缺省为订阅者" };
        var command = new Command("create", "创建用户");
        command.Options.Add(name);
        command.Options.Add(email);
        command.Options.Add(password);
        command.Options.Add(displayName);
        command.Options.Add(role);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();
            var roles = parse.GetValue(role) ?? [];
            var result = await users.SaveAsync(new UserDraft
            {
                UserName = parse.GetValue(name)!,
                Email = parse.GetValue(email)!,
                DisplayName = parse.GetValue(displayName),
                Roles = roles.Length == 0 ? null : roles,
            }, parse.GetValue(password), cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("创建被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var saved = result.User!;
            await runtime.Output.WriteLineAsync($"已创建用户 #{saved.Id}「{saved.DisplayName}」（{saved.UserName}，{saved.Email}），角色 {string.Join(", ", saved.Roles)}，作者页 {router.AuthorArchiveFor(saved.Slug)}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command ListUsers(CommandContext context)
    {
        var role = new Option<string?>("--role") { Description = "只列某个角色的" };
        var command = new Command("list", "列出用户");
        command.Options.Add(role);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var page = await users.QueryAsync(new UserQuery { Role = parse.GetValue(role) }.Paged(1, UserQuery.MaxPageSize), cancellationToken);
            await runtime.Output.WriteLineAsync($"用户 {page.Total} 个");
            foreach (var user in page.Items)
            {
                await runtime.Output.WriteLineAsync($"  #{user.Id} {user.DisplayName} ({user.UserName}, {user.Email}) 角色 {string.Join(", ", user.Roles)}{(user.IsLockedOut ? " [已锁定]" : "")}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command SetRoles(CommandContext context)
    {
        var name = new Argument<string>("name") { Description = "登录名" };
        var roles = new Argument<string[]>("roles") { Description = "角色名，空格分隔；一个都不给就清空" };
        var command = new Command("roles", "整体设置用户的角色");
        command.Arguments.Add(name);
        command.Arguments.Add(roles);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var user = await users.FindByNameAsync(parse.GetValue(name)!, cancellationToken);
            if (user is null)
            {
                await runtime.Error.WriteLineAsync($"用户 {parse.GetValue(name)} 不存在");
                return CliApp.Failed;
            }

            var result = await users.SetRolesAsync(user.Id, parse.GetValue(roles) ?? [], cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("没有改成：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"用户 {result.User!.UserName} 的角色：{(result.User.Roles.Count == 0 ? "（无）" : string.Join(", ", result.User.Roles))}");
            return CliApp.Ok;
        });
        return command;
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
