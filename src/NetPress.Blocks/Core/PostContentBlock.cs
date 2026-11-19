using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>动态显示当前文章正文；同次渲染保留身份、密码门、正文钩子与递归边界。</summary>
public sealed class PostContentBlock : BlockRenderer
{
    internal const string RenderingKey = "netpress.postContentRendering";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var translator = PostData.Translator(context.Services);
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        if (content is null)
        {
            return context.Options.Preview || context.Options.UseTemplateExamples ? new Html("<div" + context.Wrapper("np-post-content entry-content") + "><p>" + Html.Escape(translator["PostContent.Placeholder"].Value)
                + "</p><p>" + Html.Escape(translator["PostContent.PlaceholderComposition"].Value) + "</p><p>" + Html.Escape(translator["PostContent.PlaceholderCustomTypes"].Value) + "</p></div>") : Html.Empty;
        }
        var ancestors = context.Context.GetValueOrDefault(RenderingKey) as IReadOnlySet<long> ?? new HashSet<long>();
        if (ancestors.Contains(content.Id))
        {
            return context.Options.Preview ? new Html("<div" + context.Wrapper("np-post-content entry-content") + PostData.PreviewIdentity(context, content)
                + " data-np-content-recursive=\"true\"><p>" + Html.Escape(translator["PostContent.Recursive"].Value) + "</p></div>") : Html.Empty;
        }
        var canEdit = context.Options.Preview && context.Services.GetService<IHttpContextAccessor>()?.HttpContext is { } http
            && context.Services.GetService<IContentAuthorizer>() is { } authorizer
            && await authorizer.CanAsync(http.User, ContentOperation.Edit, content, context.CancellationToken).ConfigureAwait(false);
        var gate = context.Services.GetService<IContentPasswordGate>();
        Html body;
        if (content.IsProtected && !canEdit && (gate is null || gate.IsLocked(content)))
        {
            body = context.Options.Preview ? new Html("<p>" + Html.Escape(translator["PostContent.Protected"].Value) + "</p>") : gate?.PasswordForm(content) ?? Html.Empty;
        }
        else
        {
            body = await context.RenderContentAsync(content.Body, new Dictionary<string, object?>
            {
                [RenderingKey] = new HashSet<long>(ancestors) { content.Id },
            }).ConfigureAwait(false);
            if (context.Services.GetService<IRequestContext>()?.Attachment is { } attachment && attachment.Id == content.Id)
                body = new Html(AttachmentMarkup(context, attachment) + body.Value);
        }
        body = new Html(body.Value.Replace("]]>", "]]&gt;", StringComparison.Ordinal));
        body = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Body.For(content.Type), body, content.Ref) ?? body;
        if (body.Value.Length == 0 && !context.Options.Preview)
            return Html.Empty;
        var tag = context.Block.GetString("tagName")?.ToLowerInvariant() is ("div" or "main" or "section" or "article") and var selected ? selected : "div";
        var editable = canEdit && !context.Context.ContainsKey(BlockContextKeys.Query);
        var preview = PostData.PreviewIdentity(context, content) + (context.Options.Preview ? " data-np-content-editable=\"" + (editable ? "true" : "false") + "\"" : "");
        return new Html("<" + tag + context.Wrapper("np-post-content entry-content") + preview + ">" + body.Value + "</" + tag + ">\n");
    }

    private static string AttachmentMarkup(BlockRenderContext context, MediaItem attachment)
    {
        if (!InlineImage.IsSafeSource(attachment.Url))
            return string.Empty;

        var source = Html.Escape(attachment.Url);
        var name = Html.Escape(attachment.Title.Length > 0 ? attachment.Title : attachment.FileName);
        if (attachment.IsImage)
        {
            var imageSource = source;
            var width = attachment.Width;
            var height = attachment.Height;
            if (attachment.Variants.TryGetValue("medium", out var medium) &&
                context.Services.GetService<IMediaLibrary>()?.UrlFor(attachment, "medium") is { } variantUrl && InlineImage.IsSafeSource(variantUrl))
            {
                imageSource = Html.Escape(variantUrl);
                width = medium.Width;
                height = medium.Height;
            }
            var dimensions = width > 0 && height > 0 ? FormattableString.Invariant($" width=\"{width}\" height=\"{height}\"") : string.Empty;
            name = $"<img src=\"{imageSource}\" alt=\"{Html.Escape(attachment.Alt ?? string.Empty)}\"{dimensions}>";
        }

        var media = attachment.MimeType.Split('/')[0] switch
        {
            "audio" => $"<audio controls preload=\"none\" src=\"{source}\"></audio>",
            "video" => $"<video controls preload=\"metadata\" src=\"{source}\"></video>",
            _ => $"<p class=\"attachment\"><a href=\"{source}\">{name}</a></p>",
        };
        return attachment.Description is { Length: > 0 } description ? $"{media}<p>{Html.Escape(description)}</p>" : media;
    }
}
