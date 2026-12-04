using System.Globalization;
using Fluid;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Theming.Liquid;
using NetPress.Theming.Views;

namespace NetPress.Theming;

/// <summary>独立评论表单：主题可覆盖片段，提交仍经过已有注册地址与防伪校验。</summary>
internal sealed class CommentFormRenderer : ICommentFormRenderer
{
    private readonly ThemeRuntime _theme;
    private readonly IHttpContextAccessor _http;
    private readonly IFormRegistry _forms;
    private readonly ISiteOptions _options;
    private readonly IContentTypeRegistry _types;
    private readonly IContentPasswordGate _passwords;
    private readonly IPermalinkRouter _router;
    private readonly ContentViewFactory _views;
    private readonly TimeProvider _time;
    private readonly IFluidTemplate _template;

    public CommentFormRenderer(ThemeRuntime theme, IHttpContextAccessor http, IFormRegistry forms, ISiteOptions options,
        IContentTypeRegistry types, IContentPasswordGate passwords, IPermalinkRouter router, ContentViewFactory views, TimeProvider time)
    {
        _theme = theme;
        _http = http;
        _forms = forms;
        _options = options;
        _types = types;
        _passwords = passwords;
        _router = router;
        _views = views;
        _time = time;
        if (!theme.Options.Parser.TryParse("{% render 'parts/post-comments-form' %}", out _template!, out var error))
            throw new InvalidOperationException(error);
    }

    public async ValueTask<Html> RenderAsync(Content content, BlockWrapperAttributes wrapper, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(wrapper);
        if (_http.HttpContext is not { } http || _forms.Find("comment") is not { } form || content.Id <= 0 ||
            !content.CommentsOpen || _types.Find(content.Type)?.Supports.HasFlag(ContentFeature.Comments) != true || _passwords.IsLocked(content))
        {
            return Html.Empty;
        }
        var attachment = content.Type == MediaContentType.Name;
        if (attachment && http.RequestServices.GetService<IRequestContext>()?.Attachment?.Id != content.Id)
        {
            return Html.Empty;
        }
        var discussion = await _options.DiscussionAsync(cancellationToken).ConfigureAwait(false);
        if (CommentRules.IsAutoClosed(content, discussion.AutoCloseDays, _time))
            return Html.Empty;
        var path = _router.PermalinkFor(content) ?? http.Request.Path.Value ?? "/";
        var canonical = path.Split('?', 2);
        var onOwner = string.Equals(http.Request.Path.Value, canonical[0], StringComparison.Ordinal)
            && (canonical.Length == 1 || QueryHelpers.ParseQuery(canonical[1]).All(pair =>
                http.Request.Query.TryGetValue(pair.Key, out var actual) && actual.SequenceEqual(pair.Value)));
        onOwner |= attachment;
        var page = onOwner && int.TryParse(http.Request.Query["cpage"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : 0;
        var pendingAccess = http.RequestServices.GetService<ICommentPendingAccess>();
        if (onOwner && pendingAccess is not null)
            path = pendingAccess.Preserve(path, content.Id);
        CommentsView? comments = null;
        var replyId = onOwner && long.TryParse(http.Request.Query["replytocom"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedReply) && parsedReply > 0 ? parsedReply : (long?)null;
        if (replyId.HasValue || onOwner && pendingAccess?.Read()?.ContentId == content.Id)
            comments = await _views.CommentsAsync(content.Id, path, page, replyId, cancellationToken).ConfigureAwait(false);
        var returnUrl = CommentLinks.PageFor(path, page, "");
        var authenticated = http.User.Identities.Any(static identity => identity.IsAuthenticated);
        var mustLogIn = discussion.RequireLogin && !authenticated;
        var moderation = onOwner && comments?.HasPending == true && http.Request.Query.ContainsKey("unapproved");
        var context = new TemplateContext(_theme.Options.TemplateOptions) { AllowModelMembers = false };
        var model = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["wrapper"] = new Html((wrapper with { Id = wrapper.Id ?? "respond" }).ToAttributes("comment-respond")),
            ["needs_respond_anchor"] = wrapper.Id is not null && wrapper.Id != "respond",
            ["action"] = form.Action,
            ["method"] = form.Method,
            ["content_id"] = content.Id,
            ["field_prefix"] = "np-comment-" + content.Id.ToString(CultureInfo.InvariantCulture) + "-" + (wrapper.Id ?? "respond"),
            ["return_url"] = returnUrl,
            ["authenticated"] = authenticated,
            ["must_log_in"] = mustLogIn,
            ["require_name_email"] = discussion.RequireNameEmail,
            ["login_url"] = "/account/login?returnUrl=" + Uri.EscapeDataString(returnUrl),
            ["moderation"] = moderation,
            ["parent_id"] = comments?.ReplyTo?.Id,
            ["reply_to"] = comments?.ReplyTo?.AuthorName,
            ["cancel_url"] = comments?.CancelReplyUrl ?? CommentLinks.PageFor(path, page),
            ["csrf"] = Html.Empty,
        };
        await CommentFormIdentity.PopulateAsync(model, http, discussion, cancellationToken).ConfigureAwait(false);
        var remembered = model.TryGetValue("remembered", out var rememberedValue) && rememberedValue is true;
        var lazyCsrf = false;
        if (!mustLogIn)
        {
            if (CommentFormCsrf.UseLazy(http, authenticated, mustLogIn, remembered, replyId))
            {
                lazyCsrf = true;
                model["csrf"] = CommentFormCsrf.LazyHiddenInput(http);
            }
            else
            {
                var token = http.RequestServices.GetService<IAntiforgery>()?.GetAndStoreTokens(http);
                // 即使请求已带 cookie，不允许包含请求令牌的正文进入任意共享响应缓存。
                http.Response.Headers.CacheControl = "no-store";
                model["csrf"] = token is null ? Html.Empty : new Html("<input type=\"hidden\" name=\"" + Html.Escape(token.FormFieldName) + "\" value=\"" + Html.Escape(token.RequestToken) + "\">");
            }
        }
        if (!mustLogIn && http.RequestServices.GetService<CommentReplyAssets>() is { } assets)
        {
            if (lazyCsrf || CommentRules.ThreadDepth(discussion) > 1)
                assets.Enqueue();
            if (moderation)
                assets.EnqueueModerationStyle();
        }
        context.SetValue("comment_form", model);
        context.SetValue("csrf_field", model["csrf"]);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await _template.RenderAsync(writer, ThemeRuntime.Encoder, context).ConfigureAwait(false);
        return new Html(writer.ToString());
    }
}
