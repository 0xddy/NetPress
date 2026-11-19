using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Blocks;

/// <summary>RSS/Atom 列表：从安全的站点级订阅快照派生当前作者的显示配置。</summary>
public sealed class RssBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 订阅的外部变动没有本地失效事件，整页不能比订阅缓存活得更久。
        context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Features.Get<IPageCacheFeature>()?.Exclude();
        var translator = PostData.Translator(context.Services);
        var url = context.Block.GetString("feedURL")?.Trim() ?? "";
        if (url.Length == 0)
            return Error(NetPress.Localization.I18n.Mark("RssBlock.EmptyError"));
        var home = context.Services.GetService<ISiteInfo>()?.Current.Url;
        if (home is not null && url.TrimEnd('/').Equals(home.TrimEnd('/'), StringComparison.Ordinal))
            return Error(NetPress.Localization.I18n.Mark("RssBlock.HomepageError"));
        if (context.Services.GetService<RssFeedReader>() is not { } reader)
            return Error(NetPress.Localization.I18n.Mark("RssBlock.FetchError"));
        RssFeed feed;
        try
        {
            feed = await reader.ReadAsync(url, context.CancellationToken).ConfigureAwait(false);
        }
        catch (RssFeedException error) when (error.Status is { } status)
        {
            return Error(NetPress.Localization.I18n.Mark("RssBlock.HttpError"), (int)status);
        }
        catch (RssFeedException)
        {
            return Error(NetPress.Localization.I18n.Mark("RssBlock.FetchError"));
        }
        if (feed.Items.Count == 0)
            return Error(NetPress.Localization.I18n.Mark("RssBlock.EmptyError"));
        var block = context.Block;
        var excerpt = block.GetBoolean("displayExcerpt");
        var author = block.GetBoolean("displayAuthor");
        var date = block.GetBoolean("displayDate");
        var grid = block.GetString("blockLayout") == "grid";
        var classes = "np-block-rss wp-block-rss" + (grid ? " is-grid columns-" + Math.Clamp(block.GetInt32("columns", 2), 2, 6).ToString(CultureInfo.InvariantCulture) : "") +
            (excerpt ? " has-excerpts" : "") + (author ? " has-authors" : "") + (date ? " has-dates" : "");
        var output = new StringBuilder("<ul").Append(context.Wrapper(classes)).Append('>');
        foreach (var item in feed.Items.Take(Math.Clamp(block.GetInt32("itemsToShow", 5), 1, 20)))
        {
            output.Append("<li class=\"wp-block-rss__item\"><div class=\"wp-block-rss__item-title\">");
            var title = Html.Escape(item.Title is "" or "0" ? translator["PageList.NoTitle"].Value : item.Title);
            if (item.Link.Length > 0)
            {
                output.Append("<a href=\"").Append(Html.Escape(item.Link)).Append('"');
                if (block.GetBoolean("openInNewTab"))
                    output.Append(" target=\"_blank\"");
                if (block.GetString("rel")?.Trim() is { Length: > 0 } rel)
                    output.Append(" rel=\"").Append(Html.Escape(rel)).Append('"');
                output.Append('>').Append(title).Append("</a>");
            }
            else
            {
                output.Append(title);
            }
            output.Append("</div>");
            if (date && item.Published is { } at)
            {
                context.AddCacheTag(CacheTags.Settings(GeneralSettings.Key));
                output.Append("<time class=\"wp-block-rss__item-publish-date\" datetime=\"").Append(Html.Escape(PostData.MachineDate(context.Services, at))).Append("\">")
                    .Append(Html.Escape(await PostData.FormatDateAsync(context.Services, at, null, context.CancellationToken).ConfigureAwait(false))).Append("</time> ");
            }
            if (author && item.Author.Length > 0)
                output.Append("<span class=\"wp-block-rss__item-author\">").Append(Html.Escape(translator["LatestPosts.Byline", item.Author].Value)).Append("</span>");
            if (excerpt && item.Description.Length > 0)
            {
                var length = Math.Clamp(block.GetInt32("excerptLength", 55), 10, 100);
                var text = RssFeedReader.PlainText(item.Description);
                var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var characters = translator["LatestPosts.WordCountType"].Value.StartsWith("characters", StringComparison.Ordinal);
                if (characters)
                {
                    var runes = string.Join(' ', words).EnumerateRunes().Take(length + 1).ToArray();
                    text = string.Concat(runes.Take(length).Select(value => value.ToString())) + (runes.Length > length ? " […]" : "");
                }
                else
                {
                    text = string.Join(' ', words.Take(length)) + (words.Length > length ? " […]" : "");
                }
                output.Append("<div class=\"wp-block-rss__item-excerpt\">").Append(Html.Escape(text)).Append("</div>");
            }
            output.Append("</li>");
        }
        return new Html(output.Append("</ul>").ToString());

        Html Error(string key, params object[] args) => new("<div" + context.Wrapper("np-block-rss components-placeholder") + "><div class=\"notice notice-error\">" + Html.Escape(translator[key, args].Value) + "</div></div>");
    }
}
