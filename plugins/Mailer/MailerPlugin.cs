using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Mail;
using NetPress.Plugins.Mailer.Data;
using NetPress.Plugins.Mailer.Providers;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Plugins.Mailer;

/// <summary>
/// NetPress 通用邮件发送与管理插件：
/// 支持通用 SMTP 及多家主流 HTTP 发信服务商、主备故障转移、发件策略、发送日志、一键重发与即时测试诊断。
/// </summary>
public sealed class MailerPlugin : Plugin
{
    private static readonly (string Suffix, string Title, bool IsSettings)[] Pages =
    [
        ("", "Mailer", true),
        ("/connections", "Mailer", false),
        ("/logs", "Mailer", false),
        ("/test", "Mailer", false),
    ];

    private readonly MailerRuntimeState _runtimeState = new();

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);

        services.AddPluginDbContext<MailerDbContext>(context);
        services.AddSingleton(_runtimeState);
        services.TryAddSingleton<IMailerHttpSender, DefaultMailerHttpSender>();
        services.TryAddSingleton<IMailerSmtpSender, MailKitSmtpSender>();
        services.AddSingleton<MailerProviderDispatcher>();
        services.AddScoped<MailerSettingsStore>();
        services.AddScoped<MailerLogService>();
        services.AddScoped<MailerCleanupJob>();

        services.AddSingleton<MailerTransport>(static sp => new MailerTransport(
            sp.GetRequiredService<MailerRuntimeState>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<MailerProviderDispatcher>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MailerTransport>>(),
            sp.GetService<IHostMailTransport>(),
            sp.GetService<IStringLocalizerFactory>()));
        services.AddSingleton<IMailTransport>(static sp => sp.GetRequiredService<MailerTransport>());
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        shell.Capabilities.Add(MailerIds.View, "View mail delivery overview and logs", CoreRoles.Administrator);
        shell.Capabilities.Add(MailerIds.Manage, "Manage mail connections, settings, tests and resends", CoreRoles.Administrator);

        foreach (var (suffix, title, isSettings) in Pages)
        {
            shell.Admin.Pages.Module(new AdminModulePage
            {
                Url = MailerIds.AdminPath + suffix,
                Title = title,
                Module = "admin/mailer.js",
                Style = "admin/mailer.css",
                Capabilities = [MailerIds.View, MailerIds.Manage],
                IsPluginSettings = isSettings,
            });
        }

        shell.Admin.Menu.AddChild(
            AdminMenuIds.Settings,
            "mailer",
            "Mailer",
            MailerIds.AdminPath,
            order: 55,
            capability: [MailerIds.View, MailerIds.Manage]);

        shell.Admin.Commands.Add(
            MailerIds.Plugin + ":dashboard",
            "Mailer",
            MailerIds.AdminPath,
            icon: "mail",
            group: "Settings",
            MailerIds.View,
            MailerIds.Manage);

        shell.Api.Map("v1", MailerApi.Map);

        // Shell 就绪后预热配置快照，确保同步 IsConfigured/Name 与 Sending 钩子立即可用。
        shell.Hooks.On(
            ShellHooks.Ready,
            static async (_, context) =>
            {
                var store = context.Services.GetRequiredService<MailerSettingsStore>();
                await store.ReadAsync(context.CancellationToken);
            },
            priority: HookPriority.Early,
            id: "warm-settings");

        shell.Hooks.Filter(
            MailHooks.Sending,
            (value, _) => value is null
                ? null
                : MailerTransport.ApplySendingPolicy(_runtimeState.Current, value),
            priority: HookPriority.Late,
            id: "sender-policy");

        shell.Hooks.On(
            MailHooks.Queued,
            static (args, context) => new ValueTask(
                context.Services.GetRequiredService<MailerLogService>().OnQueuedAsync(args, context.CancellationToken)),
            priority: HookPriority.Late,
            id: "log-queued");

        shell.Hooks.On(
            MailHooks.Sent,
            static (args, context) => new ValueTask(
                context.Services.GetRequiredService<MailerLogService>().OnSentAsync(args, context.CancellationToken)),
            priority: HookPriority.Late,
            id: "log-sent");

        shell.Hooks.On(
            MailHooks.Failed,
            static (args, context) => new ValueTask(
                context.Services.GetRequiredService<MailerLogService>().OnFailedAsync(args, context.CancellationToken)),
            priority: HookPriority.Late,
            id: "log-failed");

        shell.Jobs.AddRecurring<MailerCleanupJob>(MailerIds.CleanupJob, "35 3 * * *");
    }

    /// <inheritdoc />
    public override async Task OnUninstallingAsync(PluginLifecycleContext context, bool deleteData)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!deleteData)
        {
            return;
        }

        var locks = context.Services.GetRequiredService<IDistributedLock>();
        await using var cleanupLease = await locks.AcquireAsync(MailerIds.CleanupLock, context.CancellationToken);

        var jobs = context.Services.GetRequiredService<IJobQueue>();
        while (true)
        {
            var page = await jobs.QueryAsync(
                new JobQuery
                {
                    PluginId = MailerIds.Plugin,
                    Statuses = [JobStatus.Pending, JobStatus.Failed, JobStatus.Dead, JobStatus.Succeeded],
                    PageSize = 500,
                },
                context.CancellationToken);
            if (page.Items.Count == 0)
            {
                break;
            }

            var removed = 0;
            foreach (var job in page.Items)
            {
                removed += await jobs.DeleteAsync(job.Id, context.CancellationToken) ? 1 : 0;
            }

            if (removed == 0)
            {
                break;
            }
        }

        await using var db = new MailerDbContext(context.Services.CreatePluginDbContextOptions<MailerDbContext>(context.Plugin));
#pragma warning disable EF1003 // 表名仅由插件固定常量构成，不接受用户输入。
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + db.TablePrefix + "logs", context.CancellationToken);
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + PluginDbContext.MigrationsHistoryTableOf(MailerIds.Plugin), context.CancellationToken);
#pragma warning restore EF1003
    }
}
