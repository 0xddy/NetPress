namespace NetPress.Data.Entities;

/// <summary>任务表 <c>jobs</c>（20「后台任务」）。</summary>
public sealed class JobRecord
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>归属插件。</summary>
    public required string PluginId { get; set; }

    /// <summary>任务类型。</summary>
    public required string Type { get; set; }

    /// <summary>负载 JSON。</summary>
    public required string Payload { get; set; }

    /// <summary>去重键。</summary>
    public string? UniqueKey { get; set; }

    /// <summary>活动任务的唯一占位；任务成功或进入死信后释放，公开去重键仍保留。</summary>
    public string? ActiveKey { get; set; }

    /// <summary>周期实例的唯一身份；完成后仍保留，防止同一期再次入队。</summary>
    public string? ScheduleKey { get; set; }

    /// <summary>计划执行时间（UTC）。</summary>
    public DateTime RunAt { get; set; }

    /// <summary>已尝试次数。</summary>
    public int Attempts { get; set; }

    /// <summary>最多尝试次数。</summary>
    public int MaxAttempts { get; set; }

    /// <summary>状态。</summary>
    public required string Status { get; set; }

    /// <summary>租约到期（UTC）。</summary>
    public DateTime? LeaseUntil { get; set; }

    /// <summary>当前执行者的租约标识；每次领取重新生成，只有持有它的执行者能写回状态。</summary>
    public Guid? LeaseId { get; set; }

    /// <summary>最近失败原因。</summary>
    public string? LastError { get; set; }

    /// <summary>入队时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>结束时间（UTC）。</summary>
    public DateTime? CompletedAt { get; set; }
}
