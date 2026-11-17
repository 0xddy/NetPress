using Microsoft.Extensions.Localization;
using NetPress.Api;

namespace NetPress.Plugins.Redirection;

/// <summary>可安全公开的插件业务失败，字段名与错误码稳定。</summary>
public sealed class RedirectionException : Exception
{
    public RedirectionException() : this("The operation could not be completed.") { }
    public RedirectionException(string message) : base(message) { }
    public RedirectionException(string message, Exception innerException) : base(message, innerException) { }
    public RedirectionException(string code, string message, int statusCode = 400, string? field = null) : base(message)
    {
        Code = code;
        StatusCode = statusCode;
        Field = field;
    }

    public string Code { get; } = "redirection.invalid";
    public int StatusCode { get; } = 400;
    public string? Field { get; }
}

/// <summary>复用宿主统一异常边界与请求编号，仅映射本插件声明的安全错误。</summary>
internal sealed class RedirectionProblemMapper(IStringLocalizerFactory factory) : IExceptionProblemMapper
{
    public ExceptionProblem? Map(Exception exception)
    {
        if (exception is not RedirectionException problem)
            return null;
        var detail = factory.Create(RedirectionIds.Plugin, "")[problem.Message].Value;
        return new ExceptionProblem(problem.StatusCode, problem.Code, detail)
        {
            FieldErrors = problem.Field is { } field ? new Dictionary<string, string[]> { [field] = [detail] } : null,
        };
    }
}
