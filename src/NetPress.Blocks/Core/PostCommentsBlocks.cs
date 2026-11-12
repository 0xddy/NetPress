using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;

namespace NetPress.Blocks;

/// <summary>当前文章的已通过评论数量，保持原生未经本地化分组的数字。</summary>
public sealed class PostCommentsCountBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        if (!context.Options.Preview && (content is null || !PostCommentsData.HasDiscussionContext(context, content)))
            return Html.Empty;
        var count = content is null ? 0 : await PostCommentsData.Scope(context).CountAsync(context, content.Id).ConfigureAwait(false);
        var wrapper = context.WrapperAttributes;
        if (context.Options.Preview && content?.Id is not > 0 && wrapper.Style is { } style)
            wrapper = wrapper with { Style = string.Join(';', style.Split(';').Where(static declaration => !declaration.TrimStart().StartsWith("text-decoration:", StringComparison.OrdinalIgnoreCase))) };
        return new Html("<div" + wrapper.ToAttributes(PostCommentsData.Classes(context, link: false)) + ">" + count.ToString(CultureInfo.InvariantCulture) + "</div>\n");
    }
}

/// <summary>评论区链接：预览可见，访客遵循评论开关与自动关闭期限，并附带读屏文章标题。</summary>
public sealed class PostCommentsLinkBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        var data = PostCommentsData.Scope(context);
        if (!context.Options.Preview && (content is null || !await data.IsOpenAsync(context, content).ConfigureAwait(false)))
            return Html.Empty;
        var permalink = content is null ? null : PostData.Permalink(context, content);
        if (permalink is null && !context.Options.Preview)
            return Html.Empty;
        var count = content is null ? 0 : await data.CountAsync(context, content.Id).ConfigureAwait(false);
        var translator = PostData.Translator(context.Services);
        string label;
        if (context.Options.Preview)
        {
            label = Html.Escape(count == 0 ? translator["PostComments.NoComments"].Value : string.Format(CultureInfo.CurrentCulture,
                translator.TranslatePlural("PostComments.Comments", "PostComments.Comments", count), count.ToString("N0", CultureInfo.CurrentCulture)));
        }
        else
        {
            var title = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(content!.Type), content.Title, content.Ref) ?? content!.Title;
            label = count == 0 ? translator["PostComments.NoCommentsWithTitle", Html.Escape(title)].Value
                : string.Format(CultureInfo.CurrentCulture, translator.TranslatePlural("PostComments.CommentsWithTitle", "PostComments.CommentsWithTitle", count),
                    count.ToString("N0", CultureInfo.CurrentCulture), Html.Escape(title));
        }
        var url = permalink is null ? "#post-comments-link-pseudo-link"
            : permalink + (context.Options.Preview || count > 0 ? "#comments" : "#respond");
        return new Html("<div" + context.Wrapper(PostCommentsData.Classes(context, link: true)) + "><a href=\"" + Html.Escape(url) + "\">" + label + "</a></div>\n");
    }
}

/// <summary>同次渲染的评论聚合与讨论设置；查询页只发一次已通过数量聚合。</summary>
internal sealed class PostCommentsData(IReadOnlyList<long> contentIds)
{
    internal const string Key = "netpress.postCommentsData";
    private readonly HashSet<long> _ids = [.. contentIds];
    private readonly Dictionary<long, Task<IReadOnlyDictionary<long, int>>> _single = [];
    private Task<IReadOnlyDictionary<long, int>>? _page;
    private Task<DiscussionSettings>? _discussion;

    internal static PostCommentsData Scope(BlockRenderContext context) =>
        context.Context.GetValueOrDefault(Key) as PostCommentsData ?? new PostCommentsData([]);

    // 媒体内容的存储状态不含父内容权限。仅附件路由已完成公开讨论的访问校验。
    internal static bool HasDiscussionContext(BlockRenderContext context, Content content) =>
        content.Type != MediaContentType.Name || context.Options.Preview ||
        context.Services.GetService<IRequestContext>()?.Attachment?.Id == content.Id;

    internal async ValueTask<int> CountAsync(BlockRenderContext context, long id)
    {
        if (id <= 0 || context.Services.GetService<ICommentStore>() is not { } comments)
            return 0;
        context.AddCacheTag(CacheTags.Content(id));
        Task<IReadOnlyDictionary<long, int>> read;
        if (_ids.Contains(id))
            read = _page ??= comments.CountsAsync(contentIds, context.CancellationToken);
        else if (!_single.TryGetValue(id, out read!))
            _single[id] = read = comments.CountsAsync([id], context.CancellationToken);
        return (await read.ConfigureAwait(false)).GetValueOrDefault(id);
    }

    internal async ValueTask<bool> IsOpenAsync(BlockRenderContext context, Content content)
    {
        if (!content.CommentsOpen || !HasDiscussionContext(context, content) ||
            context.Services.GetService<IContentTypeRegistry>()?.Find(content.Type)?.Supports.HasFlag(ContentFeature.Comments) != true)
        {
            return false;
        }
        context.AddCacheTag(CacheTags.Settings(DiscussionSettings.Key));
        _discussion ??= context.Services.GetService<ISiteOptions>()?.DiscussionAsync(context.CancellationToken) ?? Task.FromResult(new DiscussionSettings());
        return !CommentRules.IsAutoClosed(content, (await _discussion.ConfigureAwait(false)).AutoCloseDays, context.Services.GetService<TimeProvider>() ?? TimeProvider.System);
    }

    internal static string Classes(BlockRenderContext context, bool link)
    {
        var classes = link ? "np-post-comments-link" : "np-post-comments-count";
        return TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align ? classes + " " + align : classes;
    }
}
