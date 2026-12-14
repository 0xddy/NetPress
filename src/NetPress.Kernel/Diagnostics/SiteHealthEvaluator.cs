using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Diagnostics;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Diagnostics;

/// <summary>聚合当前 Shell 中登记的组件健康快照；单个贡献者异常会被隔离并记为降级。</summary>
public static partial class SiteHealthEvaluator
{
    /// <summary>从宿主当前就绪 Shell 安全采集健康快照（通过 <c>Enter</c>/<c>Exit</c> 防止并发热重载时容器被提前释放）。</summary>
    /// <param name="shells">宿主 Shell 管理器。</param>
    /// <param name="logger">可选日志器。</param>
    /// <returns>按标识排序的健康快照列表。</returns>
    public static IReadOnlyList<SiteHealthContribution> CollectFromHost(ShellHost shells, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(shells);
        if (!shells.IsReady)
        {
            return [];
        }

        ShellContext shell;
        try
        {
            shell = shells.Enter();
        }
        catch (InvalidOperationException)
        {
            return [];
        }

        try
        {
            using var scope = shell.Services.CreateScope();
            return Collect(scope.ServiceProvider, logger);
        }
        finally
        {
            shell.Exit();
        }
    }

    /// <summary>从服务提供者解析 <see cref="ISiteHealthContributor"/> 并聚合快照。</summary>
    /// <param name="services">作用域或根服务提供者。</param>
    /// <param name="logger">可选日志器。</param>
    /// <returns>按标识排序的健康快照列表。</returns>
    public static IReadOnlyList<SiteHealthContribution> Collect(IServiceProvider services, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Collect(services.GetServices<ISiteHealthContributor>(), logger);
    }

    /// <summary>枚举贡献者并聚合非空健康快照。</summary>
    /// <param name="contributors">健康贡献者集合。</param>
    /// <param name="logger">可选日志器。</param>
    /// <returns>按标识排序的健康快照列表。</returns>
    public static IReadOnlyList<SiteHealthContribution> Collect(IEnumerable<ISiteHealthContributor> contributors, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        Dictionary<string, SiteHealthContribution> results = new(StringComparer.Ordinal);
        foreach (var contributor in contributors)
        {
            SiteHealthContribution? snapshot;
            try
            {
                snapshot = contributor.GetSnapshot();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    ContributorFailed(logger, contributor.GetType().FullName ?? contributor.GetType().Name, error);
                }

                var fallbackId = "health-contributor:" + contributor.GetType().Name;
                snapshot = new SiteHealthContribution(fallbackId, SiteHealthStatus.Degraded, fallbackId, error.Message)
                {
                    ErrorCode = "health.contributor_error",
                };
            }

            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Id))
            {
                continue;
            }

            results[snapshot.Id] = snapshot;
        }

        return [.. results.Values.OrderBy(static c => c.Id, StringComparer.Ordinal)];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "健康检查贡献者 {Contributor} 采集快照失败。")]
    private static partial void ContributorFailed(ILogger logger, string contributor, Exception error);
}
