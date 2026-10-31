using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Mail;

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
public sealed record SiteHealthCheck(string Id, string Title, SiteHealthSeverity Severity, string Badge, IReadOnlyList<string> Description);

/// <summary>站点健康总评：各检查项、分数与「良好 / 有待改进 / 有关键问题」。</summary>
/// <param name="Checks">全部检查项，按页面呈现顺序。</param>
public sealed record SiteHealthReport(IReadOnlyList<SiteHealthCheck> Checks)
{
    /// <summary>翻译器（服务组装时给；<see cref="Label"/> 经它取）。</summary>
    public ITranslator Translator { get; init; } = null!;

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
        SiteHealthSeverity.Critical => Translator["有关键问题"],
        SiteHealthSeverity.Recommended => Translator["有待改进"],
        _ => Translator["良好"],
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
public sealed class SiteHealthService(ShellHost shells, IPluginStateStore states, IPluginUpdater updater, IPluginCatalog catalog, IJobQueue jobs, IMailTransport mail, TimeProvider time, ITranslator translator)
{
    /// <summary>「性能」徽标。</summary>
    public string Performance => translator["性能"];

    /// <summary>「安全」徽标。</summary>
    public string Security => translator["安全"];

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
            var stage = error?.Step is { } step ? translator["构建到「{0}」这一步失败", step] : translator["构建失败"];
            var where = error?.PluginId is { } plugin ? translator["（插件 {0}）", plugin] : "";
            checks.Add(new SiteHealthCheck(Keys.Runtime, translator["站点运行在安全模式中"], SiteHealthSeverity.Critical, Performance,
            [
                translator["站点运行时构建失败，现在只跑内置模块与默认主题，插件的功能都不可用。"],
                translator["{0}{1}：{2}。", stage, where, error?.Message ?? translator["未知原因"]],
            ]));
        }
        else
        {
            checks.Add(new SiteHealthCheck(Keys.Runtime, translator["站点运行时构建正常"], SiteHealthSeverity.Good, Performance, [translator["当前运行时的描述版本是 {0}。", diagnostics.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)]]));
        }

        var all = await states.LoadAsync(cancellationToken);
        var suspended = all.Values.Count(static s => s.IsSuspended);
        checks.Add(suspended > 0
            ? new SiteHealthCheck(Keys.Suspended, translator["有 {0} 个插件被自动暂停", suspended], SiteHealthSeverity.Critical, Performance,
                [translator["插件出错次数达到阈值后会被自动暂停，它们的功能现在都不可用。查明原因后可以在这里恢复。"]])
            : new SiteHealthCheck(Keys.Suspended, translator["没有被自动暂停的插件"], SiteHealthSeverity.Good, Performance, [translator["插件出错次数达到阈值时会被自动暂停；目前一个都没有。"]]));

        var faulted = hooks.Faults.FaultedPlugins.Count;
        if (faulted > 0)
        {
            checks.Add(new SiteHealthCheck(Keys.Faulted, translator["有 {0} 个插件频繁出错", faulted], SiteHealthSeverity.Recommended, Performance,
                [translator["这些插件最近出错的次数已经跨过阈值，接近被自动暂停：{0}。", string.Join(translator.TranslateContext("列表分隔符", "、"), hooks.Faults.FaultedPlugins.Order(StringComparer.Ordinal))]]));
        }

        var counts = await jobs.CountsAsync(cancellationToken);
        var failedJobs = counts.GetValueOrDefault(JobStatus.Failed) + counts.GetValueOrDefault(JobStatus.Dead);
        checks.Add(failedJobs > 0
            ? new SiteHealthCheck(Keys.Jobs, string.Format(System.Globalization.CultureInfo.CurrentCulture, translator.TranslatePlural("一个计划任务已失败", "{0} 个计划任务已失败", failedJobs), failedJobs), SiteHealthSeverity.Recommended, Performance,
                [translator["站点仍然工作，但这可能意味着定时发布、更新检查之类的后台任务没有正常运行。"]])
            : new SiteHealthCheck(Keys.Jobs, translator["计划任务运行正常"], SiteHealthSeverity.Good, Performance, [translator["任务队列里没有失败的任务。"]]));

        checks.Add(mail.IsConfigured
            ? new SiteHealthCheck(Keys.Mail, translator["邮件通过 {0} 发送", mail.Name], SiteHealthSeverity.Good, Performance, [translator["找回密码、新用户与评论通知都走这个传输。"]])
            : new SiteHealthCheck(Keys.Mail, translator["没有配置邮件发送"], SiteHealthSeverity.Recommended, Performance,
                [translator["配置 Mail:Host 或 Mail:PickupDirectory 之后才能发信。现在找回密码与通知都发不出去。"]]));

        var leaked = diagnostics.Loader.CountLeaked(time.GetUtcNow(), PluginLoader.LeakGracePeriod);
        var lingering = new List<string>(2);
        if (diagnostics.RetiredAlive > 0)
        {
            lingering.Add(translator["{0} 个旧运行时仍被引用", diagnostics.RetiredAlive]);
        }

        if (leaked > 0)
        {
            lingering.Add(translator["{0} 个已卸载的插件上下文超过宽限期仍未回收", leaked]);
        }

        checks.Add(diagnostics.RetiredAlive > 0 || leaked > 0
            ? new SiteHealthCheck(Keys.Memory, translator["有旧的运行时没有释放内存"], SiteHealthSeverity.Recommended, Performance,
            [
                translator["{0}。", string.Join(translator.TranslateContext("句中分隔符", "，"), lingering)],
                translator["建议在空闲时重启应用。"],
            ])
            : new SiteHealthCheck(Keys.Memory, translator["旧的运行时都已回收"], SiteHealthSeverity.Good, Performance, [translator["插件装卸与运行时重建之后，旧的运行时与插件上下文都已释放。"]]));

        var updates = updater.Available.Count;
        checks.Add(updates > 0
            ? new SiteHealthCheck(Keys.Updates, string.Format(System.Globalization.CultureInfo.CurrentCulture, translator.TranslatePlural("有一个插件可以更新", "有 {0} 个插件可以更新", updates), updates), SiteHealthSeverity.Recommended, Security,
                [translator["插件更新常常包含安全修复。保持插件是最新版本，能让站点更安全。"]])
            : new SiteHealthCheck(Keys.Updates, translator["插件都是最新的"], SiteHealthSeverity.Good, Security, [translator["上次检查时，已安装的插件都没有可用的更新。"]]));

        var hookErrors = hooks.Statistics().Count(static s => s.Errors > 0);
        checks.Add(hookErrors > 0
            ? new SiteHealthCheck(Keys.Hooks, translator["有 {0} 个钩子处理器出过错", hookErrors], SiteHealthSeverity.Recommended, Performance,
                [translator["这些处理器自运行时重建以来抛过异常。出错的处理器会被跳过，相应的功能可能不完整。"]])
            : new SiteHealthCheck(Keys.Hooks, translator["钩子处理器没有出错"], SiteHealthSeverity.Good, Performance, [translator["自运行时重建以来，所有钩子处理器都没有抛过异常。"]]));

        var warnings = diagnostics.Report.Warnings.Count + hooks.Warnings.Count;
        checks.Add(warnings > 0
            ? new SiteHealthCheck(Keys.Warnings, translator["运行时构建有 {0} 条告警", warnings], SiteHealthSeverity.Recommended, Performance,
                [.. diagnostics.Report.Warnings, .. hooks.Warnings])
            : new SiteHealthCheck(Keys.Warnings, translator["运行时构建没有告警"], SiteHealthSeverity.Good, Performance, [translator["服务替换、钩子排序约束都没有发现问题。"]]));

        var problems = catalog.Problems.Count;
        checks.Add(problems > 0
            ? new SiteHealthCheck(Keys.Problems, translator["插件目录里有 {0} 个包读不了", problems], SiteHealthSeverity.Recommended, Security,
                [.. catalog.Problems.Select(p => translator["{0}：{1}", p.Path, p.Message])])
            : new SiteHealthCheck(Keys.Problems, translator["插件目录里的包都能读取"], SiteHealthSeverity.Good, Security, [translator["插件目录里没有清单损坏或签名不符的包。"]]));

        return new SiteHealthReport(checks) { Translator = translator };
    }
}
