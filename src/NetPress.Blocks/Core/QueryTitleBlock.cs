using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Blocks;

/// <summary>当前查询的归档、搜索或内容类型标题；预览使用原生编辑器的示意文字。</summary>
public sealed class QueryTitleBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context) => ValueTask.FromResult(Render(context));

    private static Html Render(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var type = context.Block.GetString("type");
        var translator = PostData.Translator(context.Services);
        var prefix = context.Block.GetBoolean("showPrefix", true);
        var search = context.Block.GetBoolean("showSearchTerm", true);
        string title;
        if (context.Options.Preview)
        {
            title = type switch
            {
                "archive" => Html.Escape(translator[prefix ? NetPress.Localization.I18n.Mark("QueryTitle.ArchiveExample") : NetPress.Localization.I18n.Mark("QueryTitle.ArchiveTitle")].Value),
                "search" => Html.Escape(translator[search ? NetPress.Localization.I18n.Mark("QueryTitle.SearchExample") : NetPress.Localization.I18n.Mark("QueryTitle.SearchTitle")].Value),
                "post-type" => PostTypeTitle(context, ResolveType(context, null), prefix, true),
                _ => Html.Escape(translator["QueryTitle.UnsupportedType"].Value),
            };
        }
        else
        {
            var request = context.Services.GetService<IRequestContext>();
            if (string.IsNullOrEmpty(type) || request is null
                || (type == "archive" && !request.IsArchive) || (type == "search" && !request.IsSearch))
            {
                return Html.Empty;
            }
            title = request.IsArchive ? ArchiveTitle(context, request, prefix) : string.Empty;
            if (request.IsSearch)
                title = Html.Escape(search ? translator["QueryTitle.SearchResultsFor", request.Route.Search ?? string.Empty].Value : translator["QueryTitle.SearchTitle"].Value);
            if (type == "post-type")
            {
                title = PostTypeTitle(context, ResolveType(context, request), prefix, false);
                if (title.Length == 0)
                    return Html.Empty;
            }
        }
        var level = Math.Clamp(context.Block.GetInt32("level", 1), 0, 6);
        var tag = level == 0 ? "p" : "h" + level.ToString(CultureInfo.InvariantCulture);
        var classes = "np-block-query-title";
        var align = context.Block.GetString("textAlign");
        if (align is "left" or "center" or "right")
            classes += " has-text-align-" + align;
        return new Html("<" + tag + context.Wrapper(classes) + ">" + title + "</" + tag + ">\n");
    }

    private static string? ResolveType(BlockRenderContext context, IRequestContext? request)
    {
        if (context.Context.GetValueOrDefault(BlockContextKeys.Query) is ContentQuery query && query.Types.Count > 0)
            return query.Types[0];
        return context.Context.GetValueOrDefault(BlockContextKeys.ContentType) as string ?? request?.Content?.Type ?? (request?.Contents.Items is { Count: > 0 } items ? items[0].Type : null);
    }

    private static string PostTypeTitle(BlockRenderContext context, string? name, bool prefix, bool preview)
    {
        var translator = PostData.Translator(context.Services);
        var definition = name is null ? null : context.Services.GetService<IContentTypeRegistry>()?.Find(name);
        if (definition is null)
            return preview ? Html.Escape(translator[prefix ? NetPress.Localization.I18n.Mark("QueryTitle.PostTypeExample") : NetPress.Localization.I18n.Mark("QueryTitle.Name")].Value) : string.Empty;
        var label = Translate(context, definition.PluginId, string.IsNullOrEmpty(definition.ItemLabel) ? definition.Label : definition.ItemLabel);
        return Html.Escape(prefix ? translator["QueryTitle.PostTypeLabel", label].Value : label);
    }

    private static string ArchiveTitle(BlockRenderContext context, IRequestContext request, bool showPrefix)
    {
        var translator = PostData.Translator(context.Services);
        var title = translator["QueryTitle.Archives"].Value;
        string? prefix = null;
        if (request.IsTermArchive && request.Term is { } term)
        {
            if (term.Taxonomy == PostFormats.Taxonomy)
            {
                var key = PostFormats.FromSlug(term.Slug) switch
                {
                    "aside" => NetPress.Localization.I18n.Mark("QueryTitle.Asides"),
                    "gallery" => NetPress.Localization.I18n.Mark("QueryTitle.Galleries"),
                    "image" => NetPress.Localization.I18n.Mark("QueryTitle.Images"),
                    "video" => NetPress.Localization.I18n.Mark("QueryTitle.Videos"),
                    "quote" => NetPress.Localization.I18n.Mark("QueryTitle.Quotes"),
                    "link" => NetPress.Localization.I18n.Mark("QueryTitle.Links"),
                    "status" => NetPress.Localization.I18n.Mark("QueryTitle.Statuses"),
                    "audio" => NetPress.Localization.I18n.Mark("QueryTitle.Audio"),
                    "chat" => NetPress.Localization.I18n.Mark("QueryTitle.Chats"),
                    _ => NetPress.Localization.I18n.Mark("QueryTitle.Archives"),
                };
                return Html.Escape(translator[key].Value);
            }
            title = term.Name;
            var definition = context.Services.GetService<ITaxonomyRegistry>()?.Find(term.Taxonomy);
            prefix = term.Taxonomy switch
            {
                "category" => translator["QueryTitle.CategoryPrefix"].Value,
                "tag" => translator["QueryTitle.TagPrefix"].Value,
                _ when definition is not null => translator["QueryTitle.CustomPrefix", Translate(context, definition.PluginId, string.IsNullOrEmpty(definition.ItemLabel) ? definition.Label : definition.ItemLabel)].Value,
                _ => null,
            };
        }
        else if (request.IsAuthorArchive && request.Author is { } author)
        {
            title = author.DisplayName;
            prefix = translator["QueryTitle.AuthorPrefix"].Value;
        }
        else if (request.IsDateArchive && request.Date is { } date)
        {
            var at = new DateTimeOffset(date.Year, date.Month ?? 1, date.Day ?? 1, 12, 0, 0, TimeSpan.Zero);
            // 日期归档只有日历值，避免站点时区将归档日移到前一天。
            var culture = CultureInfo.CurrentCulture;
            if (context.Services.GetService<ISiteInfo>()?.Current.Locale is { Length: > 0 } locale)
            {
                try
                {
                    culture = CultureInfo.GetCultureInfo(locale);
                }
                catch (CultureNotFoundException)
                {
                    // 未知站点区域性沿用当前请求的区域性。
                }
            }
            var format = date.Day.HasValue ? translator["QueryTitle.DayFormat"].Value : date.Month.HasValue ? translator["QueryTitle.MonthFormat"].Value : "yyyy";
            title = at.ToString(format, culture);
            prefix = translator[date.Day.HasValue ? NetPress.Localization.I18n.Mark("QueryTitle.DayPrefix") : date.Month.HasValue ? NetPress.Localization.I18n.Mark("QueryTitle.MonthPrefix") : NetPress.Localization.I18n.Mark("QueryTitle.YearPrefix")].Value;
        }
        else if (request.Route.Types.Count > 0 && context.Services.GetService<IContentTypeRegistry>()?.Find(request.Route.Types[0]) is { } type)
        {
            title = Translate(context, type.PluginId, type.Label);
            prefix = translator["QueryTitle.ArchivesPrefix"].Value;
        }
        return showPrefix && !string.IsNullOrEmpty(prefix)
            ? Html.Escape(prefix) + " <span>" + Html.Escape(title) + "</span>" : Html.Escape(title);
    }

    private static string Translate(BlockRenderContext context, string plugin, string key) =>
        (context.Services.GetService<IStringLocalizerFactory>()?.Create(plugin, string.Empty) ?? PostData.Translator(context.Services))[key].Value;
}
