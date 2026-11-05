using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>社交图标容器，向真实内部块传递显示与颜色设置，不自动创建示例服务。</summary>
public sealed partial class SocialLinksBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var colorSlug = Slug(block.GetString("iconColor"));
        var backgroundSlug = Slug(block.GetString("iconBackgroundColor"));
        var color = Color(colorSlug, block.GetString("customIconColor"), block.GetString("iconColorValue"));
        var background = Color(backgroundSlug, block.GetString("customIconBackgroundColor"), block.GetString("iconBackgroundColorValue"));
        var values = new Dictionary<string, object?>
        {
            ["openInNewTab"] = block.GetBoolean("openInNewTab"),
            ["showLabels"] = block.GetBoolean("showLabels"),
            ["iconColor"] = colorSlug,
            ["iconColorValue"] = color,
            ["iconBackgroundColor"] = backgroundSlug,
            ["iconBackgroundColorValue"] = background,
        };
        var classes = "np-block-social-links wp-block-social-links";
        if (Slug(block.GetString("size")) is { } size)
            classes += " " + size;
        if (block.GetBoolean("showLabels"))
            classes += " has-visible-labels";
        if (color is not null)
            classes += " has-icon-color";
        if (background is not null)
            classes += " has-icon-background-color";
        var children = await context.RenderChildrenAsync(values).ConfigureAwait(false);
        return new Html("<ul" + context.Wrapper(classes) + ">" + children.Value + "</ul>");
    }

    private static string? Color(string? slug, string? custom, string? value)
    {
        var fallback = Literal(custom) ?? Literal(value);
        return slug is null ? fallback : "var(--np-color-" + slug + (fallback is null ? "" : "," + fallback) + ")";

        static string? Literal(string? raw)
        {
            if (BlockBorder.Color(BlockElements.StoredColor(raw)) is { } projected)
                return projected;
            if (raw is not { Length: > 0 and <= 256 } || raw.Contains(';') || raw.Contains('!'))
                return null;
            return BlockCss.Declarations("color:" + raw) is not null ? raw.Trim() : null;
        }
    }

    internal static string? Slug(string? value) => value is { Length: <= 64 } && SafeSlug().IsMatch(value) ? value : null;

    [GeneratedRegex("\\A[a-z0-9][a-z0-9-]*\\z")]
    private static partial Regex SafeSlug();
}

/// <summary>动态品牌链接；空地址无输出，未知服务使用原生 Share 回退。</summary>
public sealed partial class SocialLinkBlock : BlockRenderer
{
    private static readonly HashSet<string> Protocols = new(StringComparer.OrdinalIgnoreCase)
    { "http", "https", "ftp", "ftps", "mailto", "news", "irc", "irc6", "ircs", "gopher", "nntp", "feed", "telnet", "mms", "rtsp", "sms", "svn", "tel", "fax", "xmpp", "webcal", "urn" };

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var raw = context.Block.GetString("url");
        if (raw is null or "" or "0")
            return new(Html.Empty);
        var name = SocialLinksBlock.Slug(context.Block.GetString("service")) ?? "share";
        var service = SocialServices.Find(name);
        var label = context.Block.GetString("label")?.Trim();
        if (label is null or "" or "0")
            label = PostData.Translator(context.Services)[service.TitleKey].Value;
        var classes = "np-block-social-link wp-block-social-link wp-social-link wp-social-link-" + name;
        var style = new StringBuilder();
        foreach (var (slugKey, valueKey, property) in new[] { ("iconColor", "iconColorValue", "color"), ("iconBackgroundColor", "iconBackgroundColorValue", "background-color") })
        {
            if (SocialLinksBlock.Slug(Text(slugKey)) is { } slug)
                classes += " has-" + slug + (property == "color" ? "-color" : "-background-color");
            // 只接受由父容器生成的单个安全颜色值，拒绝上下文伪造的复合声明。
            if (Text(valueKey) is { } value && value.Length <= 512 && !value.Contains(';') && !value.Contains('!') && BlockCss.Declarations(property + ":" + value) is { } declaration)
                style.Append(declaration).Append(';');
        }
        var wrapper = context.WrapperAttributes with { Style = style.ToString() + context.WrapperAttributes.Style };
        var html = new StringBuilder("<li").Append(wrapper.ToAttributes(classes)).Append("><a class=\"wp-block-social-link-anchor\" href=\"").Append(Html.Escape(Address(raw))).Append('"');
        var rel = context.Block.GetString("rel")?.Trim() ?? "";
        if (Flag("openInNewTab"))
            html.Append(" target=\"_blank\" rel=\"").Append(Html.Escape((rel + " noopener nofollow").Trim())).Append('"');
        else if (rel.Length > 0)
            html.Append(" rel=\"").Append(Html.Escape(rel)).Append('"');
        html.Append('>').Append(service.Svg).Append("<span class=\"wp-block-social-link-label").Append(Flag("showLabels") ? "" : " screen-reader-text").Append("\">").Append(Html.Escape(label)).Append("</span></a></li>");
        return new(new Html(html.ToString()));

        string? Text(string key) => context.Context.GetValueOrDefault(key) switch { string value => value, JsonElement { ValueKind: JsonValueKind.String } value => value.GetString(), _ => null };
        bool Flag(string key) => context.Context.GetValueOrDefault(key) is true or JsonElement { ValueKind: JsonValueKind.True };
    }

    internal static string Address(string value)
    {
        if (value.Any(character => char.IsControl(character) || character == '\\'))
            return "";
        value = value.Trim();
        if (MailAddress.TryCreate(value, out var email) && email.Address.Equals(value, StringComparison.Ordinal) && email.Host.Contains('.'))
            return "mailto:" + value;
        if (value.StartsWith('#'))
            return value;
        if (value.StartsWith("//", StringComparison.Ordinal))
            return Uri.TryCreate("https:" + value, UriKind.Absolute, out _) ? value : "";
        if (!Scheme().IsMatch(value))
            value = "https://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && Protocols.Contains(uri.Scheme) ? value : "";
    }

    [GeneratedRegex("\\A[a-zA-Z][a-zA-Z0-9+.-]*:")]
    private static partial Regex Scheme();
}
