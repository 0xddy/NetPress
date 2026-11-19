using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Sites;

namespace NetPress.Routing;

/// <summary>以站点独立目的保护一次提交的待审读取凭据，不依赖可填写的邮箱或偏好 cookie。</summary>
internal sealed class CommentPendingAccess : ICommentPendingAccess
{
    private readonly IHttpContextAccessor _http;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _time;
    private (CommentRef Grant, long Issued, string Token)? _issued;

    public CommentPendingAccess(IHttpContextAccessor http, IDataProtectionProvider protection, TimeProvider time, ISiteInfo site)
    {
        _http = http;
        _time = time;
        var url = new Uri(site.Current.Url, UriKind.Absolute);
        _protector = protection.CreateProtector("NetPress.CommentPendingAccess.v1", url.GetLeftPart(UriPartial.Path).TrimEnd('/'));
    }

    public string Issue(Comment comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        if (comment.Status != CommentStatus.Pending || comment.Id <= 0 || comment.ContentId <= 0)
            throw new ArgumentException("只有成功写入的待审评论可以签发凭据。", nameof(comment));
        var issued = _time.GetUtcNow().ToUnixTimeSeconds();
        var token = _protector.Protect(string.Create(CultureInfo.InvariantCulture, $"{comment.Id}:{comment.ContentId}:{issued}"));
        if (_http.HttpContext is { } http && HttpMethods.IsPost(http.Request.Method))
            _issued = (new CommentRef(comment.Id, comment.ContentId), issued, token);
        return token;
    }

    public CommentRef? Read()
    {
        if (_http.HttpContext is not { } http)
            return null;
        // 即使凭据无效，也不让带待审意图的响应复用或填充共享页面缓存。
        if (_issued.HasValue || http.User.Identities.Any(static value => value.IsAuthenticated) || http.Request.Query.ContainsKey("unapproved") || http.Request.Query.ContainsKey("moderation-hash"))
        {
            http.Features.Get<IPageCacheFeature>()?.Exclude();
            if (!http.Response.HasStarted)
                http.Response.Headers.CacheControl = "private, no-store";
        }
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        // 同一次成功提交可立即定位刚签发的评论；之后的 GET 仍必须携带完整凭据。
        if (HttpMethods.IsPost(http.Request.Method) && _issued is { } issuedGrant && issuedGrant.Issued <= now && issuedGrant.Issued > now - 600)
            return issuedGrant.Grant;
        var ids = http.Request.Query["unapproved"];
        var tokens = http.Request.Query["moderation-hash"];
        if (ids.Count != 1 || tokens.Count != 1 || tokens[0] is not { Length: > 0 and <= 2048 } token ||
            !long.TryParse(ids[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
        {
            return null;
        }

        try
        {
            var parts = _protector.Unprotect(token).Split(':');
            if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var signedId) || signedId != id ||
                !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var contentId) || contentId <= 0 ||
                !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var issued))
            {
                return null;
            }

            return issued <= now && issued > now - 600 ? new CommentRef(id, contentId) : null;
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public string Preserve(string permalink, long contentId)
    {
        ArgumentNullException.ThrowIfNull(permalink);
        var split = permalink.Split('#', 2);
        var path = split[0].Split('?', 2);
        var values = QueryHelpers.ParseQuery(path.Length == 2 ? path[1] : "");
        values.Remove("unapproved");
        values.Remove("moderation-hash");
        if (Read() is { } grant && grant.ContentId == contentId)
        {
            values["unapproved"] = grant.Id.ToString(CultureInfo.InvariantCulture);
            values["moderation-hash"] = _issued is { } issued && HttpMethods.IsPost(_http.HttpContext!.Request.Method) && issued.Grant == grant
                ? issued.Token : _http.HttpContext!.Request.Query["moderation-hash"];
        }
        return QueryHelpers.AddQueryString(path[0], values) + (split.Length == 2 ? "#" + split[1] : "");
    }
}
