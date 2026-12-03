using System.Text.Json;

namespace NetPress.Jobs;

/// <summary>外部依赖暂时不可用。保留作业失败、退避重试和死信记录，无须把故障计入插件熔断。</summary>
/// <param name="message">可用于操作记录的简要失败说明。</param>
/// <param name="innerException">来源异常。</param>
public sealed class JobRetryException(string message, Exception innerException) : Exception(message, innerException);

/// <summary>任务状态（20「后台任务」）。</summary>
public static class JobStatus
{
    /// <summary>待执行。</summary>
    public const string Pending = "pending";

    /// <summary>执行中（持有租约）。</summary>
    public const string Running = "running";

    /// <summary>成功。</summary>
    public const string Succeeded = "succeeded";

    /// <summary>失败，等待重试（<c>run_at</c> 是下次时间）。</summary>
    public const string Failed = "failed";

    /// <summary>死信：超过重试次数，等人处理。</summary>
    public const string Dead = "dead";

    /// <summary>全部状态。</summary>
    public static IReadOnlyList<string> All { get; } = [Pending, Running, Succeeded, Failed, Dead];
}

/// <summary>一个任务实例。</summary>
public sealed record Job
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>归属的插件；核心为 <c>netpress</c>。插件停用时它的任务暂停。</summary>
    public required string PluginId { get; init; }

    /// <summary>任务类型（注册表里的名字）。</summary>
    public required string Type { get; init; }

    /// <summary>负载 JSON。</summary>
    public JsonElement Payload { get; init; }

    /// <summary>去重键：同键只保留一个待执行的。</summary>
    public string? UniqueKey { get; init; }

    /// <summary>计划执行时间。</summary>
    public required DateTimeOffset RunAt { get; init; }

    /// <summary>已尝试次数。</summary>
    public int Attempts { get; init; }

    /// <summary>最多尝试次数。</summary>
    public int MaxAttempts { get; init; }

    /// <summary>状态，见 <see cref="JobStatus"/>。</summary>
    public required string Status { get; init; }

    /// <summary>租约到期时间（执行中）。</summary>
    public DateTimeOffset? LeaseUntil { get; init; }

    /// <summary>最近一次失败的原因。</summary>
    public string? LastError { get; init; }

    /// <summary>入队时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>结束时间（成功或死信）。</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>入队选项。</summary>
public sealed record JobEnqueueOptions
{
    /// <summary>计划执行时间；<see langword="null"/> 立即。</summary>
    public DateTimeOffset? RunAt { get; init; }

    /// <summary>去重键：已有同键的待执行任务时不再入队，返回已有的。</summary>
    public string? UniqueKey { get; init; }

    /// <summary>最多尝试次数；<see langword="null"/> 用注册时的值。</summary>
    public int? MaxAttempts { get; init; }
}

/// <summary>任务查询。</summary>
public sealed record JobQuery
{
    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 50;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 500;

    /// <summary>类型；<see langword="null"/> 不限。</summary>
    public string? Type { get; init; }

    /// <summary>状态；空不限。</summary>
    public IReadOnlyList<string> Statuses { get; init; } = [];

    /// <summary>归属插件；<see langword="null"/> 不限。</summary>
    public string? PluginId { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;
}

/// <summary>一页任务。</summary>
/// <param name="Items">本页。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record JobPage(IReadOnlyList<Job> Items, int Page, int PageSize, int Total);

/// <summary>处理器拿到的上下文：任务本身、本次执行的服务作用域（属于当前 Shell）。</summary>
public sealed class JobContext
{
    /// <summary>任务。</summary>
    public required Job Job { get; init; }

    /// <summary>本次执行的服务作用域。</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>第几次尝试（从 1 起）。</summary>
    public int Attempt { get; init; }

    /// <summary>取消令牌（宿主关闭或租约到期）。</summary>
    public CancellationToken CancellationToken { get; init; }
}

/// <summary>带负载的任务处理器。实例由本次执行的服务作用域构造，可以注入插件服务。</summary>
/// <typeparam name="TPayload">负载类型（JSON 可序列化）。</typeparam>
public interface IJobHandler<in TPayload>
{
    /// <summary>执行。抛异常即失败，按退避重试。</summary>
    /// <param name="payload">负载。</param>
    /// <param name="context">上下文。</param>
    /// <returns>完成任务。</returns>
    Task HandleAsync(TPayload payload, JobContext context);
}

/// <summary>不带负载的任务（周期任务通常是这种）。</summary>
public interface IJob
{
    /// <summary>执行。抛异常即失败，按退避重试。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>完成任务。</returns>
    Task RunAsync(JobContext context);
}

/// <summary>一个注册的任务类型。</summary>
/// <param name="Type">任务类型名。</param>
/// <param name="HandlerType">处理器类型（<see cref="IJobHandler{TPayload}"/> 或 <see cref="IJob"/>）。</param>
/// <param name="PayloadType">负载类型；不带负载为 <see langword="null"/>。</param>
/// <param name="Cron">周期任务的 Cron 表达式（五段，UTC）；一次性任务为 <see langword="null"/>。</param>
/// <param name="MaxAttempts">默认最多尝试次数。</param>
public sealed record JobDefinition(string Type, Type HandlerType, Type? PayloadType, string? Cron, int MaxAttempts)
{
    /// <summary>注册它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";

