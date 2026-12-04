using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Caching;
using NetPress.Comments;

namespace NetPress.Theming;

/// <summary>评论表单在共享页面缓存与逐请求直出两种模式下的防伪令牌判定与懒加载字段生成。</summary>
internal static class CommentFormCsrf
{
    internal const string Endpoint = "/api/v1/account/csrf";

    /// <summary>仅在活跃共享页面缓存管线且当前请求为干净匿名访问时启用懒加载防伪令牌，避免向共享响应写入令牌或 cookie。</summary>
    internal static bool UseLazy(HttpContext http, bool authenticated, bool mustLogIn, bool remembered, long? replyId)
    {
        if (authenticated || mustLogIn || remembered || replyId.HasValue)
            return false;

        if (http.Features.Get<IPageCacheFeature>() is null)
            return false;

        if (http.RequestServices.GetService<IAntiforgery>() is null)
            return false;

        var query = http.Request.Query;
        return !query.ContainsKey("replytocom")
            && !query.ContainsKey("unapproved")
            && !query.ContainsKey("moderation-hash");
    }

    /// <summary>传统主题 <c>{% form 'comment' %}</c> 共用同一懒加载判定。</summary>
    internal static bool UseLazyForClassicForm(HttpContext http)
    {
        var authenticated = http.User.Identities.Any(static identity => identity.IsAuthenticated);
        if (authenticated)
            return false;

        var remembered = http.RequestServices.GetService<ICommenterCookies>()?.Read() is not null;
        return UseLazy(http, authenticated: false, mustLogIn: false, remembered, replyId: null);
    }

    /// <summary>生成供前端按需回填防伪令牌的空隐藏字段（字段名沿用服务端 <see cref="AntiforgeryOptions.FormFieldName"/>）。</summary>
    internal static Html LazyHiddenInput(HttpContext http)
    {
        var fieldName = http.RequestServices.GetService<IOptions<AntiforgeryOptions>>()?.Value.FormFieldName;
        if (string.IsNullOrWhiteSpace(fieldName))
            fieldName = "__RequestVerificationToken";

        var endpoint = http.Request.PathBase.HasValue
            ? http.Request.PathBase.Value!.TrimEnd('/') + Endpoint
            : Endpoint;

        return new Html("<input type=\"hidden\" name=\"" + Html.Escape(fieldName)
            + "\" value=\"\" data-np-csrf-lazy=\"" + Html.Escape(endpoint) + "\">");
    }
}
