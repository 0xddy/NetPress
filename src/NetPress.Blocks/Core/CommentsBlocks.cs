using System.Globalization;
using System.Text;
using NetPress.Comments;

namespace NetPress.Blocks;

/// <summary>可编辑评论容器；旧式区块仍经相同评论读取、权限与表单管线。</summary>
public sealed class CommentsBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var data = await CommentBlockData.ReadAsync(context).ConfigureAwait(false);
        if (data.Content is null && !context.Options.Preview && !data.Example)
            return Html.Empty;
        var legacy = context.Block.GetBoolean("legacy");
        if (data is { Visible: false, Content: { } content })
        {
            if (legacy)
                return Html.Empty;

            // 密码锁定时只保留作者已有的静态标题，不进入动态评论模板。
            var headings = context.Block.Children.Where(static child => child.Type == "core/heading" &&
                child.Children.Count == 0 && child.Bindings is null or { Count: 0 }).ToArray();
            if (headings.Length == 0)
                return Html.Empty;
            var isOpen = await PostCommentsData.Scope(context).IsOpenAsync(context, content).ConfigureAwait(false);
            if (!isOpen && await data.CountAsync(context).ConfigureAwait(false) == 0)
                return Html.Empty;

            var locked = await context.RenderContentAsync(new BlockTree { Blocks = headings }).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(locked.Value) ? Html.Empty : Wrap(context, locked, legacy: false);
        }

        if (legacy || HasTemplate(context.Block))
            await data.PageAsync(context).ConfigureAwait(false);
        if (!context.Options.Preview && !data.Example && data.Content?.CommentsOpen != true && await data.CountAsync(context).ConfigureAwait(false) == 0)
            return Html.Empty;
        var shared = new Dictionary<string, object?> { [CommentBlockData.Key] = data };
        var inner = legacy
            ? await context.RenderContentAsync(new BlockTree { Blocks = CommentBlockData.DefaultTemplate(context.Block.Id ?? "legacy-comments") }, shared).ConfigureAwait(false)
            : await context.RenderChildrenAsync(shared).ConfigureAwait(false);
        return Wrap(context, inner, legacy);
    }

    private static Html Wrap(BlockRenderContext context, Html inner, bool legacy)
    {
        var tag = context.Block.GetString("tagName") is "section" or "aside" ? context.Block.GetString("tagName")! : "div";
        return new Html("<" + tag + context.Wrapper("np-block-comments wp-block-comments" + (legacy ? " wp-block-post-comments" : "")) + ">" + inner.Value + "</" + tag + ">\n");
    }

    private static bool HasTemplate(Block block) => block.Children.Any(child => child.Type is "core/comment-template" or "core/comments-pagination" || HasTemplate(child));
}

/// <summary>一份区块模板按评论上下文渲染；达到讨论显示层数后平铺后续回复。</summary>
public sealed class CommentTemplateBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var data = await CommentBlockData.ReadAsync(context).ConfigureAwait(false);
        if (!data.Visible)
            return Html.Empty;
        var page = await data.PageAsync(context).ConfigureAwait(false);
        var items = (context.Options.Preview || data.Example) && data.Content is null ? CommentBlockData.Samples(context, data.Settings) : page.Items;
        if (items.Count == 0)
            return Html.Empty;
        var all = CommentBlockData.Flatten(items).ToArray();
        var authors = new PostAuthorReadScope([.. all.Where(value => value.UserId.HasValue).Select(value => value.UserId!.Value).Distinct()]);
        var avatars = new AvatarReadScope();
        var html = new StringBuilder("<ol").Append(context.Wrapper("np-comment-template wp-block-comment-template")).Append('>');
        var pending = new Stack<(CommentNode? Node, int Depth, string? Close)>();
        foreach (var root in items.Reverse())
            pending.Push((root, 1, null));
        var visited = new HashSet<long>();
        while (pending.TryPop(out var item))
        {
            if (item.Close is { } close)
            { html.Append(close); continue; }
            var node = item.Node!;
            if (!visited.Add(node.Comment.Id))
                continue;
            var values = new Dictionary<string, object?>
            {
                [CommentBlockData.Key] = data,
                [BlockContextKeys.CommentId] = node.Comment.Id,
                [BlockContextKeys.Comment] = node.Comment,
                [CommentBlockData.DepthKey] = item.Depth,
                [PostAuthorReadScope.Key] = authors,
                [AvatarReadScope.Key] = avatars,
            };
            var body = await context.RenderChildrenAsync(values).ConfigureAwait(false);
            html.Append("<li class=\"wp-block-comment comment").Append(node.Comment.UserId.HasValue ? " byuser" : "")
                .Append(node.Comment.UserId == data.Content?.AuthorId && node.Comment.UserId.HasValue ? " bypostauthor" : "")
                .Append("\" id=\"comment-").Append(node.Comment.Id.ToString(CultureInfo.InvariantCulture)).Append("\" data-np-comment-id=\"")
                .Append(node.Comment.Id.ToString(CultureInfo.InvariantCulture)).Append("\" data-np-comment-depth=\"").Append(item.Depth.ToString(CultureInfo.InvariantCulture)).Append("\">").Append(body.Value);
            if (node.Replies.Count == 0)
            { html.Append("</li>"); continue; }
            var nested = item.Depth < data.Depth;
            if (nested)
                html.Append("<ol class=\"children\">");
            else
                html.Append("</li>");
            if (nested)
                pending.Push((null, 0, "</ol></li>"));
            foreach (var reply in node.Replies.Reverse())
                pending.Push((reply, Math.Min(data.Depth, item.Depth + 1), null));
        }
        return new Html(html.Append("</ol>\n").ToString());
    }
}

/// <summary>评论分页容器，明确下传箭头，空子项不输出导航。</summary>
public sealed class CommentsPaginationBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var data = await CommentBlockData.ReadAsync(context).ConfigureAwait(false);
        if (!data.Visible)
            return Html.Empty;
        var children = await context.RenderChildrenAsync(new Dictionary<string, object?> { [CommentBlockData.Key] = data, ["comments/paginationArrow"] = context.Block.GetString("paginationArrow") ?? "none" }).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(children.Value))
            return Html.Empty;
        var vertical = context.Block.GetString("orientation") == "vertical";
        var justify = context.Block.GetString("justifyContent") switch { "center" => "center", "right" => "flex-end", "space-between" => "space-between", _ => "flex-start" };
        var style = "display:flex;flex-direction:" + (vertical ? "column" : "row") + ";justify-content:" + justify + ";flex-wrap:" + (context.Block.GetBoolean("flexWrap", true) ? "wrap" : "nowrap") + ";" + context.WrapperAttributes.Style;
        return new Html("<nav" + (context.WrapperAttributes with { Style = style }).ToAttributes("np-comments-pagination wp-block-comments-pagination") + " aria-label=\"" + Html.Escape(PostData.Translator(context.Services)["CommentsBlock.Pagination"].Value) + "\">" + children.Value + "</nav>\n");
    }
}
