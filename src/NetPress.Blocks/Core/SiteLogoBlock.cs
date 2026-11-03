using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Sites;

namespace NetPress.Blocks;

/// <summary>显示站点当前的 Logo；同一附件在不同区块中可独立设宽度和主页链接。</summary>
public sealed class SiteLogoBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var site = context.Services.GetService<ISiteInfo>()?.Current;
        if (site?.LogoId is not long id || context.Services.GetService<IMediaLibrary>() is not { } library)
            return Html.Empty;
        context.AddCacheTag($"media:{id.ToString(CultureInfo.InvariantCulture)}");
        var image = await library.GetAsync(id, context.CancellationToken);
        if (image is not { IsImage: true } || !InlineImage.IsSafeSource(image.Url))
            return Html.Empty;

        var block = context.Block;
        var width = block.GetInt32("width");
        var html = new StringBuilder("<div").Append(context.Wrapper(width > 0 ? "np-site-logo" : "np-site-logo is-default-size")).Append('>');
        var filter = ImageDuotone.AppendDefinition(html, block, context.Services);
        var link = block.GetBoolean("isLink", fallback: true);
        if (link)
        {
            html.Append("<a class=\"custom-logo-link\" rel=\"home\" href=\"").Append(Html.Escape(site.Absolute("/"))).Append('"');
            if (context.Context.GetValueOrDefault("siteFrontPage") is true && !context.Options.Preview)
                html.Append(" aria-current=\"page\"");
            if (block.GetString("linkTarget") == "_blank")
            {
                var translator = context.Services.GetService<IStringLocalizer>() ?? I18n.Source;
                html.Append(" target=\"_blank\" aria-label=\"").Append(Html.Escape(translator["SiteLogo.HomeNewTab"])).Append('"');
            }
            html.Append('>');
        }
        html.Append("<img class=\"custom-logo\" decoding=\"async\" src=\"").Append(Html.Escape(image.Url)).Append("\" alt=\"")
            .Append(Html.Escape(string.IsNullOrWhiteSpace(image.Alt) ? site.Name : image.Alt)).Append('"');
        if (image.Width is > 0 && image.Height is > 0)
        {
            var displayWidth = width > 0 ? width : image.Width.Value;
            var displayHeight = (long)displayWidth * image.Height.Value / image.Width.Value;
            html.Append(CultureInfo.InvariantCulture, $" width=\"{displayWidth}\" height=\"{displayHeight}\"");
            var candidates = new SortedDictionary<int, string> { [image.Width.Value] = image.Url };
            foreach (var (name, variant) in image.Variants)
            {
                if (variant.Width <= 0 || variant.Height <= 0 ||
                    Math.Abs((double)variant.Width * image.Height.Value / image.Width.Value - variant.Height) > 1)
                {
                    continue;
                }
                var url = library.UrlFor(image, name);
                if (InlineImage.IsSafeSource(url))
                    candidates.TryAdd(variant.Width, url);
            }
            if (candidates.Count > 1)
            {
                var size = width > 0 ? width : 120;
                var srcset = string.Join(", ", candidates.Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Value} {pair.Key}w")));
                html.Append(" srcset=\"").Append(Html.Escape(srcset)).Append('"')
                    .Append(CultureInfo.InvariantCulture, $" sizes=\"(max-width: {size}px) 100vw, {size}px\"");
            }
        }
        else if (width > 0)
        {
            html.Append(CultureInfo.InvariantCulture, $" width=\"{width}\"");
        }
        if (filter is not null)
            html.Append(" style=\"filter:url(#").Append(filter).Append(")\"");
        html.Append('>');
        if (link)
            html.Append("</a>");
        return new Html(html.Append("</div>\n").ToString());
    }
}
