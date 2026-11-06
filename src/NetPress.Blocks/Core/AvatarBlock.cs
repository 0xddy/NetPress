using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>指定用户、当前文章作者或当前评论者的头像，图片独立承接边框与双色调。</summary>
public sealed class AvatarBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scope = context.Context.GetValueOrDefault(AvatarReadScope.Key) as AvatarReadScope ?? new AvatarReadScope();
        var commentContext = context.Context.ContainsKey(BlockContextKeys.CommentId);
        var subject = await ReadSubjectAsync(context, scope, commentContext).ConfigureAwait(false);
        if (subject is null && !context.Options.Preview)
            return Html.Empty;
        context.AddCacheTag(CacheTags.Settings(DiscussionSettings.Key));
        var show = await scope.ShowAsync(context).ConfigureAwait(false);
        var size = Size(context.Block);
        var translator = PostData.Translator(context.Services);
        var name = subject?.Name ?? "";
        var alt = context.Options.Preview && (subject is null || (!commentContext && subject.User is null) || (commentContext && name.Length == 0))
            ? translator["Avatar.Default"].Value : translator["Avatar.ForName", name].Value;
        var target = context.Block.GetString("linkTarget") ?? "_self";
        var url = context.Options.Preview ? "#avatar-pseudo-link" : subject?.Link;
        var link = context.Block.GetBoolean("isLink") && !string.IsNullOrEmpty(url);
        var border = context.Block.Attrs is { } attrs ? BlockBorder.Declarations(attrs) : new Dictionary<string, string>();
        var borderClasses = BorderClasses(border);
        var wrapper = context.WrapperAttributes with
        {
            Classes = [.. context.WrapperAttributes.Classes.Where(value => !borderClasses.Contains(value, StringComparer.Ordinal))],
            Style = StripBorder(context.WrapperAttributes.Style),
        };
        var html = new StringBuilder("<div").Append(wrapper.ToAttributes("np-block-avatar"));
        if (context.Options.Preview)
        {
            html.Append(" data-np-avatar-kind=\"").Append(commentContext ? "comment" : "user").Append('"')
                .Append(" data-np-avatar-name=\"").Append(Html.Escape(name)).Append('"');
            if (subject?.User?.Id is { } userId)
                html.Append(" data-np-avatar-user=\"").Append(userId.ToString(CultureInfo.InvariantCulture)).Append('"');
        }
        html.Append('>');
        if (link)
        {
            html.Append("<a class=\"np-block-avatar__link\" href=\"").Append(Html.Escape(url!)).Append('"');
            if (!context.Options.Preview)
            {
                html.Append(" target=\"").Append(Html.Escape(target)).Append('"');
                if (target == "_blank")
                    html.Append(" rel=\"noopener\" aria-label=\"").Append(Html.Escape(translator[commentContext ? NetPress.Localization.I18n.Mark("Avatar.WebsiteNewTab") : NetPress.Localization.I18n.Mark("Avatar.AuthorNewTab"), name].Value)).Append('"');
            }
            html.Append('>');
        }
        if (show || context.Options.Preview)
        {
            var image = show && subject?.User is { } user ? await scope.MediaAsync(context, user).ConfigureAwait(false) : null;
            var hash = show ? WordPressAvatarHash(subject?.Email) : "";
            var source = (image is not null ? MediaSource(context, image, context.Options.Preview ? (long)size * 2 : size) : null) ?? Gravatar(hash, context.Options.Preview ? (long)size * 2 : size);
            var retina = (image is not null ? MediaSource(context, image, (long)size * 2) : null) ?? Gravatar(hash, (long)size * 2);
            var filter = ImageDuotone.AppendDefinition(html, context.Block, context.Services);
            html.Append("<img class=\"avatar avatar-").Append(size.ToString(CultureInfo.InvariantCulture)).Append(" photo np-block-avatar__image");
            if (!context.Options.Preview && image is null && hash.Length == 0)
                html.Append(" avatar-default");
            foreach (var css in borderClasses)
                html.Append(' ').Append(css);
            html.Append("\" src=\"").Append(Html.Escape(source)).Append('"');
            if (!context.Options.Preview)
                html.Append(" srcset=\"").Append(Html.Escape(retina)).Append(" 2x\"");
            html.Append(" alt=\"").Append(Html.Escape(alt)).Append("\" width=\"").Append(size.ToString(CultureInfo.InvariantCulture))
                .Append("\" height=\"").Append(size.ToString(CultureInfo.InvariantCulture)).Append('"');
            var imageStyle = string.Join(';', border.Select(static entry => entry.Key + ":" + entry.Value));
            if (filter is not null)
                imageStyle += (imageStyle.Length > 0 ? ";" : "") + "filter:url(#" + filter + ")";
            if (imageStyle.Length > 0)
                html.Append(" style=\"").Append(Html.Escape(imageStyle)).Append('"');
            html.Append(" loading=\"lazy\" decoding=\"async\">");
        }
        if (link)
            html.Append("</a>");
        return new Html(html.Append("</div>\n").ToString());
    }

    /// <summary>组合作者块复用同一头像来源、设置与批量媒体缓存；双色调只加到图片。</summary>
    internal static async ValueTask<string> RenderUserImageAsync(BlockRenderContext context, User user, int size)
    {
        var scope = context.Context.GetValueOrDefault(AvatarReadScope.Key) as AvatarReadScope ?? new AvatarReadScope();
        context.AddCacheTag(CacheTags.Settings(DiscussionSettings.Key));
        if (!await scope.ShowAsync(context).ConfigureAwait(false))
            return "";
        var media = await scope.MediaAsync(context, user).ConfigureAwait(false);
        var hash = WordPressAvatarHash(user.Email);
        var source = (media is null ? null : MediaSource(context, media, size)) ?? Gravatar(hash, size);
        var retina = (media is null ? null : MediaSource(context, media, (long)size * 2)) ?? Gravatar(hash, (long)size * 2);
        var html = new StringBuilder();
        var filter = ImageDuotone.AppendDefinition(html, context.Block, context.Services);
        html.Append("<img class=\"avatar np-post-author__avatar-image\" src=\"").Append(Html.Escape(source))
            .Append("\" srcset=\"").Append(Html.Escape(retina)).Append(" 2x\" alt=\"")
            .Append(Html.Escape(PostData.Translator(context.Services)[NetPress.Localization.I18n.Mark("Avatar.ForName"), user.DisplayName].Value))
            .Append("\" width=\"").Append(size.ToString(CultureInfo.InvariantCulture)).Append("\" height=\"").Append(size.ToString(CultureInfo.InvariantCulture)).Append('"');
        if (filter is not null)
            html.Append(" style=\"filter:url(#").Append(filter).Append(")\"");
        return html.Append(" loading=\"lazy\" decoding=\"async\">").ToString();
    }

    private static async Task<AvatarSubject?> ReadSubjectAsync(BlockRenderContext context, AvatarReadScope scope, bool commentContext)
    {
        var authors = context.Context.GetValueOrDefault(PostAuthorReadScope.Key) as PostAuthorReadScope ?? new PostAuthorReadScope([]);
        if (commentContext)
        {
            var id = ContextId(context.Context.GetValueOrDefault(BlockContextKeys.CommentId));
            var comment = await scope.CommentAsync(context, id).ConfigureAwait(false);
            if (comment is null)
                return null;
            context.AddCacheTag(CacheTags.Content(comment.ContentId));
            var user = comment.UserId is { } author ? await authors.ReadAsync(context, author).ConfigureAwait(false) : null;
            TagUser(context, user?.Id);
            return new AvatarSubject(comment.AuthorName, user?.Email ?? comment.AuthorEmail, SafeCommentUrl(comment.AuthorUrl), user);
        }
        var userId = SelectedUserId(context.Block);
        if (context.Options.Preview && userId == 0)
            userId = null;
        if (userId is null)
        {
            if (PostData.ContentId(context.Context) is not null)
                userId = (await PostData.CurrentAsync(context).ConfigureAwait(false))?.AuthorId;
            else if (!context.Options.Preview && context.Services.GetService<IRequestContext>() is { IsAuthorArchive: true } request)
                userId = request.Author?.Id;
        }
        if (userId is null or 0)
            return null;
        var owner = await authors.ReadAsync(context, userId.Value).ConfigureAwait(false);
        TagUser(context, userId);
        var link = owner is null ? null : context.Services.GetService<IPermalinkRouter>()?.AuthorArchiveFor(owner.Slug);
        return new AvatarSubject(owner?.DisplayName ?? "", owner?.Email, link, owner);
    }

    private static void TagUser(BlockRenderContext context, long? id)
    {
        if (id is > 0)
            context.AddCacheTag("user:" + id.Value.ToString(CultureInfo.InvariantCulture));
    }

    private static long ContextId(object? value) => value switch { long id => id, int id => id, _ => 0 };

    private static long? SelectedUserId(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs || !attrs.TryGetProperty("userId", out var value) || value.ValueKind != JsonValueKind.Number)
            return null;
        if (value.TryGetInt64(out var id))
            return id;
        return value.TryGetDouble(out var number) && double.IsFinite(number) && number >= long.MinValue && number < long.MaxValue ? (long)number : 0;
    }

    private static string? SafeCommentUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? value : null;

    private static int Size(Block block)
    {
        if (block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("size", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number))
        {
            var size = (int)Math.Clamp(Math.Truncate(Math.Abs(number)), 0, int.MaxValue);
            if (size > 0)
                return size;
        }
        return 96;
    }

    private static IReadOnlyList<string> BorderClasses(IReadOnlyDictionary<string, string> border)
    {
        if (!border.TryGetValue("border-color", out var color))
            return [];
        return color.StartsWith("var(--np-color-", StringComparison.Ordinal) ? ["has-border-color", "has-" + color[15..^1] + "-border-color"] : ["has-border-color"];
    }

    private static string? StripBorder(string? style) => style is null ? null : string.Join(';', style.Split(';').Where(static declaration =>
        !declaration.TrimStart().StartsWith("border-", StringComparison.OrdinalIgnoreCase) && !declaration.TrimStart().StartsWith("border:", StringComparison.OrdinalIgnoreCase)));

    private static string? MediaSource(BlockRenderContext context, MediaItem image, long pixels)
    {
        var library = context.Services.GetRequiredService<IMediaLibrary>();
        var variant = image.Variants.OrderBy(static item => Math.Min(item.Value.Width, item.Value.Height))
            .FirstOrDefault(item => item.Value.Width >= pixels && item.Value.Height >= pixels);
        var source = variant.Key is not null ? library.UrlFor(image, variant.Key) : library.UrlFor(image);
        return InlineImage.IsSafeSource(source) ? source : null;
    }

    private static string Gravatar(string hash, long size) => "https://secure.gravatar.com/avatar/" + hash + "?s=" + size.ToString(CultureInfo.InvariantCulture) + "&d=mm&r=g";

    internal static string WordPressAvatarHash(string? email)
    {
        if (email is null or "" or "0")
            return "";
        var value = email.Trim(' ', '\t', '\n', '\r', '\0', '\v');
        var lower = string.Create(value.Length, value, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
                span[index] = source[index] is >= 'A' and <= 'Z' ? (char)(source[index] + ('a' - 'A')) : source[index];
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lower)));
    }

    private sealed record AvatarSubject(string Name, string? Email, string? Link, User? User);
}

