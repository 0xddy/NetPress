using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Admin;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Plugins.AntiSpam.Data;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Users;

namespace NetPress.Plugins.AntiSpam;

/// <summary>
/// NetPress 通用评论反垃圾插件：
/// 主题无关、支持五维封顶本地评分引擎与 Akismet v1.1 云端服务协同、原生后台人工纠偏与安全自动清理。
/// </summary>
public sealed class AntiSpamPlugin : Plugin
{
    private static readonly (string Suffix, string Title, bool IsSettings)[] Pages =
    [
        ("", "Anti-Spam", true),
        ("/logs", "Anti-Spam", false),
        ("/lists", "Anti-Spam", false),
        ("/reputation", "Anti-Spam", false),
        ("/settings", "Anti-Spam", false),
        ("/akismet", "Anti-Spam", false),
        ("/sandbox", "Anti-Spam", false),
    ];

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);

        services.AddPluginDbContext<AntiSpamDbContext>(context);
        services.AddScoped<AntiSpamSettingsStore>();
        services.AddScoped<AntiSpamReputationStore>();
        services.AddScoped<LocalScoringEngine>();
        services.TryAddSingleton<IAkismetHttpSender, DefaultAkismetHttpSender>();
        services.AddScoped<AkismetClient>();
        services.AddScoped<AntiSpamEvaluator>();
        services.AddScoped<AntiSpamPipeline>();
        services.AddScoped<AntiSpamFeedbackJob>();
        services.AddScoped<AntiSpamRecheckJob>();
        services.AddScoped<AntiSpamScanJob>();
        services.AddScoped<AntiSpamCleanupJob>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        shell.Capabilities.Add(AntiSpamIds.View, "View anti-spam dashboard and logs", CoreRoles.Administrator);
        shell.Capabilities.Add(AntiSpamIds.Manage, "Manage anti-spam settings, lists and scans", CoreRoles.Administrator);

        foreach (var (suffix, title, isSettings) in Pages)
        {
            shell.Admin.Pages.Module(new AdminModulePage
            {
                Url = AntiSpamIds.AdminPath + suffix,
                Title = title,
                Module = "admin/antispam.js",
                Style = "admin/antispam.css",
                Capabilities = [AntiSpamIds.View, AntiSpamIds.Manage],
                IsPluginSettings = isSettings,
            });
        }

        shell.Admin.Menu.AddChild(
            AdminMenuIds.Tools,
            "antispam",
            "Anti-Spam",
            AntiSpamIds.AdminPath,
            order: 48,
            capability: [AntiSpamIds.View, AntiSpamIds.Manage]);

        shell.Admin.Commands.Add(
            AntiSpamIds.Plugin + ":dashboard",
            "Anti-Spam",
            AntiSpamIds.AdminPath,
            icon: "shield",
            group: "Tools",
            AntiSpamIds.View,
            AntiSpamIds.Manage);

        shell.Api.Map("v1", AntiSpamApi.Map);

        shell.Hooks.FilterAsync(
            CommentHooks.Normalize,
            static (draft, args, context) =>
                context.Services.GetRequiredService<AntiSpamPipeline>().NormalizeAsync(draft, args, context.CancellationToken),
            priority: HookPriority.Late,
            id: "evaluate",
            after: ["netpress.comments.moderation"]);

        shell.Hooks.On(
            CommentHooks.Saving,
            static (saving, context) =>
                context.Services.GetRequiredService<AntiSpamPipeline>().SavingAsync(saving, context.CancellationToken),
            priority: int.MaxValue - 10,
            id: "discard");

        shell.Hooks.On(
            CommentHooks.Saved,
            static (saved, context) =>
                context.Services.GetRequiredService<AntiSpamPipeline>().SavedAsync(saved, context.CancellationToken),
            priority: HookPriority.Late,
            id: "record-event");

        shell.Hooks.On(
            CommentHooks.StatusChanged,
            static (changed, context) =>
                context.Services.GetRequiredService<AntiSpamPipeline>().StatusChangedAsync(changed, context.CancellationToken),
            priority: HookPriority.Late,
            id: "feedback");

        shell.Jobs.Add<AntiSpamFeedbackJob, AntiSpamFeedbackPayload>(AntiSpamIds.FeedbackJob);
        shell.Jobs.Add<AntiSpamRecheckJob, AntiSpamRecheckPayload>(AntiSpamIds.RecheckJob);
        shell.Jobs.Add<AntiSpamScanJob, AntiSpamScanPayload>(AntiSpamIds.ScanJob);
        shell.Jobs.AddRecurring<AntiSpamCleanupJob>(AntiSpamIds.CleanupJob, "20 3 * * *");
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
        await using var scanLease = await locks.AcquireAsync(AntiSpamIds.ScanLock, context.CancellationToken);
        await using var cleanupLease = await locks.AcquireAsync(AntiSpamIds.CleanupLock, context.CancellationToken);

        var jobs = context.Services.GetRequiredService<IJobQueue>();
        while (true)
        {
            var page = await jobs.QueryAsync(
                new JobQuery
                {
                    PluginId = AntiSpamIds.Plugin,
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

        await using var db = new AntiSpamDbContext(context.Services.CreatePluginDbContextOptions<AntiSpamDbContext>(context.Plugin));
        foreach (var name in new[] { "events", "reputation" })
        {
#pragma warning disable EF1003 // 表名仅由插件固定常量构成，不接受用户输入。
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + db.TablePrefix + name, context.CancellationToken);
#pragma warning restore EF1003
        }

#pragma warning disable EF1003
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + PluginDbContext.MigrationsHistoryTableOf(AntiSpamIds.Plugin), context.CancellationToken);
#pragma warning restore EF1003
    }
}
