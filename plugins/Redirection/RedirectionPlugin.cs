using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Plugins.Redirection.Data;
using NetPress.Plugins.Redirection.Transfer;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Plugins.Redirection;

/// <summary>重定向插件：只经 SDK 接入宿主，数据和管理资源随安装包分发。</summary>
public sealed class RedirectionPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddPluginDbContext<RedirectionDbContext>(context);
        services.AddScoped<RedirectionStore>();
        services.AddSingleton<RedirectionCacheMode>();
        services.AddScoped<RedirectionRuntime>();
        services.AddScoped<UrlMonitor>();
        services.AddScoped<IContentCommitParticipant>(static provider => provider.GetRequiredService<UrlMonitor>());
        services.AddScoped<IExceptionProblemMapper, RedirectionProblemMapper>();
        services.AddScoped<TransferManager>();
        services.AddSingleton<IRedirectionTransfer, RedirectionTransfer>();
        services.AddSingleton<RemotePassThrough>();
        services.AddSingleton<RedirectProbe>();
        services.AddScoped<RedirectionMaintenance>();
    }

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(RedirectionIds.View, "查看重定向规则", CoreRoles.Administrator);
        shell.Capabilities.Add(RedirectionIds.Edit, "管理重定向规则和分组", CoreRoles.Administrator);
        shell.Capabilities.Add(RedirectionIds.Logs, "查看重定向日志", CoreRoles.Administrator);
        shell.Capabilities.Add(RedirectionIds.DeleteLogs, "清理重定向日志", CoreRoles.Administrator);
        shell.Capabilities.Add(RedirectionIds.Settings, "修改重定向设置", CoreRoles.Administrator);
        shell.Capabilities.Add(RedirectionIds.Import, "导入重定向数据", CoreRoles.Administrator);
        shell.Capabilities.Add(RedirectionIds.Export, "导出重定向数据", CoreRoles.Administrator);
        foreach (var (path, title, capability) in new[]
        {
            ("", "重定向", RedirectionIds.View), ("/groups", "分组", RedirectionIds.View),
            ("/site", "站点", RedirectionIds.Settings), ("/log", "重定向日志", RedirectionIds.Logs),
            ("/404s", "404 日志", RedirectionIds.Logs), ("/import", "导入", RedirectionIds.Import),
            ("/export", "导出", RedirectionIds.Export), ("/options", "选项", RedirectionIds.Settings),
            ("/support", "支持", RedirectionIds.View),
        })
        {
            shell.Admin.Pages.Module(new AdminModulePage
            {
                Url = "/admin/redirection" + path,
                Title = title,
                Module = "admin/redirection.js",
                Style = "admin/redirection.css",
                Capabilities = [capability],
                IsPluginSettings = path == "/options",
            });
        }
        shell.Admin.Menu.AddChild(AdminMenuIds.Tools, "redirection", "重定向", "/admin/redirection", order: 45, capability: RedirectionIds.View);
        shell.Api.Map("v1", RedirectionApi.Map);
        shell.Hooks.Takeover(RequestHooks.Starting, static (http, context) => context.Services.GetRequiredService<RedirectionRuntime>().StartingAsync(http, context.CancellationToken), priority: 0, id: "starting");
        shell.Hooks.Takeover(RequestHooks.Intercept, static (resolved, context) => context.Services.GetRequiredService<RedirectionRuntime>().ResolvedAsync(resolved, context.CancellationToken), priority: 50, id: "resolved");
        shell.Hooks.On(RequestHooks.Completed, static (completed, context) => context.Services.GetRequiredService<RedirectionRuntime>().CompletedAsync(completed, context.CancellationToken), id: "completed");
        shell.Hooks.On(ContentHooks.Saved, static (change, context) => context.Services.GetRequiredService<UrlMonitor>().SavedAsync(change, context.CancellationToken), id: "content-url");
        shell.Hooks.On(ContentHooks.Deleted, static (content, context) => context.Services.GetRequiredService<UrlMonitor>().DeletedAsync(content, context.CancellationToken), id: "content-deleted");
        shell.Hooks.On(SettingsHooks.Changed.For("netpress.permalinks"), static (_, context) => context.Services.GetRequiredService<UrlMonitor>().QueueMaintenanceAsync(context.CancellationToken), id: "permalinks-url");
        shell.Hooks.On(SettingsHooks.Changed.For(ReadingSettings.Key), static (_, context) => context.Services.GetRequiredService<UrlMonitor>().QueueMaintenanceAsync(context.CancellationToken), id: "reading-url");
        shell.Hooks.On(TermHooks.Saved, static (_, context) => context.Services.GetRequiredService<UrlMonitor>().QueueMaintenanceAsync(context.CancellationToken), id: "term-url");
        shell.Hooks.On(TermHooks.Deleted, static (_, context) => context.Services.GetRequiredService<UrlMonitor>().QueueMaintenanceAsync(context.CancellationToken), id: "term-deleted-url");
        shell.Hooks.On(UserHooks.Saved, static (_, context) => context.Services.GetRequiredService<UrlMonitor>().QueueMaintenanceAsync(context.CancellationToken), id: "author-url");
        shell.Jobs.Add<UrlMonitor, UrlChangeJob>(UrlMonitor.ChangeJob);
        shell.Jobs.AddRecurring<RedirectionMaintenance>(UrlMonitor.MaintenanceJob, "17 * * * *");
    }

    public override async Task OnActivatedAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Services.GetRequiredService<UrlMonitor>().QueueMaintenanceAsync(context.CancellationToken);
    }

    public override async Task OnUninstallingAsync(PluginLifecycleContext context, bool deleteData)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!deleteData)
            return;
        await using var lease = await context.Services.GetRequiredService<IDistributedLock>().AcquireAsync("netpress.redirection:url-monitor", context.CancellationToken);
        var jobs = context.Services.GetRequiredService<IJobQueue>();
        while (true)
        {
            var page = await jobs.QueryAsync(new JobQuery { PluginId = RedirectionIds.Plugin, Statuses = [JobStatus.Pending, JobStatus.Failed, JobStatus.Dead, JobStatus.Succeeded], PageSize = 500 }, context.CancellationToken);
            if (page.Items.Count == 0)
                break;
            var removed = 0;
            foreach (var job in page.Items)
                removed += await jobs.DeleteAsync(job.Id, context.CancellationToken) ? 1 : 0;
            if (removed == 0)
                break;
        }
        await using var db = new RedirectionDbContext(context.Services.CreatePluginDbContextOptions<RedirectionDbContext>(context.Plugin));
        foreach (var name in new[] { "rules", "groups", "logs", "content_urls", "configuration" })
        {
#pragma warning disable EF1003 // 表名仅由插件固定常量构成，不接受用户输入。
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + db.TablePrefix + name, context.CancellationToken);
#pragma warning restore EF1003
        }
#pragma warning disable EF1003
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + PluginDbContext.MigrationsHistoryTableOf(RedirectionIds.Plugin), context.CancellationToken);
#pragma warning restore EF1003
    }
}