/// <summary>一次渲染复用头像设置、评论与图片；文章模板的头像媒体按本页作者合并读取。</summary>
internal sealed class AvatarReadScope
{
    internal const string Key = "netpress.avatarReadScope";
    private readonly Dictionary<long, Task<Comment?>> _comments = [];
    private readonly Dictionary<long, Task<MediaItem?>> _media = [];
    private Task<IReadOnlyDictionary<long, MediaItem>>? _page;
    private Task<bool>? _show;

    internal Task<bool> ShowAsync(BlockRenderContext context) => _show ??= ReadShowAsync(context);

    internal Task<Comment?> CommentAsync(BlockRenderContext context, long id)
    {
        if (context.Context.GetValueOrDefault(BlockContextKeys.Comment) is Comment snapshot && snapshot.Id == id)
            return Task.FromResult<Comment?>(snapshot);
        if (id <= 0 || context.Services.GetService<ICommentStore>() is not { } comments)
            return Task.FromResult<Comment?>(null);
        if (!_comments.TryGetValue(id, out var result))
            _comments[id] = result = comments.GetAsync(id, context.CancellationToken);
        return result;
    }

    internal async Task<MediaItem?> MediaAsync(BlockRenderContext context, User user)
    {
        if (user.AvatarMediaId is not { } id || context.Services.GetService<IMediaLibrary>() is not { } library)
            return null;
        context.AddCacheTag("media:" + id.ToString(CultureInfo.InvariantCulture));
        MediaItem? result;
        if (context.Context.GetValueOrDefault(PostAuthorReadScope.Key) is PostAuthorReadScope authors && authors.ContainsPageAuthor(user.Id))
        {
            _page ??= ReadPageAsync(context, authors, library);
            result = (await _page.ConfigureAwait(false)).GetValueOrDefault(id);
        }
        else
        {
            if (!_media.TryGetValue(id, out var task))
                _media[id] = task = library.GetAsync(id, context.CancellationToken);
            result = await task.ConfigureAwait(false);
        }
        return result is { IsImage: true } && InlineImage.IsSafeSource(result.Url) ? result : null;
    }

    private static async Task<IReadOnlyDictionary<long, MediaItem>> ReadPageAsync(BlockRenderContext context, PostAuthorReadScope authors, IMediaLibrary library)
    {
        var users = await authors.ReadPageAsync(context).ConfigureAwait(false);
        var ids = users.Values.Where(static user => user.AvatarMediaId.HasValue).Select(static user => user.AvatarMediaId!.Value).Distinct().ToArray();
        return ids.Length > 0 ? await library.ForIdsAsync(ids, context.CancellationToken).ConfigureAwait(false) : new Dictionary<long, MediaItem>();
    }

    private static async Task<bool> ReadShowAsync(BlockRenderContext context) => context.Services.GetService<ISiteOptions>() is not { } options ||
        (await options.DiscussionAsync(context.CancellationToken).ConfigureAwait(false)).ShowAvatars;
}
