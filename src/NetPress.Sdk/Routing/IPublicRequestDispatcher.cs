using Microsoft.AspNetCore.Http;

namespace NetPress.Routing;

/// <summary>在当前身份和请求作用域中重新解析公开页面，供内部重写使用；不会进入管理、API 或静态资源管线。</summary>
public interface IPublicRequestDispatcher
{
    /// <summary>处理新的站内路径，完成后恢复原始路径与查询字符串；最多嵌套八次，循环返回 508。响应开始后不可调用。</summary>
    /// <param name="http">当前请求，沿用身份与取消令牌。</param>
    /// <param name="path">以单个斜杠开头的公开页面路径，不含查询、片段或反斜杠。</param>
    /// <param name="query">目标查询字符串。</param>
    /// <returns>响应完成。</returns>
    Task DispatchAsync(HttpContext http, PathString path, QueryString query);
}
