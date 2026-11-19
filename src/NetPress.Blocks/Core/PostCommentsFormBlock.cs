using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>评论表单块：编辑器仅示意，访客交给主题的同一评论提交管线。</summary>
public sealed class PostCommentsFormBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        var example = context.Options.UseTemplateExamples && content is null;
        if (context.Options.Preview || example)
        {
            var translator = PostData.Translator(context.Services);
            var id = "comment-" + (context.Block.Id ?? "preview");
            var supported = content is null || context.Services.GetService<IContentTypeRegistry>()?.Find(content.Type)?.Supports.HasFlag(ContentFeature.Comments) == true;
            var user = context.Services.GetService<ICurrentUser>();
            var authorizer = context.Services.GetService<IContentAuthorizer>();
            var editable = content?.Id is > 0 && supported && user is not null && authorizer is not null &&
                await authorizer.CanAsync(user.Principal, ContentOperation.Edit, content, context.CancellationToken).ConfigureAwait(false);
            var identity = " data-np-comment-owner=\"" + (content?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "") + "\" data-np-comment-type=\"" + Html.Escape(content?.Type) +
                "\" data-np-comment-version=\"" + (content?.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "0") + "\" data-np-comment-title=\"" + Html.Escape(content?.Title) +
                "\" data-np-comment-editable=\"" + (editable ? "true" : "false") + "\" data-np-comments-open=\"" + (content?.CommentsOpen == false ? "closed" : "open") + "\" data-np-comments-supported=\"" + (supported ? "true" : "false") + "\"";
            return new Html("<div" + context.Wrapper(Classes(context)) + identity + "><div class=\"comment-respond\"><h3 class=\"comment-reply-title\">" +
                Html.Escape(translator["PostCommentsForm.LeaveReply"].Value) + "</h3><form class=\"comment-form\" novalidate><p><label for=\"" + Html.Escape(id) + "\">" +
                Html.Escape(translator["Rows.Comment"].Value) + "</label><textarea id=\"" + Html.Escape(id) + "\" name=\"comment\" cols=\"45\" rows=\"8\" readonly></textarea></p>" +
                "<p class=\"form-submit wp-block-button\"><input type=\"submit\" class=\"wp-block-button__link\" aria-disabled=\"true\"" + (example ? " disabled" : "") + " value=\"" +
                Html.Escape(translator["Comments.PostComment"].Value) + "\"></p></form></div><span" + (example ? "" : " class=\"screen-reader-text\"") + ">" +
                Html.Escape(translator["PostCommentsForm.DisabledInEditor"].Value) + "</span></div>\n");
        }
        if (content is null || context.Services.GetService<ICommentFormRenderer>() is not { } forms)
            return Html.Empty;
        context.AddCacheTag(CacheTags.Content(content.Id));
        context.AddCacheTag(CacheTags.Settings(DiscussionSettings.Key));
        var wrapper = context.WrapperAttributes;
        wrapper = wrapper with { Classes = [Classes(context), .. wrapper.Classes] };
        return await forms.RenderAsync(content, wrapper, context.CancellationToken).ConfigureAwait(false);
    }

    private static string Classes(BlockRenderContext context) => TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align
        ? "np-post-comments-form " + align : "np-post-comments-form";
}
