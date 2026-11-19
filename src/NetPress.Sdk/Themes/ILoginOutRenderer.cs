using NetPress.Blocks;

namespace NetPress.Themes;

/// <summary>主题提供的登录链接、内嵌登录表单或当前访客的登出表单。</summary>
public interface ILoginOutRenderer
{
    /// <summary>使用已注册的账号表单与防伪令牌呈现；无当前请求时为空。</summary>
    /// <param name="displayLoginAsForm">匿名时显示内嵌登录表单。</param>
    /// <param name="redirectToCurrent">账号链接操作完成后返回当前网址；内嵌登录表单始终返回当前网址。</param>
    /// <param name="wrapper">经区块能力校验的外观。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>当前访客可用的 HTML；含令牌的结果不能进入共享缓存。</returns>
    ValueTask<Html> RenderAsync(bool displayLoginAsForm, bool redirectToCurrent, BlockWrapperAttributes wrapper, CancellationToken cancellationToken = default);
}
