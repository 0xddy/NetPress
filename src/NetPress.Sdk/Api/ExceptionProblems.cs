namespace NetPress.Api;

/// <summary>异常的安全公开说明；仅在 HTTP 边界转换为 Problem Details，不改变已有业务结果。</summary>
/// <param name="StatusCode">400–599 的 HTTP 状态码。</param>
/// <param name="Code">稳定的机器错误码，不随语言变化。</param>
/// <param name="Detail">允许直接向用户公开的说明；不得包含密钥、查询或内部堆栈。</param>
public sealed record ExceptionProblem(int StatusCode, string Code, string Detail)
{
    /// <summary>字段路径与公开说明；与旧的 errors 字符串数组并存。</summary>
    public IReadOnlyDictionary<string, string[]>? FieldErrors { get; init; }

    /// <summary>建议等待的秒数；仅用于提示，不表示写请求可以自动重试。</summary>
    public int? RetryAfterSeconds { get; init; }
}

/// <summary>插件在 Shell 服务中注册的异常翻译器；仅在失败路径解析，按注册顺序取首个非空结果。</summary>
public interface IExceptionProblemMapper
{
    /// <summary>将已知异常转换为安全公开说明；不认识时返回空。不得执行恢复写入。</summary>
    /// <param name="exception">原始异常。</param>
    /// <returns>公开说明，或空以继续下一个翻译器。</returns>
    ExceptionProblem? Map(Exception exception);
}