    /// <summary>是否周期任务。</summary>
    public bool IsRecurring => Cron is not null;
}

/// <summary>任务注册表：插件在 <c>Configure</c> 里登记处理器与周期任务；冻结后只读。</summary>
public interface IJobRegistry : IRegistry
{
    /// <summary>全部任务类型。</summary>
    IReadOnlyList<JobDefinition> All { get; }

    /// <summary>登记带负载的任务。</summary>
    /// <typeparam name="THandler">处理器。</typeparam>
    /// <typeparam name="TPayload">负载。</typeparam>
    /// <param name="type">任务类型名：小写字母开头，可含点、连字符、数字，如 <c>media.derive</c>。</param>
    /// <param name="maxAttempts">最多尝试次数。</param>
    void Add<THandler, TPayload>(string type, int maxAttempts = 5)
        where THandler : IJobHandler<TPayload>;

    /// <summary>登记周期任务，由调度器按 Cron 生成实例。</summary>
    /// <typeparam name="TJob">任务。</typeparam>
    /// <param name="type">任务类型名。</param>
    /// <param name="cron">五段 Cron 表达式（UTC），如 <c>*/5 * * * *</c>。</param>
    /// <param name="maxAttempts">最多尝试次数。</param>
    void AddRecurring<TJob>(string type, string cron, int maxAttempts = 3)
        where TJob : IJob;

    /// <summary>按名查找。</summary>
    /// <param name="type">任务类型名。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    JobDefinition? Find(string type);
}

/// <summary>任务队列：入队与查看。请求作用域服务。</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:标识符应采用正确的后缀", Justification = "20「后台任务」定的名字，它确实是队列")]
public interface IJobQueue
{
    /// <summary>入队一个带负载的任务。</summary>
    /// <typeparam name="TPayload">负载类型。</typeparam>
    /// <param name="type">任务类型名（必须已登记且负载类型匹配）。</param>
    /// <param name="payload">负载。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务（去重键命中时是已有的那个）。</returns>
    /// <exception cref="ArgumentException">类型没登记或负载类型不匹配。</exception>
    Task<Job> EnqueueAsync<TPayload>(string type, TPayload payload, JobEnqueueOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>入队一个不带负载的任务（或立刻触发一次周期任务）。</summary>
    /// <param name="type">任务类型名。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务。</returns>
    Task<Job> EnqueueAsync(string type, JobEnqueueOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>用原始 JSON 入队（命令行、API 用）：校验能反序列化成登记的负载类型。</summary>
    /// <param name="type">任务类型名。</param>
    /// <param name="payload">负载 JSON（不带负载的任务给空对象）。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务。</returns>
    /// <exception cref="ArgumentException">类型没登记或负载不合法。</exception>
    Task<Job> EnqueueJsonAsync(string type, System.Text.Json.JsonElement payload, JobEnqueueOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务；不存在为 <see langword="null"/>。</returns>
    Task<Job?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>查询一页，最新的在前。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<JobPage> QueryAsync(JobQuery query, CancellationToken cancellationToken = default);

    /// <summary>各状态的数量。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态 → 数量。</returns>
    Task<IReadOnlyDictionary<string, int>> CountsAsync(CancellationToken cancellationToken = default);

    /// <summary>把失败、死信或已完成的任务重新排队（重置尝试次数）；已有同键活动任务时返回该任务。</summary>
    /// <param name="id">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务；不存在为 <see langword="null"/>。</returns>
    Task<Job?> RetryAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>让预约或等待重试的任务提前到期。保留尝试次数和去重键；执行中或已结束的任务不变。</summary>
    Task<bool> MakeDueAsync(long id, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>删除（执行中的不能删）。</summary>
    /// <param name="id">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);
}

/// <summary>任务执行器，每个 Shell 一份：领取并执行待执行的任务，按 Cron 生成周期任务。宿主的工作者按周期调用，命令行的 <c>job run</c> 也用它。</summary>
public interface IJobRunner
{
    /// <summary>按注册的 Cron 把到点的周期任务入队（同一时点只入一次）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>入队的数量。</returns>
    Task<int> ScheduleDueAsync(CancellationToken cancellationToken = default);

    /// <summary>领取并执行待执行的任务（先回收过期租约），直到没有或达到上限。</summary>
    /// <param name="max">最多执行几个。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行的数量（成功与失败都算）。</returns>
    Task<int> RunPendingAsync(int max = 10, CancellationToken cancellationToken = default);
}

/// <summary>核心任务的类型名。</summary>
public static class CoreJobs
{
    /// <summary>每分钟：把到点的定时内容发布。</summary>
    public const string PublishScheduled = "content.publish-scheduled";

    /// <summary>每天：清理回收站里放了太久的内容。</summary>
    public const string CleanupTrash = "content.cleanup-trash";

    /// <summary>按需：回填某个内容类型的字段索引。负载 <see cref="ReindexFields"/>。</summary>
    public const string ReindexFields = "content.reindex-fields";

    /// <summary>按需：回填某个分类法的术语字段索引。负载 <see cref="ReindexTermFields"/>。</summary>
    public const string ReindexTermFields = "term.reindex-fields";

    /// <summary>每天：分批清理已过期保留期的已完成和死信任务记录。</summary>
    public const string Prune = "jobs.prune";
}

/// <summary><see cref="CoreJobs.ReindexFields"/> 的负载。</summary>
/// <param name="Type">内容类型。</param>
public sealed record ReindexFields(string Type);

/// <summary><see cref="CoreJobs.ReindexTermFields"/> 的负载。</summary>
/// <param name="Taxonomy">分类法。</param>
public sealed record ReindexTermFields(string Taxonomy);
