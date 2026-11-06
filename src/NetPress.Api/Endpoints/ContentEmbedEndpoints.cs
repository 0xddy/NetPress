using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Api.Endpoints;

/// <summary>公开文章嵌入文档每次重新核对发布状态；不携带作者权限或密码 cookie 读取正文。</summary>
internal static class ContentEmbedEndpoints
{
    internal static void Map(RouteGroupBuilder api) => api.MapGet("/embeds/{id:long}", RenderAsync).WithName("GetContentEmbed");

    private static async Task<IResult> RenderAsync(long id, HttpContext http, IContentStore contents, IContentTypeRegistry types,
        IPermalinkRouter router, IBlockRenderer blocks, IMediaLibrary media, ISiteInfo sites, IAssetQueue assets, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await contents.GetAsync(id, cancellationToken).ConfigureAwait(false) is not { Status: ContentStatus.Published } content ||
            types.Find(content.Type)?.IsPublic != true || router.PermalinkFor(content) is not { } path)
        {
            return Results.NotFound();
        }

        var origin = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
        var canonical = origin + path;
        var options = new BlockRenderOptions
        {
            Context = new Dictionary<string, object?>
            {
                [BlockContextKeys.ContentId] = content.Id,
                [BlockContextKeys.ContentType] = content.Type,
                [BlockContextKeys.Content] = content,
            },
        };
        // 复用前台标题钩子、密码装饰和摘要投影；不把文章原始 HTML 放进嵌入。
        var title = (await blocks.RenderBlockAsync(new Block
        {
            Type = "core/post-title",
            Attrs = JsonSerializer.SerializeToElement(new { level = 2, isLink = false }),
        }, options, cancellationToken).ConfigureAwait(false)).Html.Value;
        var excerpt = (await blocks.RenderBlockAsync(new Block
        {
            Type = "core/post-excerpt",
            Attrs = JsonSerializer.SerializeToElement(new { excerptLength = 55, moreText = "" }),
        }, options, cancellationToken).ConfigureAwait(false)).Html.Value;
        var picture = "";
        if (!content.IsProtected && content.FeaturedMediaId is { } imageId &&
            await media.GetAsync(imageId, cancellationToken).ConfigureAwait(false) is { IsImage: true } image &&
            Uri.TryCreate(new Uri(origin + "/"), media.UrlFor(image, "large"), out var imageUrl) && imageUrl.Scheme is "http" or "https")
        {
            picture = $"<a href=\"{Html.Escape(canonical)}\" class=\"wp-embed-featured-image\"><img src=\"{Html.Escape(imageUrl.AbsoluteUri)}\" alt=\"{Html.Escape(image.Alt)}\"></a>";
        }

        var nonce = assets.Nonce;
        http.Response.Headers["Content-Security-Policy"] = $"default-src 'none'; img-src http: https:; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; base-uri 'none'; form-action 'none'; sandbox allow-scripts";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var html = $"<!doctype html><html lang=\"{Html.Escape(CultureInfo.CurrentUICulture.Name)}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>{Html.Escape(content.Title)}</title><style nonce=\"{nonce}\">{Style}</style></head><body><article class=\"wp-embed\">{picture}<div class=\"wp-embed-heading\"><a href=\"{Html.Escape(canonical)}\">{title}</a></div><div class=\"wp-embed-excerpt\">{excerpt}</div><div class=\"wp-embed-footer\"><a href=\"{Html.Escape(origin + "/")}\" class=\"wp-embed-site-title\">{Html.Escape(sites.Current.Name)}</a></div></article><script nonce=\"{nonce}\">{Script}</script></body></html>";
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private const string Style = """
        html,body{margin:0;padding:0}body{font-family:sans-serif}.wp-embed{padding:25px;font-size:14px;font-weight:400;font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,Oxygen-Sans,Ubuntu,Cantarell,"Helvetica Neue",sans-serif;line-height:1.5;color:#646970;background:#fff;border:1px solid #dcdcde;box-shadow:0 1px 1px #0000000d;overflow:auto;overflow-wrap:break-word}.wp-embed a{color:inherit;text-decoration:none}.wp-embed a:hover{text-decoration:underline}.wp-embed-heading{margin:0 0 15px;font-weight:600;color:#1d2327}.wp-embed-heading h2{margin:0;padding:0;font-size:22px;line-height:1.3}.wp-embed-excerpt p{margin:0 0 15px}.wp-embed-featured-image{display:block;margin:0 0 20px}.wp-embed-featured-image img{display:block;width:100%;height:auto;max-height:360px;object-fit:cover}.wp-embed-footer{margin-top:20px}.wp-embed-site-title{font-weight:600}
        """;

    private const string Script = """
        (()=>{const secret=new URLSearchParams(location.hash.replace(/^#\??/,"")).get("secret");if(!secret||!/^[a-z0-9]+$/i.test(secret))return;const send=(message,value)=>parent.postMessage({secret,message,value},"*");const resize=()=>send("height",Math.ceil(document.body.getBoundingClientRect().height));addEventListener("message",event=>{if(event.source===parent&&event.data?.secret===secret&&event.data.message==="ready")resize()});document.addEventListener("click",event=>{const link=event.target.closest?.("a[href]");if(!link)return;event.preventDefault();if(!event.isTrusted)return;const url=new URL(link.href);if(/^https?:$/.test(url.protocol)&&url.origin===location.origin)send("link",url.href)});new ResizeObserver(resize).observe(document.body);addEventListener("load",resize);resize()})();
        """;
}
