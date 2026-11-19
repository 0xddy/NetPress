using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>当前查询的归档、搜索或内容类型标题；预览使用原生编辑器的示意文字。</summary>
public sealed class QueryTitleBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var type = context.Block.GetString("type");
        var translator = PostData.Translator(context.Services);
        var prefix = context.Block.GetBoolean("showPrefix", true);
        var search = context.Block.GetBoolean("showSearchTerm", true);
        string title;
        if (context.Options.Preview || context.Options.UseTemplateExamples)
        {
            title = type switch
            {
                "archive" => Html.Escape(await ArchivePreviewTitleAsync(context, prefix).ConfigureAwait(false)),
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

    private static async ValueTask<string> ArchivePreviewTitleAsync(BlockRenderContext context, bool prefix)
    {
        var translator = PostData.Translator(context.Services);
        var slug = context.Context.GetValueOrDefault("templateSlug") as string;
        string? label = null;
        string? name = null;
        if (slug is "author" || slug?.StartsWith("author-", StringComparison.Ordinal) == true)
        {
            label = translator["Rows.Author"].Value;
            if (slug.Length > "author-".Length && context.Services.GetService<IUserDirectory>() is { } users)
                name = (await users.FindBySlugAsync(slug["author-".Length..], context.CancellationToken).ConfigureAwait(false))?.DisplayName;
        }
        else if (slug is not null && QueryBlock.PostFormatTemplateTerm(slug) is null &&
            context.Services.GetService<ITaxonomyRegistry>() is { } taxonomies)
        {
            const string taxonomyPrefix = "taxonomy-";
            var key = slug.StartsWith(taxonomyPrefix, StringComparison.Ordinal) ? slug[taxonomyPrefix.Length..] : slug;
            var taxonomy = taxonomies.All.Where(item => item.IsPublic &&
                (slug.StartsWith(taxonomyPrefix, StringComparison.Ordinal) || item.Name is "category" or "tag") &&
                (key == item.Name || key.StartsWith(item.Name + "-", StringComparison.Ordinal)))
                .MaxBy(static item => item.Name.Length);
            if (taxonomy is not null)
            {
                label = Translate(context, taxonomy.PluginId, string.IsNullOrEmpty(taxonomy.ItemLabel) ? taxonomy.Label : taxonomy.ItemLabel);
                if (key.Length > taxonomy.Name.Length + 1 && context.Services.GetService<ITermStore>() is { } terms)
                {
                    var target = key[(taxonomy.Name.Length + 1)..];
                    var term = await terms.FindAsync(taxonomy.Name, target, context.CancellationToken).ConfigureAwait(false);
                    if (term is null && taxonomy.Name is not ("category" or "tag" or PostFormats.Taxonomy) &&
                        long.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                        await terms.GetAsync(id, context.CancellationToken).ConfigureAwait(false) is { } byId && byId.Taxonomy == taxonomy.Name)
                    {
                        term = byId;
                    }
                    name = term?.Name;
                }
            }
        }
        if (string.IsNullOrEmpty(label))
            return translator[prefix ? NetPress.Localization.I18n.Mark("QueryTitle.ArchiveExample") : NetPress.Localization.I18n.Mark("QueryTitle.ArchivePlaceholder")].Value;
        return prefix ? translator["QueryTitle.ArchivePreviewWithType", label, name ?? translator["QueryTitle.Name"].Value].Value :
            name ?? translator["QueryTitle.ArchivePreviewName", label].Value;
    }

    private static string? ResolveType(BlockRenderContext context, IRequestContext? request)
    {
        if (context.Context.GetValueOrDefault(QueryBlock.AuthoredTypeKey) is string authored)
            return authored;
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
        return Html.Escape(prefix ? translator[preview ? NetPress.Localization.I18n.Mark("QueryTitle.PostTypePreviewLabel") : NetPress.Localization.I18n.Mark("QueryTitle.PostTypeLabel"), label].Value : label);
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
