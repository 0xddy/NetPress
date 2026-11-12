using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>评论容器的共享读取与上下文，一页正文、作者和头像只读取一次。</summary>
internal sealed class CommentBlockData(Content? content, DiscussionSettings settings, string path, bool visible, int requestedPage, long ownUserId = 0, long pendingCommentId = 0, bool example = false)
{
    internal const string Key = "netpress.commentBlockData";
    internal const string DepthKey = "netpress.commentDepth";
    private Task<CommentThreadPage>? _page;
    private Task<int>? _count;
    internal Content? Content { get; } = content;
    internal DiscussionSettings Settings { get; } = settings;
    internal string Path { get; } = path;
    internal bool Visible { get; } = visible;
    internal bool Example { get; } = example;
    internal int Depth => CommentRules.ThreadDepth(Settings);

    internal static async Task<CommentBlockData> ReadAsync(BlockRenderContext context)
    {
        if (context.Context.GetValueOrDefault(Key) is CommentBlockData known && known.Content?.Id == PostData.ContentId(context.Context))
            return known;
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        if (content is not null && !PostCommentsData.HasDiscussionContext(context, content))
            content = null;
        var settings = context.Services.GetService<ISiteOptions>() is { } options
            ? await options.DiscussionAsync(context.CancellationToken).ConfigureAwait(false) : new DiscussionSettings();
        context.AddCacheTag(CacheTags.Settings(DiscussionSettings.Key));
        if (content is not null)
            context.AddCacheTag(CacheTags.Content(content.Id));
        var example = context.Options.UseTemplateExamples && content is null;
        var visible = example || context.Options.Preview || content is not null && !(context.Services.GetService<IContentPasswordGate>()?.IsLocked(content) ?? content.IsProtected);
        var path = content is null ? "/" : PostData.Permalink(context, content) ?? "/";
        var http = context.Services.GetService<IHttpContextAccessor>()?.HttpContext;
        var principal = context.Services.GetService<ICurrentUser>()?.Principal;
        var ownUserId = !context.Options.Preview && principal?.Identities.Any(static value => value.IsAuthenticated) == true ? principal.GetUserId() ?? 0 : 0;
        var access = !context.Options.Preview && visible && content is not null ? context.Services.GetService<ICommentPendingAccess>() : null;
        var grant = access?.Read();
        if (access is not null)
            path = access.Preserve(path, content!.Id);
        var page = !context.Options.Preview && int.TryParse(http?.Request.Query["cpage"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number : settings.DefaultLastPage ? int.MaxValue : 1;
        return new CommentBlockData(content, settings, path, visible, page, ownUserId, grant?.ContentId == content?.Id ? grant?.Id ?? 0 : 0, example);
    }

    internal Task<CommentThreadPage> PageAsync(BlockRenderContext context) => _page ??= ReadPageAsync(context);

    private async Task<CommentThreadPage> ReadPageAsync(BlockRenderContext context)
    {
        // 原生编辑器 REST 预览始终有至多 100 个根评论的页额，且不依赖前台线程开关。
        var size = context.Options.Preview ? Settings.Paginate ? Math.Clamp(Settings.CommentsPerPage, 1, 100) : 100 : Settings.Paginate ? Settings.CommentsPerPage : 0;
        if (!Visible || Content?.Id is not > 0 || context.Services.GetService<ICommentStore>() is not { } store)
            return new CommentThreadPage([], 1, size, 0, 0);
        var order = Settings.NewestFirst ? CommentOrder.NewestFirst : CommentOrder.OldestFirst;
        if (store is ICommentThreadStore threads)
        {
            return await threads.QueryThreadAsync(new CommentThreadQuery(Content.Id, requestedPage, size, order)
            { ChronologicalPages = true, Threaded = context.Options.Preview || Depth > 1, IncludeOwnPending = !context.Options.Preview }, context.CancellationToken).ConfigureAwait(false);
        }

        var all = await store.TreeAsync(Content.Id, context.CancellationToken).ConfigureAwait(false);
        var items = context.Options.Preview || Depth > 1 ? all : [.. Flatten(all).OrderBy(value => value.CreatedAt).ThenBy(value => value.Id).Select(value => new CommentNode(value, []))];
        var count = items.Count;
        var page = size <= 0 ? 1 : Math.Clamp(requestedPage, 1, Math.Max(1, (int)Math.Ceiling(count / (double)size)));
        var selected = size <= 0 ? items.ToList() : items.Skip((page - 1) * size).Take(size).ToList();
        if (order == CommentOrder.NewestFirst)
            selected.Reverse();
        return new CommentThreadPage(selected, page, size, count, Flatten(all).Count());
    }

    internal async Task<int> CountAsync(BlockRenderContext context)
    {
        if (_page is not null)
            return (await _page.ConfigureAwait(false)).ApprovedCount;
        _count ??= ReadCountAsync(context);
        return await _count.ConfigureAwait(false);
    }

    private async Task<int> ReadCountAsync(BlockRenderContext context) => Content?.Id is > 0 && context.Services.GetService<ICommentStore>() is { } store
        ? (await store.CountsAsync([Content.Id], context.CancellationToken).ConfigureAwait(false)).GetValueOrDefault(Content.Id) : 0;

    internal static IEnumerable<Comment> Flatten(IReadOnlyList<CommentNode> roots)
    {
        var pending = new Stack<CommentNode>(roots.Reverse());
        var seen = new HashSet<long>();
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node.Comment.Id))
                continue;
            yield return node.Comment;
            foreach (var reply in node.Replies.Reverse())
                pending.Push(reply);
        }
    }

    internal static IReadOnlyList<CommentNode> Samples(BlockRenderContext context, DiscussionSettings settings)
    {
        var depth = Math.Min(CommentRules.ThreadDepth(settings), 3);
        var example = context.Options.UseTemplateExamples && PostData.ContentId(context.Context) is null;
        var translator = PostData.Translator(context.Services);
        var author = example ? translator["CommentsBlock.ExampleAuthor"].Value : translator["CommentsBlock.SampleAuthor"].Value;
        var body = example ? translator["CommentsBlock.Content"].Value : translator["CommentsBlock.SampleBody"].Value;
        CommentNode Make(long id, IReadOnlyList<CommentNode> children)
        {
            var now = (context.Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
            return new CommentNode(new Comment
            {
                Id = id,
                ContentId = PostData.ContentId(context.Context) ?? 0,
                AuthorName = author,
                Body = body,
                Status = CommentStatus.Approved,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 0
            }, children);
        }
        var nested = depth == 3 ? new[] { Make(-5, []) } : [];
        var first = Make(-1, depth >= 2 ? [Make(-4, nested)] : []);
        var count = settings.Paginate ? settings.CommentsPerPage : 3;
        return depth >= 3 || count < 2 ? [first] : depth >= 2 || count < 3 ? [first, Make(-2, [])] : [first, Make(-2, []), Make(-3, [])];
    }

    internal static async Task<Comment?> CurrentAsync(BlockRenderContext context, CommentBlockData data)
    {
        if (context.Context.GetValueOrDefault(BlockContextKeys.Comment) is Comment snapshot &&
            (data.CanRead(snapshot) || context.Options.Preview) && (data.Content is null || snapshot.ContentId == data.Content.Id))
        {
            return snapshot;
        }

        var id = context.Context.GetValueOrDefault(BlockContextKeys.CommentId) switch { long value => value, int value => value, _ => 0L };
        if (id > 0 && data.Content is not null && context.Services.GetService<ICommentStore>() is { } store)
        {
            var comment = await store.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
            return comment?.ContentId == data.Content.Id && data.CanRead(comment) ? comment : null;
        }
        return context.Options.Preview || data.Example ? Samples(context, data.Settings)[0].Comment : null;
    }

    private bool CanRead(Comment comment) => comment.IsApproved || comment.Status == CommentStatus.Pending &&
        (pendingCommentId > 0 && comment.Id == pendingCommentId || ownUserId > 0 && comment.UserId == ownUserId);

    internal string PageLink(int page) => CommentLinks.PageFor(Path, page == 1 && !Settings.DefaultLastPage ? 0 : page);
    internal string CommentLink(Comment comment, int page) => CommentLinks.ForComment(Path, comment.Id,
        !Settings.Paginate || Settings.CommentsPerPage <= 0 || page == 1 && !Settings.DefaultLastPage ? 0 : page);
    internal string ReplyLink(Comment comment, int page) => CommentLinks.ReplyFor(Path, comment.Id,
        !Settings.Paginate || Settings.CommentsPerPage <= 0 || page == 1 && !Settings.DefaultLastPage ? 0 : page);

    internal async Task<string> LinkAsync(BlockRenderContext context, Comment comment)
    {
        var page = _page is not null ? (await _page.ConfigureAwait(false)).Page : 1;
        if (_page is null && Settings.Paginate && context.Services.GetService<ICommentStore>() is ICommentLocationStore locations && comment.Id > 0)
        {
            var values = await locations.LocateAsync(new CommentLocationQuery([comment.Id], Settings.CommentsPerPage)
            { Threaded = Depth > 1, ChronologicalPages = true, IncludeOwnPending = !context.Options.Preview }, context.CancellationToken).ConfigureAwait(false);
            page = values.GetValueOrDefault(comment.Id)?.Page ?? 1;
        }
        return context.Options.Preview || Example ? "#comment-preview-link" : CommentLink(comment, page);
    }

    internal static string SafeLink(string? value) => value is { Length: > 0 } && (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) && !value.Contains('\\')
        || value.StartsWith('#') || Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") ? value : "";

    internal static string Inline(BlockRenderContext context, string value) =>
        (context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer()).SanitizeBlockInline(value);

    internal static Block Block(string name, string id, object? attrs = null, params Block[] children) =>
        new() { Type = name, Id = id, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs), Children = children };

    internal static Block[] DefaultTemplate(string id) =>
    [
        Block("core/comments-title", id + "-title"),
        Block("core/comment-template", id + "-template", null,
            Block("core/columns", id + "-columns", null,
                Block("core/column", id + "-avatar-column", new { width = "40px" }, Block("core/avatar", id + "-avatar", new { size = 40, border = new { radius = "20px" } })),
                Block("core/column", id + "-text-column", null,
                    Block("core/comment-author-name", id + "-author", new { fontSize = "small" }),
                    Block("core/group", id + "-meta", new { layout = new { type = "flex" }, margin = new { top = "0px", bottom = "0px" } },
                        Block("core/comment-date", id + "-date", new { fontSize = "small" }), Block("core/comment-edit-link", id + "-edit", new { fontSize = "small" })),
                    Block("core/comment-content", id + "-body"), Block("core/comment-reply-link", id + "-reply", new { fontSize = "small" })))),
        Block("core/comments-pagination", id + "-pagination", null,
            Block("core/comments-pagination-previous", id + "-previous"), Block("core/comments-pagination-numbers", id + "-numbers"), Block("core/comments-pagination-next", id + "-next")),
        Block("core/post-comments-form", id + "-form"),
    ];
}
