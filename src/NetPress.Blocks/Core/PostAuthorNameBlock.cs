using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>只读显示当前文章作者姓名；缺少文章上下文时才使用作者归档。</summary>
public sealed class PostAuthorNameBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var translator = PostData.Translator(context.Services);
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        var preview = context.Options.Preview || context.Options.UseTemplateExamples && content is null;
        var typeName = context.Context.GetValueOrDefault(BlockContextKeys.ContentType) as string ?? content?.Type;
        var unsupported = typeName is not null && context.Services.GetService<IContentTypeRegistry>()?.Find(typeName) is { } type
            && !type.Supports.HasFlag(ContentFeature.Author);
        if (unsupported)
        {
            if (!preview)
                return Html.Empty;
            return new Html("<div" + context.Wrapper("np-post-author-name") + ">" + Html.Escape(translator["PostAuthorName.UnsupportedType", typeName!].Value) + "</div>\n");
        }

        User? author = null;
        if (content?.AuthorId is { } authorId)
        {
            var scope = context.Context.GetValueOrDefault(PostAuthorReadScope.Key) as PostAuthorReadScope ?? new PostAuthorReadScope([]);
            author = await scope.ReadAsync(context, authorId).ConfigureAwait(false);
        }
        else if (PostData.ContentId(context.Context) is null && context.Services.GetService<IRequestContext>() is { IsAuthorArchive: true } request)
        {
            author = request.Author;
        }
        if (author is null && !preview)
            return Html.Empty;
        if (author is not null)
            context.AddCacheTag("user:" + author.Id.ToString(CultureInfo.InvariantCulture));
        var name = Html.Escape(author?.DisplayName is { Length: > 0 } display ? display
            : preview ? translator["PostAuthorName.Title"].Value : "");
        if (context.Block.GetBoolean("isLink"))
        {
            var url = preview ? "#author-pseudo-link" : author is not null ? context.Services.GetService<IPermalinkRouter>()?.AuthorArchiveFor(author.Slug) : null;
            if (url is not null)
            {
                var target = preview ? "" : " target=\"" + Html.Escape(context.Block.GetString("linkTarget") ?? "_self") + "\"";
                name = "<a class=\"np-post-author-name__link\" href=\"" + Html.Escape(url) + "\"" + target + ">" + name + "</a>";
            }
        }
        var classes = "np-post-author-name" + (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align ? " " + align : "");
        return new Html("<div" + context.Wrapper(classes) + ">" + name + "</div>\n");
    }
}
