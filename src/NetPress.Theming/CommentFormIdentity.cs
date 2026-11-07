using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Comments;
using NetPress.Localization;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Theming;

/// <summary>独立区块和传统主题评论区共用身份提示与浏览器回填，资料一律作为普通字符串输出。</summary>
internal static class CommentFormIdentity
{
    internal static async ValueTask PopulateAsync(Dictionary<string, object?> model, HttpContext http, DiscussionSettings discussion, CancellationToken cancellationToken)
    {
        var services = http.RequestServices;
        var translator = services.GetService<IStringLocalizer>() ?? I18n.Source;
        var authenticated = http.User.Identities.Any(static identity => identity.IsAuthenticated);
        var cookies = services.GetService<ICommenterCookies>();
        if (!discussion.ShowCommentCookiesOptIn)
            cookies?.Write(null);
        var remembered = !authenticated && discussion.ShowCommentCookiesOptIn ? cookies?.Read() : null;
        model["authenticated"] = authenticated;
        model["show_cookies_opt_in"] = discussion.ShowCommentCookiesOptIn;
        model["author_name"] = remembered?.Name ?? "";
        model["author_email"] = remembered?.Email ?? "";
        model["author_url"] = remembered?.Url ?? "";
        model["remembered"] = remembered is not null;
        model["required_message"] = translator["PostCommentsForm.RequiredFields"].Value;
        model["field_prefix"] = model.GetValueOrDefault("field_prefix") ?? "np-comment-" + Convert.ToString(model.GetValueOrDefault("content_id"), CultureInfo.InvariantCulture);
        if (authenticated)
        {
            var user = services.GetService<ICurrentUser>() is { } current ? await current.GetUserAsync(cancellationToken).ConfigureAwait(false) : null;
            model["logged_in_text"] = string.Format(CultureInfo.CurrentCulture, translator["PostCommentsForm.LoggedInAs"].Value, user?.DisplayName ?? http.User.Identity?.Name ?? "");
            model["profile_url"] = "/admin/account";
            if (services.GetService<IFormRegistry>()?.Find("logout") is { } logout)
            {
                model["logout_action"] = logout.Action;
                model["logout_method"] = logout.Method;
            }
        }
        var leaveReply = translator["PostCommentsForm.LeaveReply"].Value;
        model["default_reply_title"] = leaveReply;
        model["reply_title"] = model.GetValueOrDefault("reply_to") is string reply
            ? string.Format(CultureInfo.CurrentCulture, translator["PostCommentsForm.ReplyTo"].Value, reply)
            : leaveReply;
    }
}
