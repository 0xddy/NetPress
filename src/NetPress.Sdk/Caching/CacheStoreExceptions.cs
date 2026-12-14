namespace NetPress.Caching;

/// <summary>外部缓存存储当前不可用时的统一异常（继承 <see cref="IOException"/>，供业务路径优雅回源降级）。</summary>
public class CacheStoreUnavailableException : IOException
{
    /// <summary>使用指定的错误消息初始化异常。</summary>
    /// <param name="message">错误说明。</param>
    public CacheStoreUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>使用指定的错误消息和内部异常初始化异常。</summary>
    /// <param name="message">错误说明。</param>
    /// <param name="innerException">导致当前故障的内部异常。</param>
    public CacheStoreUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>稳定的机器可读错误码。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>是否由运行期熔断直接快退触发（可用于抑制重复错误日志风暴）。</summary>
    public bool IsCircuitOpen { get; init; }
}

/// <summary>在显式严格模式下抛出，用于阻止业务缓存路径静默回源降级。</summary>
public sealed class CacheStoreStrictException : Exception
{
    /// <summary>使用指定的错误消息初始化异常。</summary>
    /// <param name="message">错误说明。</param>
    public CacheStoreStrictException(string message)
        : base(message)
    {
    }

    /// <summary>使用指定的错误消息和内部异常初始化异常。</summary>
    /// <param name="message">错误说明。</param>
    /// <param name="innerException">导致当前故障的内部异常。</param>
    public CacheStoreStrictException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>稳定的机器可读错误码。</summary>
    public string? ErrorCode { get; init; }
}

/// <summary>缓存存储显式连通性探测结果。</summary>
/// <param name="Healthy">是否连通且可用。</param>
/// <param name="ErrorCode">失败时的稳定错误码。</param>
/// <param name="Message">已本地化或安全的错误说明。</param>
public sealed record CacheStoreProbeResult(bool Healthy, string? ErrorCode = null, string? Message = null);

/// <summary>供显式清理操作（如手动清空缓存）使用的外部缓存即时探测契约。</summary>
public interface ICacheStoreHealthProbe
{
    /// <summary>当前探测器覆盖的缓存存储键集合（例如 <c>redis</c>、<c>core.redis</c>）。</summary>
    IReadOnlyCollection<string> StoreNames { get; }

    /// <summary>对后端执行实时连通性探测（不走降级旁路）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果。</returns>
    Task<CacheStoreProbeResult> ProbeAsync(CancellationToken cancellationToken = default);
}
