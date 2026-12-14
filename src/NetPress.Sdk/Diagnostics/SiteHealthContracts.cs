namespace NetPress.Diagnostics;

/// <summary>组件运行健康状态。</summary>
public enum SiteHealthStatus
{
    /// <summary>运行正常。</summary>
    Healthy = 0,

    /// <summary>组件已降级或不可达，主站点仍可继续提供回源服务。</summary>
    Degraded = 1,
}

/// <summary>插件或核心组件对外暴露的运行期健康快照。</summary>
/// <param name="Id">组件稳定标识（如 <c>netpress.redis-cache</c>）。</param>
/// <param name="Status">当前健康状态。</param>
/// <param name="Title">已本地化的状态标题。</param>
/// <param name="Description">已本地化的详细说明与故障上下文。</param>
public sealed record SiteHealthContribution(
    string Id,
    SiteHealthStatus Status,
    string Title,
    string? Description = null)
{
    /// <summary>站点健康分类：<c>performance</c> 或 <c>security</c>。</summary>
    public string? Category { get; init; } = "performance";

    /// <summary>稳定的机器可读错误码（不含敏感连接信息）。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>最近一次失败的时间（UTC）。</summary>
    public DateTimeOffset? LastFailedAt { get; init; }

    /// <summary>持续处于降级状态的起始时间（UTC）。</summary>
    public DateTimeOffset? DegradedSince { get; init; }

    /// <summary>自恢复以来连续失败次数。</summary>
    public int ConsecutiveFailures { get; init; }

    /// <summary>后台处理入口按钮文本。</summary>
    public string? ActionLabel { get; init; }

    /// <summary>后台处理入口站内相对路径。</summary>
    public string? ActionUrl { get; init; }

    /// <summary>查看或点击操作入口所需的权限能力。</summary>
    public string? RequiredCapability { get; init; }
}

/// <summary>向宿主健康检查、后台站点健康与诊断接口提供非阻塞的运行期状态快照。</summary>
public interface ISiteHealthContributor
{
    /// <summary>读取当前内存中的健康快照；未启用或尚未完成首次检查时返回 <see langword="null"/>，禁止在调用内发起阻塞网络 I/O。</summary>
    /// <returns>健康快照，或 <see langword="null"/>。</returns>
    SiteHealthContribution? GetSnapshot();
}
