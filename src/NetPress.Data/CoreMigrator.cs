using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NetPress.Data;

/// <summary>数据层选项，绑定配置节 <c>Data</c>。</summary>
public sealed class DataOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Data";

    /// <summary>启动时执行核心迁移（只进不退）。多实例下 EF 自带迁移锁，滚动升级不会并发执行。关掉后由 <c>netpress migrate</c> 单独跑。</summary>
    public bool MigrateOnStartup { get; set; } = true;
}

/// <summary>启动时执行核心迁移（20「部署与运维 · 升级」）；宿主把数据层注册在内核之前，所以它先于 Shell 引导运行。</summary>
public sealed partial class CoreMigrator(IServiceScopeFactory scopes, IOptions<DataOptions> options, ILogger<CoreMigrator> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.MigrateOnStartup)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        await scope.ServiceProvider.GetRequiredService<IDatabaseProvider>().MigrateAsync(db, cancellationToken);
        if (pending.Length == 0)
        {
            return;
        }

        var names = string.Join(", ", pending);
        Log.Migrated(logger, pending.Length, names);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static partial class Log
    {
        [LoggerMessage(EventId = 400, Level = LogLevel.Information, Message = "已执行 {Count} 个核心迁移：{Migrations}")]
        public static partial void Migrated(ILogger logger, int count, string migrations);
    }
}
