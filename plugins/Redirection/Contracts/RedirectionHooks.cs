using Microsoft.AspNetCore.Http;
using NetPress.Hooks;

namespace NetPress.Plugins.Redirection.Contracts;

/// <summary>自定义规则条件的输入；不执行脚本或 PHP。</summary>
/// <param name="RuleId">规则标识。</param>
/// <param name="Http">当前请求。</param>
/// <param name="Value">管理员填写的条件参数。</param>
public sealed record ConditionContext(long RuleId, HttpContext Http, string Value);

/// <summary>供声明依赖本插件的扩展使用的强类型契约。</summary>
public static class RedirectionHooks
{
    /// <summary>按条件名称注册过滤器；缺省为假，返回真时使用匹配目标。</summary>
    public static readonly KeyedAsyncFilterHook<bool, ConditionContext> Condition = new("redirection.condition");
}
