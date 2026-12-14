using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Diagnostics;
using NetPress.Jobs;
using NetPress.Kernel.Diagnostics;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Mail;
using NetPress.Search;

namespace NetPress.Admin.Services;

/// <summary>站点健康检查项的结果分级（同 WordPress 站点健康的 critical / recommended / good）。</summary>
public enum SiteHealthSeverity
{
    /// <summary>没有问题。</summary>
    Good,

    /// <summary>推荐的改进。</summary>
    Recommended,

    /// <summary>关键问题。</summary>
    Critical,
}

/// <summary>一项站点健康检查的结果。</summary>
/// <param name="Id">检查项键（也是页面上折叠面板 id 的一部分）。</param>
/// <param name="Title">标题（有问题时写问题，没问题时写通过的说法）。</param>
/// <param name="Severity">分级。</param>
/// <param name="Badge">标签徽标：「性能」或「安全」。</param>
/// <param name="Description">展开后的说明段落。</param>
public sealed record SiteHealthCheck(string Id, string Title, SiteHealthSeverity Severity, string Badge, IReadOnlyList<string> Description)
{
    /// <summary>可选操作按钮文本。</summary>
    public string? ActionLabel { get; init; }

    /// <summary>可选站内操作路径。</summary>
    public string? ActionUrl { get; init; }

    /// <summary>查看或触发操作所需的权限能力。</summary>
    public string? RequiredCapability { get; init; }
}

/// <summary>站点健康总评：各检查项、分数与「良好 / 有待改进 / 有关键问题」。</summary>
/// <param name="Checks">全部检查项，按页面呈现顺序。</param>
public sealed record SiteHealthReport(IReadOnlyList<SiteHealthCheck> Checks)
{
    /// <summary>翻译器（服务组装时给；<see cref="Label"/> 经它取）。</summary>
    public IStringLocalizer Translator { get; init; } = null!;

    /// <summary>关键问题。</summary>
    public IReadOnlyList<SiteHealthCheck> Critical => [.. Checks.Where(static c => c.Severity == SiteHealthSeverity.Critical)];

    /// <summary>推荐的改进。</summary>
    public IReadOnlyList<SiteHealthCheck> Recommended => [.. Checks.Where(static c => c.Severity == SiteHealthSeverity.Recommended)];

    /// <summary>通过的检查。</summary>
    public IReadOnlyList<SiteHealthCheck> Passed => [.. Checks.Where(static c => c.Severity == SiteHealthSeverity.Good)];

    /// <summary>需要处理的项数（关键 + 推荐）。</summary>
    public int IssueCount => Checks.Count(static c => c.Severity != SiteHealthSeverity.Good);

    /// <summary>总评分级：有关键问题即关键，只有推荐项为推荐，否则良好。</summary>
    public SiteHealthSeverity Overall =>
        Checks.Any(static c => c.Severity == SiteHealthSeverity.Critical) ? SiteHealthSeverity.Critical
        : Checks.Any(static c => c.Severity == SiteHealthSeverity.Recommended) ? SiteHealthSeverity.Recommended
        : SiteHealthSeverity.Good;

    /// <summary>总评文字。</summary>
    public string Label => Overall switch
    {
        SiteHealthSeverity.Critical => Translator["SiteHealth.CriticalIssues"].Value,
        SiteHealthSeverity.Recommended => Translator["Dashboard.ShouldBeImproved"].Value,
        _ => Translator["Dashboard.Good"].Value,
    };

    /// <summary>
    /// 0–100 的分数，画进度圆环用。算法同 WordPress 站点健康：关键问题按 1.5 计，推荐项按 0.5 计失分，
    /// 分母是检查项总数（关键项按 1.5 计）。
    /// </summary>
    public int Score
    {
        get
        {
            var critical = Checks.Count(static c => c.Severity == SiteHealthSeverity.Critical);
            var recommended = Checks.Count(static c => c.Severity == SiteHealthSeverity.Recommended);
            var good = Checks.Count - critical - recommended;
            var total = good + recommended + (critical * 1.5);
            if (total <= 0)
            {
                return 100;
            }

            var failed = (recommended * 0.5) + (critical * 1.5);
            return Math.Clamp(100 - (int)Math.Ceiling(failed / total * 100), 0, 100);
        }
    }
}

