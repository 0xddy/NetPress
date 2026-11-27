using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Api.Endpoints;

/// <summary>公开文章嵌入文档每次重新核对发布状态，在沙箱内提供摘要、评论入口和分享。</summary>
internal static class ContentEmbedEndpoints
{
    private static readonly Lazy<string> CardStyle = Resource("ContentEmbedCard.css");
    private static readonly Lazy<string> CardScript = Resource("ContentEmbedCard.js");
    private static readonly Lazy<string> HostScript = Resource("ContentEmbedHost.js");

    internal static void Map(RouteGroupBuilder api) => api.MapGet("/embeds/{id:long}", RenderAsync).WithName("GetContentEmbed");

    private static async Task<IResult> RenderAsync(long id, HttpContext http, IContentStore contents, IContentTypeRegistry types,
        IPermalinkRouter router, IBlockRenderer blocks, IMediaLibrary media, ISiteInfo sites, IAssetQueue assets,
        IStringLocalizer translator, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await contents.GetAsync(id, cancellationToken).ConfigureAwait(false) is not { Status: ContentStatus.Published } content ||
            types.Find(content.Type) is not { IsPublic: true } type || router.PermalinkFor(content) is not { } path)
        {
            return Results.NotFound();
        }

        var site = sites.Current.ForPublic();
        var publicBase = site.PublicUrl.TrimEnd('/');
        var origin = string.IsNullOrWhiteSpace(publicBase)
            ? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}"
            : site.UrlFromRequest
                ? publicBase + http.Request.PathBase.Value
                : publicBase;
        var root = new Uri(origin + "/");
        var canonical = origin + (path.StartsWith('/') ? path : "/" + path);
        var options = new BlockRenderOptions
        {
            Context = new Dictionary<string, object?>
            {
                [BlockContextKeys.ContentId] = content.Id,
                [BlockContextKeys.ContentType] = content.Type,
                [BlockContextKeys.Content] = content,
            },
        };
        // 复用前台标题钩子、密码装饰和摘要投影，正文始终作为摘要处理。
        var title = (await blocks.RenderBlockAsync(new Block
        {
            Type = "core/post-title",
            Attrs = JsonSerializer.SerializeToElement(new { level = 2, isLink = false }),
        }, options, cancellationToken).ConfigureAwait(false)).Html.Value;
        var excerpt = (await blocks.RenderBlockAsync(new Block
        {
            Type = "core/post-excerpt",
            Attrs = JsonSerializer.SerializeToElement(new
            {
                excerptLength = 55,
                moreText = translator["ContentEmbed.ContinueReading"].Value,
                showMoreOnNewLine = false,
                moreOnlyWhenTruncated = true,
            }),
        }, options, cancellationToken).ConfigureAwait(false)).Html.Value;
        var (picture, wide) = await PictureAsync(http.RequestServices, content, media, root, canonical, cancellationToken).ConfigureAwait(false);
        var commentLink = await CommentsAsync(http.RequestServices, content, type, canonical, translator, cancellationToken).ConfigureAwait(false);
        var icon = site.IconId is { } iconId && await media.GetAsync(iconId, cancellationToken).ConfigureAwait(false) is { IsImage: true } siteIcon &&
            ImageUrl(root, media, siteIcon, "thumbnail") is { } iconUrl
                ? $"<img class=\"wp-embed-site-icon\" src=\"{Html.Escape(iconUrl)}\" alt=\"\" width=\"25\" height=\"25\">" : "";

        var nonce = assets.Nonce;
        http.Response.Headers["Content-Security-Policy"] = $"default-src 'none'; img-src http: https:; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; base-uri 'none'; form-action 'none'; sandbox allow-scripts";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var culture = CultureInfo.CurrentUICulture;
        var html = $"""
            <!doctype html>
            <html lang="{Html.Escape(culture.Name)}" dir="{(culture.TextInfo.IsRightToLeft ? "rtl" : "ltr")}">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
              <title>{Html.Escape(content.Title)}</title><style nonce="{nonce}">{CardStyle.Value}</style>
            </head>
            <body>
              <article class="wp-embed">
                {(wide ? picture : "")}
                <div class="wp-embed-heading"><a href="{Html.Escape(canonical)}">{title}</a></div>
                {(!wide ? picture : "")}
                <div class="wp-embed-excerpt">{excerpt}</div>
                <div class="wp-embed-footer">
                  <a href="{Html.Escape(root.AbsoluteUri)}" class="wp-embed-site-title">{icon}{Html.Escape(site.Name)}</a>
                  <div class="wp-embed-meta">{commentLink}
                    <button type="button" class="wp-embed-share-dialog-open" aria-controls="embed-sharing" aria-expanded="false"
                      aria-label="{Html.Escape(translator["ContentEmbed.Share"].Value)}" hidden>{ShareIcon}</button>
                  </div>
                </div>
              </article>
              {Sharing(content, canonical, origin, translator)}
              <script nonce="{nonce}">{CardScript.Value}</script>
            </body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static async Task<(string Html, bool Wide)> PictureAsync(IServiceProvider services, Content content, IMediaLibrary media, Uri origin,
        string canonical, CancellationToken cancellationToken)
    {
        if (content.IsProtected)
        {
            return ("", false);
        }

        FeaturedImage? resolved;
        if (services.GetService<IFeaturedImageResolver>() is { } resolver)
        {
            resolved = await resolver.ResolveAsync(content, new FeaturedImageResolveOptions { RequireImageMedia = true }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var loaded = content.FeaturedMediaId is { } id ? await media.GetAsync(id, cancellationToken).ConfigureAwait(false) : null;
            resolved = FeaturedImage.From(content, loaded, media.UrlFor, requireImageMedia: true);
        }

        if (resolved is null)
        {
            return ("", false);
        }

        string? selectedUrl = resolved.Url;
        var width = resolved.Width ?? 0;
        var height = resolved.Height ?? 0;
        if (!resolved.IsUrlRewritten && resolved.Media is { IsImage: true } image)
        {
            var variant = image.Variants.Where(static pair => pair.Value.Width > 0 && pair.Value.Height > 0)
                .OrderByDescending(static pair => (double)pair.Value.Width / pair.Value.Height).FirstOrDefault();
            width = variant.Value?.Width ?? image.Width ?? 0;
            height = variant.Value?.Height ?? image.Height ?? 0;
            selectedUrl = variant.Key is not null ? media.UrlFor(image, variant.Key) : resolved.Url;
        }

        var wide = height > 0 && (double)width / height >= 1.75;
        if (ResolveAbsoluteImageUrl(origin, selectedUrl) is not { } src)
            return ("", false);

        return ($"""
            <div class="wp-embed-featured-image {(wide ? "rectangular" : "square")}">
              <a href="{Html.Escape(canonical)}"><img src="{Html.Escape(src)}" alt="{Html.Escape(resolved.Alt)}"></a>
            </div>
            """, wide);
    }

    private static string? ResolveAbsoluteImageUrl(Uri origin, string? url) =>
        InlineImage.IsSafeSource(url) && Uri.TryCreate(origin, url, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    private static string? ImageUrl(Uri origin, IMediaLibrary media, MediaItem item, string size) =>
        Uri.TryCreate(origin, media.UrlFor(item, size), out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    private static async Task<string> CommentsAsync(IServiceProvider services, Content content, ContentTypeDefinition type,
        string canonical, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (content.IsProtected || !type.Supports.HasFlag(ContentFeature.Comments) || services.GetService<ICommentStore>() is not { } store)
            return "";

        var count = (await store.CountsAsync([content.Id], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(content.Id);
        if (count == 0)
        {
            if (!content.CommentsOpen)
                return "";
            var discussion = await (services.GetService<ISiteOptions>()?.DiscussionAsync(cancellationToken) ?? Task.FromResult(new DiscussionSettings())).ConfigureAwait(false);
            if (CommentRules.IsAutoClosed(content, discussion.AutoCloseDays, services.GetService<TimeProvider>() ?? TimeProvider.System))
                return "";
        }

        var number = count.ToString("N0", CultureInfo.CurrentCulture);
        var label = string.Format(CultureInfo.CurrentCulture,
            translator.TranslatePlural("PostComments.Comments", "PostComments.Comments", count), number);
        var url = CommentLinks.PageFor(canonical, fragment: count > 0 ? "comments" : "respond");
        return $"<span class=\"wp-embed-comments\"><a href=\"{Html.Escape(url)}\" aria-label=\"{Html.Escape(label)}\">{CommentIcon}<span>{Html.Escape(number)}</span></a></span>";
    }

    private static string Sharing(Content content, string canonical, string origin, IStringLocalizer translator)
    {
        var secret = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var url = origin + "/api/v1/embeds/" + content.Id.ToString(CultureInfo.InvariantCulture) + "#?secret=" + secret;
        var snippet = $"""
            <iframe class="wp-embedded-content" data-secret="{secret}" src="{Html.Escape(url)}" width="600" height="400"
              title="{Html.Escape(content.Title)}" sandbox="allow-scripts" loading="lazy" referrerpolicy="no-referrer" style="max-width:100%;border:0"></iframe>
            <script>{HostScript.Value}</script>
            """;
        return $"""
            <div id="embed-sharing" class="wp-embed-share-dialog" role="dialog" aria-modal="true" aria-hidden="true" inert
              aria-label="{Html.Escape(translator["ContentEmbed.SharingOptions"].Value)}">
              <div class="wp-embed-share-dialog-content">
                <div class="wp-embed-share-tabs" role="tablist">
                  <button type="button" role="tab" id="embed-link-tab" aria-controls="embed-link" aria-selected="true" tabindex="0">{Html.Escape(translator["ContentEmbed.LinkTab"].Value)}</button>
                  <button type="button" role="tab" id="embed-html-tab" aria-controls="embed-html" aria-selected="false" tabindex="-1">{Html.Escape(translator["ContentEmbed.HtmlTab"].Value)}</button>
                </div>
                <div id="embed-link" role="tabpanel" aria-labelledby="embed-link-tab">
                  <input type="text" class="wp-embed-share-input" value="{Html.Escape(canonical)}" readonly aria-label="URL" aria-describedby="embed-link-help">
                  <p id="embed-link-help">{Html.Escape(translator["ContentEmbed.CopyUrl"].Value)}</p>
                </div>
                <div id="embed-html" role="tabpanel" aria-labelledby="embed-html-tab" hidden>
                  <textarea class="wp-embed-share-input" readonly aria-label="HTML" aria-describedby="embed-html-help">{Html.Escape(snippet)}</textarea>
                  <p id="embed-html-help">{Html.Escape(translator["ContentEmbed.CopyHtml"].Value)}</p>
                </div>
              </div>
              <button type="button" class="wp-embed-share-dialog-close" aria-label="{Html.Escape(translator["ContentEmbed.CloseSharing"].Value)}">{CloseIcon}</button>
            </div>
            """;
    }

    private static Lazy<string> Resource(string name) => new(() =>
    {
        using var stream = typeof(ContentEmbedEndpoints).Assembly.GetManifestResourceStream("NetPress.Api." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private const string ShareIcon = """
        <svg aria-hidden="true" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2">
          <circle cx="5" cy="12" r="2"/><circle cx="18" cy="5" r="2"/><circle cx="18" cy="19" r="2"/>
          <path d="m7 11 9-5m-9 7 9 5"/>
        </svg>
        """;

    private const string CommentIcon = """
        <svg aria-hidden="true" viewBox="0 0 24 24" width="20" height="20" fill="currentColor">
          <path d="M5 4h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-7l-5 4v-4H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2Z"/>
        </svg>
        """;

    private const string CloseIcon = """
        <svg aria-hidden="true" viewBox="0 0 24 24" width="24" height="24" fill="none" stroke="currentColor" stroke-width="2">
          <path d="m6 6 12 12M18 6 6 18"/>
        </svg>
        """;
}
