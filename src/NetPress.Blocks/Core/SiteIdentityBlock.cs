using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Sites;

namespace NetPress.Blocks;

/// <summary>站点标题与副标题取自当前站点；区块仅保存标题级别、链接和外观。</summary>
public sealed class SiteIdentityBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services.GetService<ISiteInfo>()?.Current is not { } site)
            return ValueTask.FromResult(Html.Empty);
        var block = context.Block;
        var title = block.Type == "core/site-title";
        var value = title ? site.Name : site.Description;
        if (string.IsNullOrWhiteSpace(value) && (title || !context.Options.Preview))
            return ValueTask.FromResult(Html.Empty);
        var text = Html.Escape(value ?? "");
        if (!title && string.IsNullOrWhiteSpace(value) && context.Context.GetValueOrDefault(BlockContextKeys.TemplatePartPreview) is true)
        {
            var translator = PostData.Translator(context.Services);
            var placeholder = Html.Escape(translator["SiteIdentity.TaglinePlaceholder"].Value);
            text = $"<span class=\"np-site-tagline__preview-placeholder\" aria-hidden=\"true\">{placeholder}</span>";
        }
        if (title && block.GetBoolean("isLink", fallback: true))
        {
            var target = block.GetString("linkTarget");
            var current = !context.Options.Preview && context.Context.GetValueOrDefault("siteFrontPage") is true ? " aria-current=\"page\"" : "";
            text = $"<a href=\"{Html.Escape(HomeHref(context.Services, site))}\" target=\"{Html.Escape(string.IsNullOrEmpty(target) ? "_self" : target)}\" rel=\"home\"{current}>{text}</a>";
        }
        var level = Math.Clamp(block.GetInt32("level", title ? 1 : 0), 0, 6);
        var tag = level == 0 ? "p" : "h" + level.ToString(CultureInfo.InvariantCulture);
        var css = title ? "np-site-title" : "np-site-tagline";
        var align = block.GetString("textAlign");
        if (align is "left" or "center" or "right")
            css += " has-text-align-" + align;
        return ValueTask.FromResult(new Html($"<{tag}{context.Wrapper(css)}>{text}</{tag}>\n"));
    }

    internal static string HomeHref(IServiceProvider services, SiteInfo site) => site.UrlFromRequest
        ? (services.GetService<IHttpContextAccessor>()?.HttpContext?.Request.PathBase.Value?.TrimEnd('/') ?? "") + "/"
        : site.Absolute("/");
}
