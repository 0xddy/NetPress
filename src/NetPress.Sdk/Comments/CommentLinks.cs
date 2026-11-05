using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace NetPress.Comments;

/// <summary>评论页、评论锚点和回复链接共用的查询串处理，不破坏朴素固定链接。</summary>
public static class CommentLinks
{
    /// <summary>评论页链接；0 表示站点默认页，1 以上明确指定页号。</summary>
    public static string PageFor(string permalink, int page = 0, string fragment = "comments") =>
        Build(permalink, page, null, fragment);

    /// <summary>定位评论；页号明确保留，不依赖站点默认页。</summary>
    public static string ForComment(string permalink, long commentId, int page = 0) =>
        Build(permalink, page, null, "comment-" + commentId.ToString(CultureInfo.InvariantCulture));

    /// <summary>回复某条评论，保留当前评论页并指向表单。</summary>
    public static string ReplyFor(string permalink, long commentId, int page = 0) =>
        Build(permalink, page, commentId, "respond");

    private static string Build(string permalink, int page, long? reply, string fragment)
    {
        ArgumentNullException.ThrowIfNull(permalink);
        ArgumentNullException.ThrowIfNull(fragment);
        var path = permalink.Split('#', 2)[0];
        if (path.Length == 0)
            path = "/";
        var split = path.Split('?', 2);
        var values = QueryHelpers.ParseQuery(split.Length == 2 ? split[1] : "");
        values.Remove("cpage");
        values.Remove("replytocom");
        if (page > 0)
            values["cpage"] = page.ToString(CultureInfo.InvariantCulture);
        if (reply is > 0)
            values["replytocom"] = reply.Value.ToString(CultureInfo.InvariantCulture);
        return QueryHelpers.AddQueryString(split[0], values) + (fragment.Length == 0 ? "" : "#" + Uri.EscapeDataString(fragment));
    }
}
