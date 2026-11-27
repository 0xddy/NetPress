using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Jobs;

/// <summary><see cref="IJobQueue"/> 的 EF 实现，请求作用域。</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:标识符应采用正确的后缀", Justification = "20「后台任务」定的名字，它确实是队列")]
public sealed class JobQueue : IJobQueue
{
    private readonly NetPressDbContext _db;
    private readonly IJobRegistry _registry;
    private readonly TimeProvider _time;
    private readonly JobJson _json;
    private readonly IDatabaseProvider _provider;

    /// <summary>创建队列。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="registry">任务注册表。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="json">本 Shell 的负载序列化选项。</param>
    /// <param name="provider">数据库错误识别。</param>
    public JobQueue(NetPressDbContext db, IJobRegistry registry, TimeProvider timeProvider, JobJson json, IDatabaseProvider provider)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(provider);
        _db = db;
        _registry = registry;
        _time = timeProvider;
        _json = json;
        _provider = provider;
    }

    /// <inheritdoc />
    public Task<Job> EnqueueAsync<TPayload>(string type, TPayload payload, JobEnqueueOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var definition = Require(type);
        if (definition.PayloadType is null)
        {
            throw new ArgumentException($"任务 {type} 不带负载", nameof(payload));
        }

        if (!definition.PayloadType.IsInstanceOfType(payload))
        {
            throw new ArgumentException($"任务 {type} 的负载是 {definition.PayloadType.Name}，给的是 {payload.GetType().Name}", nameof(payload));
        }

        return InsertAsync(definition, JsonSerializer.Serialize(payload, definition.PayloadType, _json.Options), options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Job> EnqueueAsync(string type, JobEnqueueOptions? options = null, CancellationToken cancellationToken = default)
    {
        var definition = Require(type);
        if (definition.PayloadType is not null)
        {
            throw new ArgumentException($"任务 {type} 要带 {definition.PayloadType.Name} 负载", nameof(type));
        }

        return InsertAsync(definition, "{}", options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Job> EnqueueJsonAsync(string type, JsonElement payload, JobEnqueueOptions? options = null, CancellationToken cancellationToken = default)
    {
        var definition = Require(type);
        if (definition.PayloadType is null)
        {
            return InsertAsync(definition, "{}", options, cancellationToken);
        }

        try
        {
            _ = JsonSerializer.Deserialize(payload, definition.PayloadType, _json.Options) ?? throw new ArgumentException($"任务 {type} 的负载不能为空", nameof(payload));
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"任务 {type} 的负载不是合法的 {definition.PayloadType.Name}：{ex.Message}", nameof(payload), ex);
        }

        return InsertAsync(definition, payload.GetRawText(), options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Job?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<JobPage> QueryAsync(JobQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, JobQuery.MaxPageSize);
        var source = _db.Jobs.AsNoTracking().AsQueryable();
        if (query.Type is { } type)
        {
            source = source.Where(j => j.Type == type);
        }

        if (query.Statuses.Count > 0)
        {
            var statuses = query.Statuses;
            source = source.Where(j => statuses.Contains(j.Status));
        }

        if (query.PluginId is { } pluginId)
        {
            source = source.Where(j => j.PluginId == pluginId);
        }

        var total = await source.CountAsync(cancellationToken);
        var rows = await source.OrderByDescending(static j => j.CreatedAt).ThenByDescending(static j => j.Id).Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new JobPage([.. rows.Select(Map)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, int>> CountsAsync(CancellationToken cancellationToken = default) =>
        await _db.Jobs.AsNoTracking().GroupBy(static j => j.Status).Select(static g => new { Status = g.Key, Count = g.Count() }).ToDictionaryAsync(static x => x.Status, static x => x.Count, cancellationToken);

    /// <inheritdoc />
    public async Task<Job?> RetryAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        if (row.Status is JobStatus.Failed or JobStatus.Dead or JobStatus.Succeeded)
        {
            var activeKey = string.IsNullOrEmpty(row.UniqueKey) ? null : row.UniqueKey;
            if (activeKey is not null)
            {
                var existing = await _db.Jobs.AsNoTracking()
                    .Where(j => j.Id != id && j.UniqueKey == activeKey && (j.Status == JobStatus.Pending || j.Status == JobStatus.Running || j.Status == JobStatus.Failed))
                    .OrderBy(static j => j.Id).FirstOrDefaultAsync(cancellationToken);
                if (existing is not null)
                {
                    return Map(existing);
                }
            }

            var now = _time.GetUtcNow().UtcDateTime;
            try
            {
                var updated = await _db.Jobs
                    .Where(j => j.Id == id && (j.Status == JobStatus.Failed || j.Status == JobStatus.Dead || j.Status == JobStatus.Succeeded))
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(static j => j.Status, JobStatus.Pending)
                        .SetProperty(static j => j.ActiveKey, activeKey)
                        .SetProperty(static j => j.Attempts, 0)
                        .SetProperty(static j => j.RunAt, now)
                        .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                        .SetProperty(static j => j.LeaseId, (Guid?)null)
                        .SetProperty(static j => j.CompletedAt, (DateTime?)null), cancellationToken);
                if (updated > 0)
                {
                    var retried = await _db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken);
                    return retried is null ? null : Map(retried);
                }
            }
            catch (System.Data.Common.DbException ex) when (activeKey is not null && _provider.IsUniqueViolation(new DbUpdateException(string.Empty, ex)))
            {
                var existing = await _db.Jobs.AsNoTracking().Where(j => j.Id != id && j.UniqueKey == activeKey)
                    .OrderByDescending(static j => j.Id).FirstOrDefaultAsync(cancellationToken);
                if (existing is null)
                {
                    throw;
                }
                return Map(existing);
            }

            var latest = await _db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken);
            return latest is null ? null : Map(latest);
        }

        return Map(row);
    }

    /// <inheritdoc />
    public async Task<bool> MakeDueAsync(long id, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        return await _db.Jobs.Where(job => job.Id == id && (job.Status == JobStatus.Pending || job.Status == JobStatus.Failed)
                && job.RunAt > now)
            .ExecuteUpdateAsync(update => update.SetProperty(static job => job.RunAt, now), cancellationToken) > 0;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var deleted = await _db.Jobs.Where(j => j.Id == id && j.Status != JobStatus.Running).ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }

    /// <summary>把持久化行转成任务。</summary>
    /// <param name="row">行。</param>
    /// <returns>任务。</returns>
    public static Job Map(JobRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(row.Payload) ? "{}" : row.Payload);
        return new Job
        {
            Id = row.Id,
            PluginId = row.PluginId,
            Type = row.Type,
            Payload = document.RootElement.Clone(),
            UniqueKey = row.UniqueKey,
            RunAt = Utc(row.RunAt),
            Attempts = row.Attempts,
            MaxAttempts = row.MaxAttempts,
            Status = row.Status,
            LeaseUntil = row.LeaseUntil is { } lease ? Utc(lease) : null,
            LastError = row.LastError,
            CreatedAt = Utc(row.CreatedAt),
            CompletedAt = row.CompletedAt is { } completed ? Utc(completed) : null,
        };
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private JobDefinition Require(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return _registry.Find(type) ?? throw new ArgumentException($"任务类型 {type} 没有登记（或登记它的插件没有启用）", nameof(type));
    }

    private async Task<Job> InsertAsync(JobDefinition definition, string payload, JobEnqueueOptions? options, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        if (options?.UniqueKey is { Length: > 0 } key)
        {
            var existing = await _db.Jobs.AsNoTracking()
                .Where(j => j.UniqueKey == key && (j.Status == JobStatus.Pending || j.Status == JobStatus.Running || j.Status == JobStatus.Failed))
                .OrderBy(static j => j.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existing is not null)
            {
                return Map(existing);
            }
        }

        var row = new JobRecord
        {
            PluginId = definition.PluginId,
            Type = definition.Type,
            Payload = payload,
            UniqueKey = options?.UniqueKey,
            ActiveKey = string.IsNullOrEmpty(options?.UniqueKey) ? null : options.UniqueKey,
            RunAt = (options?.RunAt ?? now).UtcDateTime,
            MaxAttempts = options?.MaxAttempts ?? definition.MaxAttempts,
            Status = JobStatus.Pending,
            CreatedAt = now.UtcDateTime,
        };
        return Map(await JobInsertion.SaveAsync(_db, _provider, row, cancellationToken));
    }
}

/// <summary>每个 Shell 的任务负载 JSON 选项；插件类型的元数据随 Shell 一起回收。</summary>
public sealed class JobJson
{
    /// <summary>选项。</summary>
    public JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        // 独立 resolver 使 STJ 不把等价选项的元数据缓存与其他 Shell 合并。
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };
}
