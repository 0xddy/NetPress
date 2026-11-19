using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>只读显示当前文章作者的简介；没有文章时读取作者归档的已加载用户。</summary>
public sealed class PostAuthorBiographyBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        User? author;
        if (await PostData.CurrentAsync(context).ConfigureAwait(false) is { } content)
        {
            var scope = context.Context.GetValueOrDefault(PostAuthorReadScope.Key) as PostAuthorReadScope ?? new PostAuthorReadScope([]);
            author = content.AuthorId is { } id ? await scope.ReadAsync(context, id).ConfigureAwait(false) : null;
        }
        else
        {
            // 原生只有缺少 postId 才回退作者归档，失效的文章引用不应显示另一个人的简介。
            author = PostData.ContentId(context.Context) is null && context.Services.GetService<IRequestContext>() is { IsAuthorArchive: true } request ? request.Author : null;
        }
        if (author is not null)
            context.AddCacheTag("user:" + author.Id.ToString(CultureInfo.InvariantCulture));
        var bio = author?.Bio is { Length: > 0 } value && value != "0"
            ? (context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer()).SanitizeBlock(value) : "";
        if (bio.Length == 0)
        {
            if (!context.Options.Preview)
                return Html.Empty;
            bio = Html.Escape(PostData.Translator(context.Services)["PostAuthorBiography.Placeholder"].Value);
        }
        var classes = "np-post-author-biography";
        if (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align)
            classes += " " + align;
        return new Html("<div" + context.Wrapper(classes) + ">" + bio + "</div>\n");
    }
}

/// <summary>一次渲染共用用户读取；文章模板的本页作者延迟合并成一次批量查询。</summary>
internal sealed class PostAuthorReadScope(IReadOnlyList<long> authorIds)
{
    internal const string Key = "netpress.postAuthorReadScope";
    private readonly HashSet<long> _authorIds = [.. authorIds];
    private readonly Dictionary<long, Task<User?>> _single = [];
    private Task<IReadOnlyDictionary<long, User>>? _page;

    internal bool ContainsPageAuthor(long id) => _authorIds.Contains(id);

    internal async Task<IReadOnlyDictionary<long, User>> ReadPageAsync(BlockRenderContext context)
    {
        if (authorIds.Count == 0 || context.Services.GetService<IUserDirectory>() is not { } users)
            return new Dictionary<long, User>();
        _page ??= users.ForIdsAsync(authorIds, context.CancellationToken);
        return await _page.ConfigureAwait(false);
    }

    internal async Task<User?> ReadAsync(BlockRenderContext context, long id)
    {
        if (id <= 0 || context.Services.GetService<IUserDirectory>() is not { } users)
            return null;
        if (_authorIds.Contains(id))
        {
            return (await ReadPageAsync(context).ConfigureAwait(false)).GetValueOrDefault(id);
        }
        if (!_single.TryGetValue(id, out var read))
            _single[id] = read = users.GetAsync(id, context.CancellationToken);
        return await read.ConfigureAwait(false);
    }
}
