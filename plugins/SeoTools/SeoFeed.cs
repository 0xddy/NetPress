using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>把站点 SEO 模板插入公开订阅的条目。</summary>
internal static partial class SeoFeed
{
    /// <summary>保留订阅器选择的摘要和全文，并分别加上安全的前后文。</summary>
    public static async ValueTask<FeedEntryText> ApplyAsync(FeedEntryText entry, FeedEntryArgs args, HookContext ctx)
    {
        if (!args.Content.IsPublished || args.Content.IsProtected)
            return entry;

        var settings = await ctx.Services.GetRequiredService<SeoStore>().GetAsync(ctx.CancellationToken);
        if (string.IsNullOrWhiteSpace(settings.RssBefore) && string.IsNullOrWhiteSpace(settings.RssAfter))
            return entry;

        var site = ctx.Services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var router = ctx.Services.GetRequiredService<IPermalinkRouter>();
        var siteName = SeoText.Plain(settings.SiteName) ?? SeoText.Plain(site.Name);
        var author = SeoText.Plain(args.Author);
        string? authorUrl = null;
        if (settings.AuthorArchive && author is not null && args.Content.AuthorId is { } authorId
            && (settings.RssBefore.Contains("%%AUTHORLINK%%", StringComparison.OrdinalIgnoreCase)
                || settings.RssAfter.Contains("%%AUTHORLINK%%", StringComparison.OrdinalIgnoreCase))
            && await ctx.Services.GetRequiredService<IUserDirectory>().GetAsync(authorId, ctx.CancellationToken) is { Slug.Length: > 0 } user)
        {
            authorUrl = router.AuthorArchiveFor(user.Slug);
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["POSTLINK"] = Link(site, args.Url, SeoText.Plain(args.Content.Title) ?? args.Url),
            ["BLOGLINK"] = Link(site, router.FrontPage(), siteName),
            ["BLOGDESCLINK"] = Link(site, router.FrontPage(), SeoText.Plain(site.Description) ?? siteName),
            ["AUTHORLINK"] = Link(site, authorUrl, author),
        };
        var before = Render(settings.RssBefore, values);
        var after = Render(settings.RssAfter, values);
        if (before.Length == 0 && after.Length == 0)
            return entry;

        var summary = entry.SummaryIsHtml || entry.Summary is null ? entry.Summary : HtmlEncoder.Default.Encode(entry.Summary);
        return entry with
        {
            Summary = before + summary + after,
            Body = entry.Body is null ? null : before + entry.Body + after,
            SummaryIsHtml = true,
        };
    }

    private static string Render(string template, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(template))
            return "";

        var html = new StringBuilder();
        var offset = 0;
        foreach (Match match in Variables().Matches(template))
        {
            html.Append(HtmlEncoder.Default.Encode(template[offset..match.Index]));
            html.Append(values.GetValueOrDefault(match.Groups[1].Value) ?? HtmlEncoder.Default.Encode(match.Value));
            offset = match.Index + match.Length;
        }

        html.Append(HtmlEncoder.Default.Encode(template[offset..]));
        var content = html.ToString().Trim();
        return content.Length == 0 ? "" : "<p>" + content + "</p>";
    }

    private static string Link(SiteInfo site, string? url, string? title)
    {
        if (title is null)
            return "";

        var text = HtmlEncoder.Default.Encode(title);
        return SeoText.Url(site, url) is { } safeUrl
            ? $"<a href=\"{HtmlEncoder.Default.Encode(safeUrl)}\">{text}</a>"
            : text;
    }

    [GeneratedRegex("%%([a-z]+)%%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Variables();
}