/// <summary>
/// 站点健康检查（仪表盘「站点健康状态」小工具与诊断页「状态」标签共用，保证两边数字一致）：
/// 运行时是否安全模式、插件熔断 / 故障、失败的任务、邮件有没有配置、未回收的旧运行时与插件上下文、可用更新、钩子出错、构建告警、插件目录问题。
/// 只读内核快照，不刷新插件目录（刷新是诊断页自己的事）。请求作用域。
/// </summary>
public sealed class SiteHealthService(
    ShellHost shells,
    IPluginStateStore states,
    IPluginUpdater updater,
    IPluginCatalog catalog,
    IJobQueue jobs,
    IMailTransport mail,
    TimeProvider time,
    IStringLocalizer translator,
    ISearchIndexManager? search = null,
    IEnumerable<ISiteHealthContributor>? contributors = null,
    ILogger<SiteHealthService>? logger = null)
{
    /// <summary>「性能」徽标。</summary>
    public string Performance => translator["SiteHealth.Performance"].Value;

    /// <summary>「安全」徽标。</summary>
    public string Security => translator["SiteHealth.Security"].Value;

    /// <summary>检查项键。</summary>
    public static class Keys
    {
        /// <summary>运行时（安全模式）。</summary>
        public const string Runtime = "runtime";

        /// <summary>被熔断暂停的插件。</summary>
        public const string Suspended = "suspended";

        /// <summary>故障中的插件。</summary>
        public const string Faulted = "faulted";

        /// <summary>失败的任务。</summary>
        public const string Jobs = "jobs";

        /// <summary>邮件发送。</summary>
        public const string Mail = "mail";

        /// <summary>全文搜索引擎。</summary>
        public const string Search = "search";

        /// <summary>未回收的旧运行时与插件上下文。</summary>
        public const string Memory = "memory";

        /// <summary>插件更新。</summary>
        public const string Updates = "updates";

        /// <summary>钩子处理器出错。</summary>
        public const string Hooks = "hooks";

        /// <summary>构建告警。</summary>
        public const string Warnings = "warnings";

        /// <summary>插件目录问题。</summary>
        public const string Problems = "problems";
    }

    /// <summary>跑一遍全部检查。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>总评。</returns>
    public async Task<SiteHealthReport> EvaluateAsync(CancellationToken cancellationToken = default)
    {
        var diagnostics = shells.Diagnostics();
        var hooks = shells.Current.Hooks;
        var checks = new List<SiteHealthCheck>(10);

        if (diagnostics.IsSafeMode)
        {
            var error = shells.SafeMode?.Error;
            var stage = error?.Step is { } step ? translator["DiagnosticsPage.TheBuildFailedAtStep", step].Value : translator["DiagnosticsPage.BuildFailed"].Value;
            var where = error?.PluginId is { } plugin ? translator["DiagnosticsPage.Plugin", plugin].Value : "";
            checks.Add(new SiteHealthCheck(Keys.Runtime, translator["SiteHealth.TheSiteIsRunningInSafeMode"].Value, SiteHealthSeverity.Critical, Performance,
            [
                translator["SiteHealth.TheSiteRuntimeFailedToBuildOnlyBuiltInModules"].Value,
                translator["SiteHealth.Label", stage, where, error?.Message ?? translator["SiteHealth.UnknownReason"].Value].Value,
            ]));
        }
        else
        {
            checks.Add(new SiteHealthCheck(Keys.Runtime, translator["SiteHealth.TheSiteRuntimeBuiltSuccessfully"].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.TheDescriptorVersionOfTheCurrentRuntimeIs", diagnostics.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)].Value]));
        }

        var all = await states.LoadAsync(cancellationToken);
        var suspended = all.Values.Count(static s => s.IsSuspended);
        checks.Add(suspended > 0
            ? new SiteHealthCheck(Keys.Suspended, translator["SiteHealth.PluginsHaveBeenPausedAutomatically", suspended].Value, SiteHealthSeverity.Critical, Performance,
                [translator["SiteHealth.PausedPluginsHelp"].Value])
            : new SiteHealthCheck(Keys.Suspended, translator["SiteHealth.NoPluginsHaveBeenPausedAutomatically"].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.NoPausedPluginsHelp"].Value]));

        var faulted = hooks.Faults.FaultedPlugins.Count;
        if (faulted > 0)
        {
            checks.Add(new SiteHealthCheck(Keys.Faulted, translator["SiteHealth.PluginsAreErroringFrequently", faulted].Value, SiteHealthSeverity.Recommended, Performance,
                [translator["SiteHealth.ThesePluginsHaveRecentlyCrossedTheErrorThresholdAndAre", string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), hooks.Faults.FaultedPlugins.Order(StringComparer.Ordinal))].Value]));
        }

        var counts = await jobs.CountsAsync(cancellationToken);
        var failedJobs = counts.GetValueOrDefault(JobStatus.Failed) + counts.GetValueOrDefault(JobStatus.Dead);
        checks.Add(failedJobs > 0
            ? new SiteHealthCheck(Keys.Jobs, string.Format(System.Globalization.CultureInfo.CurrentCulture, translator.TranslatePlural("SiteHealth.AScheduledTaskHasFailed", "SiteHealth.AScheduledTaskHasFailed", failedJobs), failedJobs), SiteHealthSeverity.Recommended, Performance,
                [translator["SiteHealth.TheSiteStillWorksButThisMayMeanBackgroundJobs"].Value])
            : new SiteHealthCheck(Keys.Jobs, translator["SiteHealth.ScheduledJobsAreRunningNormally"].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.ThereAreNoFailedJobsInTheQueue"].Value]));

        checks.Add(mail.IsConfigured
            ? new SiteHealthCheck(Keys.Mail, translator["SiteHealth.EmailIsSentThrough", mail.Name].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.PasswordRecoveryNewUserAndCommentNotificationsAllUseThis"].Value])
            : new SiteHealthCheck(Keys.Mail, translator["SiteHealth.EmailSendingIsNotConfigured"].Value, SiteHealthSeverity.Recommended, Performance,
                [translator["SiteHealth.EmailCanOnlyBeSentAfterMailHostOrMail"].Value]));

        if (search is not null)
        {
            var searchStatus = await search.GetStatusAsync(cancellationToken);
            var providerLabel = searchStatus.Provider switch
            {
                "database" => translator["SearchIndex.ProviderDatabase"].Value,
                "meilisearch" => translator["SearchIndex.ProviderMeilisearch"].Value,
                _ => searchStatus.Provider,
            };
            var docCount = searchStatus.DocumentCount?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "0";
            checks.Add(searchStatus.Healthy
                ? new SiteHealthCheck(Keys.Search, translator["SiteHealth.SearchEngineHealthy", providerLabel].Value, SiteHealthSeverity.Good, Performance,
                    [translator["SiteHealth.SearchEngineHealthyDetail", providerLabel, docCount].Value])
                : new SiteHealthCheck(Keys.Search, translator["SiteHealth.SearchEngineUnhealthy", providerLabel].Value, SiteHealthSeverity.Recommended, Performance,
                    [translator["SiteHealth.SearchEngineUnhealthyDetail", searchStatus.Message ?? translator["SiteHealth.UnknownReason"].Value].Value]));
        }

        var leaked = diagnostics.Loader.CountLeaked(time.GetUtcNow(), PluginLoader.LeakGracePeriod);
        var lingering = new List<string>(2);
        if (diagnostics.RetiredLingering > 0)
        {
            lingering.Add(translator["SiteHealth.OldRuntimesAreStillReferenced", diagnostics.RetiredLingering].Value);
        }

        if (leaked > 0)
        {
            lingering.Add(translator["SiteHealth.UnloadedPluginContextsHaveNotBeenCollectedAfterTheGrace", leaked].Value);
        }

        checks.Add(diagnostics.RetiredLingering > 0 || leaked > 0
            ? new SiteHealthCheck(Keys.Memory, translator["SiteHealth.SomeOldRuntimesHaveNotReleasedMemory"].Value, SiteHealthSeverity.Recommended, Performance,
            [
                translator["MediaAction.Label", string.Join(translator.TranslateContext("句中分隔符", "Punctuation.ClauseSeparator"), lingering)].Value,
                translator["SiteHealth.RestartingTheApplicationWhenItIsIdleIsRecommended"].Value,
            ])
            : new SiteHealthCheck(Keys.Memory, translator["SiteHealth.AllOldRuntimesHaveBeenReclaimed"].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.AfterPluginsWereInstalledOrRemovedAndTheRuntimeWas"].Value]));

        var updates = updater.Available.Count;
        checks.Add(updates > 0
            ? new SiteHealthCheck(Keys.Updates, string.Format(System.Globalization.CultureInfo.CurrentCulture, translator.TranslatePlural("SiteHealth.OnePluginHasAnUpdateAvailable", "SiteHealth.OnePluginHasAnUpdateAvailable", updates), updates), SiteHealthSeverity.Recommended, Security,
                [translator["SiteHealth.PluginUpdatesOftenIncludeSecurityFixesKeepingYourPluginsUp"].Value])
            : new SiteHealthCheck(Keys.Updates, translator["SiteHealth.AllPluginsAreUpToDate"].Value, SiteHealthSeverity.Good, Security, [translator["SiteHealth.AtTheLastCheckNoneOfTheInstalledPluginsHad"].Value]));

        var hookErrors = hooks.Statistics().Count(static s => s.Errors > 0);
        checks.Add(hookErrors > 0
            ? new SiteHealthCheck(Keys.Hooks, translator["SiteHealth.HookHandlersHaveErrored", hookErrors].Value, SiteHealthSeverity.Recommended, Performance,
                [translator["SiteHealth.TheseHandlersHaveThrownExceptionsSinceTheRuntimeWasRebuilt"].Value])
            : new SiteHealthCheck(Keys.Hooks, translator["SiteHealth.NoHookHandlersHaveFailed"].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.NoHookHandlerHasThrownAnExceptionSinceTheRuntime"].Value]));

        var warnings = diagnostics.Report.Warnings.Count + hooks.Warnings.Count;
        checks.Add(warnings > 0
            ? new SiteHealthCheck(Keys.Warnings, translator["SiteHealth.TheRuntimeBuildHasWarnings", warnings].Value, SiteHealthSeverity.Recommended, Performance,
                [.. diagnostics.Report.Warnings, .. hooks.Warnings])
            : new SiteHealthCheck(Keys.Warnings, translator["SiteHealth.TheRuntimeBuildHasNoWarnings"].Value, SiteHealthSeverity.Good, Performance, [translator["SiteHealth.NoProblemsWereFoundWithServiceReplacementsOrHookOrdering"].Value]));

        var problems = catalog.Problems.Count;
        checks.Add(problems > 0
            ? new SiteHealthCheck(Keys.Problems, translator["SiteHealth.PackagesInThePluginDirectoryCannotBeRead", problems].Value, SiteHealthSeverity.Recommended, Security,
                [.. catalog.Problems.Select(p => translator["Announce.Label", p.Path, p.Message].Value)])
            : new SiteHealthCheck(Keys.Problems, translator["SiteHealth.AllPackagesInThePluginDirectoryCanBeRead"].Value, SiteHealthSeverity.Good, Security, [translator["SiteHealth.NoPackageInThePluginDirectoryHasABrokenManifest"].Value]));

        if (contributors is not null)
        {
            foreach (var item in SiteHealthEvaluator.Collect(contributors, logger))
            {
                var severity = item.Status == SiteHealthStatus.Degraded ? SiteHealthSeverity.Recommended : SiteHealthSeverity.Good;
                var badge = string.Equals(item.Category, "security", StringComparison.OrdinalIgnoreCase) ? Security : Performance;
                var description = string.IsNullOrWhiteSpace(item.Description) ? Array.Empty<string>() : new[] { item.Description };
                var safeActionUrl = IsSafeSitePath(item.ActionUrl) ? item.ActionUrl : null;
                checks.Add(new SiteHealthCheck(item.Id, item.Title, severity, badge, description)
                {
                    ActionLabel = safeActionUrl is null ? null : item.ActionLabel,
                    ActionUrl = safeActionUrl,
                    RequiredCapability = item.RequiredCapability,
                });
            }
        }

        return new SiteHealthReport(checks) { Translator = translator };
    }

    private static bool IsSafeSitePath(string? url) =>
        !string.IsNullOrWhiteSpace(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal);
}
