using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>查询循环的属性（WordPress <c>core/query</c> 的 <c>query</c> 对象摊平成一个个属性，检查器能按 schema 直接出控件）。</summary>
/// <param name="PostType">内容类型（缺省 <c>post</c>）。</param>
/// <param name="PerPage">每页几篇（1–100，缺省 10）。</param>
/// <param name="Offset">跳过前几篇。</param>
/// <param name="Taxonomy">按哪个分类法筛（如 <c>category</c>）。</param>
/// <param name="Terms">术语 slug，逗号分隔。</param>
/// <param name="Author">作者用户 ID。</param>
/// <param name="Search">搜索词。</param>
/// <param name="OrderBy">排序：<c>date</c>、<c>title</c>、<c>modified</c>、<c>menu_order</c>。</param>
/// <param name="Order">方向：<c>desc</c>、<c>asc</c>（对发布时间、标题有效）。</param>
/// <param name="Sticky">置顶：空（优先显示）、<c>ignore</c>（不优先）、<c>exclude</c>（不要置顶）、<c>only</c>（只要置顶）。</param>
/// <param name="Inherit">沿用当前页面的主查询（归档、搜索模板里用）。</param>
/// <param name="ExcludeCurrent">不列当前内容。</param>
/// <param name="TagName">外层标签：<c>div</c>、<c>section</c>、<c>main</c>、<c>aside</c>。</param>
public sealed record QueryAttrs(string? PostType, int? PerPage, int? Offset, string? Taxonomy, string? Terms, long? Author, string? Search, string? OrderBy, string? Order, string? Sticky, bool? Inherit, bool? ExcludeCurrent, string? TagName)
{
    /// <summary>按分类法包含或排除术语；不同条件之间全部满足，与旧的单分类法条件叠加。</summary>
    public IReadOnlyList<QueryTermFilter>? TermFilters { get; set; }

    /// <summary>独立查询最多显示几页；零或未设置表示不限。</summary>
    public int? Pages { get; set; }

    /// <summary>多个作者；旧的 author 单值设置优先。</summary>
    public IReadOnlyList<long>? Authors { get; set; }

    /// <summary>原生父内容筛选，零表示无父内容；仅对层级类型生效。</summary>
    public IReadOnlyList<long>? Parents { get; set; }

    /// <summary>排除指定内容；负数表示导入中尚未解析的排除引用。</summary>
    public IReadOnlyList<long>? Exclude { get; set; }

    /// <summary>文章形式，包含 standard 时也匹配无形式关联的文章。</summary>
    public IReadOnlyList<string>? Formats { get; set; }

    /// <summary>原生配置原文，用于区分原生空每页设置与旧本站默认值。</summary>
    public JsonElement? Query { get; set; }
}

/// <summary>循环查询中的一条分类法条件，同一条件内命中任一术语即匹配。</summary>
public sealed record QueryTermFilter
{
    /// <summary>分类法名称。</summary>
    public string? Taxonomy { get; set; }

    /// <summary>术语 ID。</summary>
    public IReadOnlyList<long>? Ids { get; set; }

    /// <summary>术语别名；旧查询转为多条件时保留，不依赖异步加载名字。</summary>
    public IReadOnlyList<string>? Slugs { get; set; }

    /// <summary>排除命中的术语。</summary>
    public bool Exclude { get; set; }

    /// <summary>分层分类法默认包含后代术语。</summary>
    public bool IncludeChildren { get; set; } = true;
}

/// <summary>
/// 查询循环（<c>core/query</c>）：按属性组好 <see cref="ContentQuery"/>（只取已发布的），作为上下文 <see cref="BlockContextKeys.Query"/> 交给子区块
/// （通常是 <c>core/post-template</c>）；勾了「沿用主查询」时交出当前页面已经查好的结果。外面包一层 <c>np-query</c>。
/// </summary>
public sealed class QueryBlock : BlockRenderer<QueryAttrs>
{
    /// <summary>本循环已执行的查询结果，文章模板、分页和无结果区块共用。</summary>
    internal const string InheritedKey = "netpress.queryResult";
    internal const string AuthoredTypeKey = "netpress.queryAuthoredType";

    private static readonly string[] Tags = ["div", "section", "main", "aside"];

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<QueryAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.TypedAttrs ?? new QueryAttrs(null, null, null, null, null, null, null, null, null, null, null, null, null);
        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [AuthoredTypeKey] = string.IsNullOrWhiteSpace(attrs.PostType) ? "post" : attrs.PostType.Trim(),
        };
        QueryPaginationState pagination;
        var inheritedQuery = false;
        var instance = QueryPaginationState.InstanceKey(context.Inner);
        var wordpress = QueryPaginationState.WordPressKey(context.Block);
        var parameter = wordpress ?? instance;
        if (attrs.Inherit == true && context.Services.GetService<IRequestContext>() is { } request && request.IsResolved)
        {
            inheritedQuery = true;
            extra[InheritedKey] = request.Contents;
            extra[BlockContextKeys.Query] = ContentQuery.FromRoute(request.Route);
            pagination = QueryPaginationState.Inherited(context, request);
        }
        else
        {
            if (attrs.Inherit == true && context.Options.Preview && context.Context.GetValueOrDefault("templateSlug") is string template)
            {
                attrs = await TemplatePreviewAttrsAsync(context.Inner, attrs, template).ConfigureAwait(false);
            }
            else if (attrs.PerPage is null && attrs.Query is { ValueKind: JsonValueKind.Object } native &&
                native.TryGetProperty("perPage", out var perPage) && perPage.ValueKind == JsonValueKind.Null &&
                context.Services.GetService<ISiteOptions>() is { } options)
            {
                attrs = attrs with { PerPage = (await options.ReadingAsync(context.CancellationToken).ConfigureAwait(false)).PostsPerPage };
            }
            var query = Build(attrs);
            var contentTypes = context.Services.GetService<IContentTypeRegistry>();
            var contentType = contentTypes?.Find(query.Types[0]);
            var disallowedType = contentTypes is not null && (contentType is null || !contentType.IsPublic);
            if (contentType is not null
                && context.Services.GetService<ITaxonomyRegistry>() is { } taxonomies)
            {
                var names = taxonomies.ForContentType(contentType).Select(static taxonomy => taxonomy.Name).ToHashSet(StringComparer.Ordinal);
                var accepted = query.TermFilters.Where(filter => attrs.Query.HasValue ? taxonomies.Find(filter.Taxonomy) is not null : names.Contains(filter.Taxonomy)).ToArray();
                query = query with { TermFilters = accepted, Ids = attrs.Query.HasValue && accepted.Length != query.TermFilters.Count ? [-1] : query.Ids };
                if (!contentType.Supports.HasFlag(ContentFeature.Hierarchy))
                    query = query with { ParentIds = [] };
            }

            if (attrs.ExcludeCurrent == true && PostData.ContentId(context.Context) is { } current)
            {
                query = query with { ExcludeIds = [.. query.ExcludeIds, current] };
            }

            query = query with { Page = QueryPaginationState.RequestedPage(context, parameter, instance), Offset = Math.Max(attrs.Offset ?? 0, 0) };
            var result = disallowedType || context.Services.GetService<IContentStore>() is not { } store
                ? ContentPage.Empty
                : await store.QueryAsync(query, context.CancellationToken).ConfigureAwait(false);
            if (wordpress is not null)
            {
                // WP_Query 只在有结果时计算 found_posts，且其计数不扣固定偏移量。
                result = result with { Total = result.Items.Count == 0 ? 0 : (int)Math.Min(int.MaxValue, (long)result.Total + query.Offset) };
            }
            else if (attrs.Pages is > 0)
            {
                result = result with
                {
                    Total = (int)Math.Min(result.Total, (long)attrs.Pages.Value * result.PageSize),
                    Items = query.Page > attrs.Pages.Value ? [] : result.Items,
                };
            }

            extra[BlockContextKeys.Query] = query;
            extra[InheritedKey] = result;
            pagination = QueryPaginationState.Independent(context, result, parameter, instance, wordpress is null ? 0 : attrs.Pages ?? 0);
        }

        extra[QueryPaginationState.ContextKey] = pagination;
        var tag = attrs.TagName is { } name && Tags.Contains(name, StringComparer.Ordinal) ? name : "div";
        var inner = await context.RenderChildrenAsync(extra).ConfigureAwait(false);
        var shared = !inheritedQuery && wordpress is not null && !context.Options.Preview;
        var navigation = shared ? " data-np-query-shared=\"" + Html.Escape(parameter) + "\"" : "";
        if (!context.Options.Preview && context.Block.GetBoolean("enhancedPagination") &&
            context.Services.GetService<IBlockRegistry>() is { } registry)
        {
            if (QueryNavigationAssets.Compatible(context.Block, registry))
            {
                context.Services.GetService<QueryNavigationAssets>()?.Enqueue();
                var translator = PostData.Translator(context.Services);
                navigation += " data-np-query-enhanced=\"true\" data-np-query-key=\"" + Html.Escape(instance) +
                    "\" data-np-query-parameter=\"" + Html.Escape(inheritedQuery ? "page" : parameter) +
                    "\" data-np-query-loading=\"" + Html.Escape(translator["QueryNavigation.Loading"].Value) +
                    "\" data-np-query-loaded=\"" + Html.Escape(translator["QueryNavigation.Loaded"].Value) + "\"";
            }
            else
            {
                navigation += " data-np-query-reload=\"true\"";
            }
        }
        return new Html($"<{tag}{context.Wrapper("np-query")}{navigation}>\n{inner.Value}</{tag}>\n");
    }

    private static async ValueTask<QueryAttrs> TemplatePreviewAttrsAsync(BlockRenderContext context, QueryAttrs attrs, string template)
    {
        var perPage = context.Services.GetService<ISiteOptions>() is { } options
            ? (await options.ReadingAsync(context.CancellationToken).ConfigureAwait(false)).PostsPerPage
            : ContentQuery.DefaultPageSize;
        attrs = attrs with { PerPage = perPage, Taxonomy = null, Terms = null, TermFilters = [] };
        const string archivePrefix = "archive-";
        if (template.StartsWith(archivePrefix, StringComparison.Ordinal) &&
            context.Services.GetService<IContentTypeRegistry>()?.Find(template[archivePrefix.Length..]) is { } type)
        {
            return attrs with { PostType = type.Name };
        }
        if (PostFormatTemplateTerm(template) is { } format)
        {
            return attrs with { Formats = [PostFormats.FromSlug(format)] };
        }

        var name = template.StartsWith("taxonomy-", StringComparison.Ordinal) ? template["taxonomy-".Length..] : template;
        var separator = name.IndexOf('-');
        IReadOnlyList<QueryTermFilter> filters = [];
        if (separator > 0 && name[..separator] is "category" or "tag" &&
            context.Services.GetService<ITermStore>() is { } terms &&
            await terms.FindAsync(name[..separator], name[(separator + 1)..], context.CancellationToken).ConfigureAwait(false) is { } term)
        {
            // 编辑器的示例查询只匹配指定术语，访客的主查询仍包含子分类。
            filters = [new QueryTermFilter { Taxonomy = term.Taxonomy, Ids = [term.Id], IncludeChildren = false }];
        }
        return attrs with { TermFilters = filters };
    }

    internal static string? PostFormatTemplateTerm(string template)
    {
        const string sitePrefix = "taxonomy-post-format-";
        const string wordpressPrefix = "taxonomy-post_format-";
        var slug = template.StartsWith(sitePrefix, StringComparison.Ordinal) ? template[sitePrefix.Length..]
            : template.StartsWith(wordpressPrefix, StringComparison.Ordinal) ? template[wordpressPrefix.Length..] : null;
        return PostFormats.FromSlug(slug) != PostFormats.Standard ? slug : null;
    }

    /// <summary>属性 → 查询。</summary>
    internal static ContentQuery Build(QueryAttrs attrs)
    {
        var type = string.IsNullOrWhiteSpace(attrs.PostType) ? "post" : attrs.PostType.Trim();
        var query = ContentQuery.For(type).WithStatus(ContentStatus.Published).Paged(1, Math.Clamp(attrs.PerPage ?? 10, 1, 100)).OrderBy(attrs.OrderBy switch
        {
            "title" => attrs.Order == "desc" ? ContentOrder.TitleDescending : ContentOrder.TitleAscending,
            "modified" => attrs.Order == "asc" ? ContentOrder.UpdatedAscending : ContentOrder.UpdatedDescending,
            "menu_order" => attrs.Order == "desc" ? ContentOrder.SortOrderDescending : ContentOrder.SortOrder,
            _ => attrs.Order == "asc" ? ContentOrder.PublishedAscending : ContentOrder.PublishedDescending,
        });
        query = query with { ParentIds = attrs.Parents ?? [], ExcludeIds = attrs.Exclude ?? [] };
        if (attrs.Taxonomy is { Length: > 0 } taxonomy && attrs.Terms is { Length: > 0 } terms)
        {
            var slugs = terms.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);  // i18n: ignore
            if (slugs.Length > 0)
            {
                query = query.InTerms(taxonomy.Trim(), slugs);
            }
        }

        if (attrs.TermFilters is { Count: > 0 } filters)
        {
            query = query with
            {
                TermFilters = [.. query.TermFilters, .. filters
                    .Where(static filter => !string.IsNullOrWhiteSpace(filter.Taxonomy) && (filter.Ids is { Count: > 0 } || filter.Slugs is { Count: > 0 }))
                    .Select(static filter => new TermFilter(filter.Taxonomy!.Trim(), filter.Slugs ?? [], filter.Ids ?? [], filter.IncludeChildren) { Exclude = filter.Exclude })],
            };
        }

        if (attrs.Author is { } author && author != 0)
        {
            query = query with { AuthorId = author };
        }
        else if (attrs.Authors is { Count: > 0 } authors)
        {
            query = query with { AuthorIds = authors };
        }

        if (attrs.Formats is { Count: > 0 } formats)
        {
            var accepted = formats.Where(format => format == PostFormats.Standard || PostFormats.All.Contains(format, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
            if (accepted.Length > 0)
            {
                query = query with
                {
                    TermFilters = [.. query.TermFilters, new TermFilter(PostFormats.Taxonomy, [.. accepted.Where(static format => format != PostFormats.Standard).Select(static format => "post-format-" + format)], [], IncludeChildren: false)
                    {
                        MatchUnassigned = accepted.Contains(PostFormats.Standard, StringComparer.Ordinal),
                    }],
                };
            }
        }

        // 未解析的排除条件不能退化为不排除任何内容；源引用回填后自动恢复实际查询。
        if (attrs.Exclude?.Any(static id => id < 0) == true || attrs.TermFilters?.Any(static filter => filter.Exclude && filter.Ids?.Any(static id => id < 0) == true) == true)
            query = query with { Ids = [-1] };

        if (attrs.Search is { Length: > 0 } search)
        {
            query = query with { Search = search.Trim() };
        }

        return attrs.Sticky switch
        {
            "ignore" => query,
            "exclude" => query with { Sticky = false },
            "only" => query with { Sticky = true },
            _ => query with { StickyFirst = true },
        };
    }
}

/// <summary>
/// 文章模板（<c>core/post-template</c>）：取上下文里的查询（<see cref="BlockContextKeys.Query"/>），每篇文章把子区块渲染一遍，
/// 上下文换成那一篇（<see cref="BlockContextKeys.ContentId"/> / <see cref="BlockContextKeys.ContentType"/> / <see cref="BlockContextKeys.ContentRef"/>）；
/// 输出 <c>&lt;ul class="np-post-template"&gt;</c>，每篇一个 <c>li</c>。没有结果什么都不输出。
/// </summary>
public sealed class PostTemplateBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        IReadOnlyList<Content> items;
        if (context.Context.TryGetValue(QueryBlock.InheritedKey, out var inherited) && inherited is ContentPage page)
        {
            items = page.Items;
        }
        else if (context.Context.TryGetValue(BlockContextKeys.Query, out var value) && value is ContentQuery query && context.Services.GetService<IContentStore>() is { } store)
        {
            items = (await store.QueryAsync(query, context.CancellationToken).ConfigureAwait(false)).Items;
        }
        else
        {
            return Html.Empty;
        }

        if (items.Count == 0)
        {
            return Html.Empty;
        }

        var html = new StringBuilder(512);
        html.Append("<ul").Append(context.Wrapper("np-post-template")).Append(">\n");
        var comments = new PostCommentsData([.. items.Select(static item => item.Id).Distinct()]);
        var terms = new PostTermsReadScope([.. items.Select(static item => item.Id).Distinct()]);
        var authors = new PostAuthorReadScope([.. items.Where(static item => item.AuthorId.HasValue).Select(static item => item.AuthorId!.Value).Distinct()]);
        var media = new MediaReadScope([.. items.Where(static item => item.FeaturedMediaId.HasValue).Select(static item => item.FeaturedMediaId!.Value).Distinct()]);
        var avatars = new AvatarReadScope();
        var fieldKey = PreviewFieldKey(context);
        foreach (var item in items)
        {
            context.AddCacheTag("content:" + item.Id.ToString(CultureInfo.InvariantCulture));
            var itemContext = PostData.ContextFor(item);
            itemContext[PostCommentsData.Key] = comments;
            itemContext[PostTermsReadScope.Key] = terms;
            itemContext[PostAuthorReadScope.Key] = authors;
            itemContext[MediaReadScope.Key] = media;
            itemContext[AvatarReadScope.Key] = avatars;
            var inner = await context.RenderChildrenAsync(itemContext).ConfigureAwait(false);
            html.Append("<li class=\"np-post-template__item post-").Append(item.Id.ToString(CultureInfo.InvariantCulture)).Append(" type-").Append(Html.Escape(item.Type)).Append('"');
            if (fieldKey is not null)
                await AppendPreviewFieldAsync(html, context, item, fieldKey).ConfigureAwait(false);
            html.Append('>')
                .Append(inner.Value).Append("</li>\n");
        }

        return new Html(html.Append("</ul>\n").ToString());
    }

    private static string? PreviewFieldKey(BlockRenderContext context) =>
        context.Options.Preview &&
        context.Block.Children is [{ Type: "core/paragraph" or "core/heading", Bindings: { } bindings }] &&
        bindings.GetValueOrDefault("text") is { Source: BlockBindingSources.Field } binding ? binding.Arg("key") : null;

    private static async ValueTask AppendPreviewFieldAsync(StringBuilder html, BlockRenderContext context, Content item, string key)
    {
        // 绑定仍按渲染上下文解析；只有可编辑该结果的作者才得到画布输入所需的原文。
        var services = context.Services;
        var definition = services.GetService<IContentTypeRegistry>()?.Find(item.Type);
        var field = definition?.Field(key);
        if (definition is null || field?.Type is not (FieldTypes.Text or FieldTypes.Textarea or FieldTypes.RichText) ||
            services.GetService<ICurrentUser>() is not { IsAuthenticated: true } user ||
            services.GetService<IContentAuthorizer>() is not { } authorizer ||
            !await authorizer.CanAsync(user.Principal, ContentOperation.Edit, item, context.CancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var translator = PostData.Translator(services);
        html.Append(" data-np-query-field=\"").Append(Html.Escape(key))
            .Append("\" data-np-query-field-type=\"").Append(Html.Escape(item.Type))
            .Append("\" data-np-query-field-owner-title=\"").Append(Html.Escape(item.Title))
            .Append("\" data-np-query-field-type-label=\"").Append(Html.Escape(translator[definition.Label].Value))
            .Append("\" data-np-query-field-version=\"").Append(item.Version.ToString(CultureInfo.InvariantCulture))
            .Append("\" data-np-query-field-label=\"").Append(Html.Escape(translator[field.Label].Value)).Append('"');
        if (field.Type == FieldTypes.Textarea)
            html.Append(" data-np-query-field-multiline=\"true\"");
        if (field.Type == FieldTypes.RichText)
            html.Append(" data-np-query-field-richtext=\"true\"");
        if (item.Fields.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String)
            html.Append(" data-np-query-field-value=\"").Append(Html.Escape(value.GetString())).Append('"');
    }
}

/// <summary>文章标题的属性。</summary>
/// <param name="Level">标题级别（0 为段落，1–6，缺省 2）。</param>
/// <param name="IsLink">链到这篇。</param>
public sealed record PostTitleAttrs(int? Level, bool? IsLink)
{
    /// <summary>链接打开目标。</summary>
    public string? LinkTarget { get; set; }
    /// <summary>作者设置的链接关系。</summary>
    public string? Rel { get; set; }
}

/// <summary>文章标题（<c>core/post-title</c>）：当前内容的标题。</summary>
public sealed class PostTitleBlock : BlockRenderer<PostTitleAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<PostTitleAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var level = Math.Clamp(context.TypedAttrs?.Level ?? 2, 0, 6);
        var tag = level == 0 ? "p" : "h" + level.ToString(CultureInfo.InvariantCulture);
        var classes = "np-post-title" + (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align ? " " + align : "");
        if (await PostData.CurrentAsync(context.Inner).ConfigureAwait(false) is not { } content)
        {
            if (!context.Options.UseTemplateExamples)
                return Html.Empty;
            var label = context.Block.GetString("placeholder");
            label = string.IsNullOrEmpty(label) ? PostData.Translator(context.Services)["Decorations.Title"].Value : label;
            return new Html($"<{tag}{context.Wrapper(classes)}>{Html.Escape(label)}</{tag}>\n");
        }

        var displayTitle = PostData.DisplayTitle(context.Inner, content);
        if (!context.Options.Preview && (displayTitle.Length == 0 || displayTitle == "0"))
            return Html.Empty;
        var title = Html.Escape(displayTitle);
        if (context.TypedAttrs?.IsLink == true && PostData.Permalink(context, content) is { } url)
        {
            var target = context.TypedAttrs.LinkTarget ?? "_self";
            var relValue = target == "_blank" ? BlockSchema.BlankTargetRel(context.TypedAttrs.Rel) : context.TypedAttrs.Rel;
            var rel = relValue is { Length: > 0 } relationship ? " rel=\"" + Html.Escape(relationship) + "\"" : "";
            title = $"<a href=\"{Html.Escape(url)}\" target=\"{Html.Escape(target)}\"{rel}>{title}</a>";
        }

        return new Html($"<{tag}{context.Wrapper(classes)}{PostData.PreviewIdentity(context.Inner, content)}>{title}</{tag}>\n");
    }
}

/// <summary>文章日期的属性。</summary>
/// <param name="Format">.NET 日期格式；空用「常规」设置里的日期格式。</param>
/// <param name="DisplayType">显示哪个时间：<c>date</c>（发布）、<c>modified</c>（修改）。</param>
/// <param name="IsLink">链到这篇。</param>
public sealed record PostDateAttrs(string? Format, string? DisplayType, bool? IsLink);

/// <summary>文章日期（<c>core/post-date</c>）：发布或修改时间，按站点时区与日期格式。</summary>
public sealed class PostDateBlock : BlockRenderer<PostDateAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<PostDateAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await PostData.CurrentAsync(context.Inner).ConfigureAwait(false);
        var machineDate = context.Block.GetString("datetime");
        var legacyModified = false;
        if (machineDate is null && context.Block.Bindings?.ContainsKey("datetime") != true &&
            !(context.Attrs.TryGetProperty("wpBindingDeclarations", out var declarations) && declarations.ValueKind == System.Text.Json.JsonValueKind.Object && declarations.TryGetProperty("datetime", out _)))
        {
            if (content is null)
            {
                return context.Options.UseTemplateExamples
                    ? new Html("<div" + context.Wrapper("np-post-date") + "><time>" + Html.Escape(PostData.Translator(context.Services)[NetPress.Localization.I18n.Mark("PostDate.TemplatePlaceholder")].Value) + "</time></div>\n")
                    : Html.Empty;
            }
            legacyModified = context.TypedAttrs?.DisplayType == "modified";
            machineDate = PostData.MachineDate(context.Services, content, legacyModified);
        }

        // WordPress 编辑器仍显示修改时间，方便选中区块；访客只看到晚于发布的修改。
        if (context.Options.Preview && content is not null && machineDate == "" &&
            (legacyModified || context.Block.Bindings?.GetValueOrDefault("datetime") is { Source: BlockBindingSources.Content } binding && binding.Arg("key") == "modified"))
        {
            machineDate = PostData.MachineDate(context.Services, content.UpdatedAt);
        }

        if (machineDate is null or "" or "0")
            return Html.Empty;

        var text = DateTimeOffset.TryParse(machineDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? await PostData.FormatDateAsync(context, at, context.TypedAttrs?.Format).ConfigureAwait(false) : "";
        var time = $"<time datetime=\"{Html.Escape(machineDate)}\">{Html.Escape(text)}</time>";
        if (context.TypedAttrs?.IsLink == true && content is not null && PostData.Permalink(context, content) is { } url)
            time = $"<a href=\"{Html.Escape(url)}\">{time}</a>";

        var classes = legacyModified ? "np-post-date wp-block-post-date__modified-date" : "np-post-date";
        var alignment = context.Block.GetString("textAlign");
        if (alignment is "left" or "center" or "right")
            classes += " has-text-align-" + alignment;
        return new Html($"<div{context.Wrapper(classes)}>{time}</div>\n");
    }
}

/// <summary>文章摘要的属性。</summary>
/// <param name="Length">没写摘要时从正文截多少字（缺省 120）。</param>
/// <param name="MoreText">「阅读更多」链接的文字；空为不出。</param>
public sealed record PostExcerptAttrs(int? Length, string? MoreText)
{
    /// <summary>原生摘要计数；缺少此字段的旧本站正文仍沿字符模式。</summary>
    public int? ExcerptLength { get; set; }
    /// <summary>更多链接独占段落，缺省为是。</summary>
    public bool? ShowMoreOnNewLine { get; set; }
    /// <summary>嵌入卡片只为实际截短的自动摘要显示更多链接。</summary>
    public bool MoreOnlyWhenTruncated { get; set; }
}

/// <summary>文章摘要（<c>core/post-excerpt</c>）：写了摘要用摘要，没写从正文截；受密码保护的不给。</summary>
public sealed class PostExcerptBlock : BlockRenderer<PostExcerptAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<PostExcerptAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var translator = PostData.Translator(context.Services);
        if (await PostData.CurrentAsync(context.Inner).ConfigureAwait(false) is not { } content)
        {
            return context.Options.UseTemplateExamples
                ? new Html("<div" + context.Wrapper("np-post-excerpt") + "><p class=\"np-post-excerpt__excerpt\">" + Html.Escape(translator[NetPress.Localization.I18n.Mark("PostExcerpt.TemplatePlaceholder")].Value) + "</p></div>\n")
                : Html.Empty;
        }

        var native = context.TypedAttrs?.ExcerptLength is not null;
        var onlyWhenTruncated = context.TypedAttrs?.MoreOnlyWhenTruncated == true;
        var automatic = !content.IsProtected && string.IsNullOrWhiteSpace(content.Excerpt);
        var truncated = false;
        var wordCountType = translator["LatestPosts.WordCountType"].Value;
        var text = native && automatic && !onlyWhenTruncated
            ? PostExcerptSource.For(context, content)
            : PostData.Excerpt(content, native ? int.MaxValue / 4 : Math.Clamp(context.TypedAttrs?.Length ?? PostData.DefaultExcerptLength, 1, 1000), translator);
        var source = text;
        if (native)
        {
            if (!automatic || onlyWhenTruncated)
                source = text = PostExcerptSource.PlainText(text);
            if (!onlyWhenTruncated || automatic)
                (text, truncated) = NativeExcerpt(text, Math.Clamp(context.TypedAttrs!.ExcerptLength!.Value, 0, 100), wordCountType);
        }
        if (!native && text.Length == 0)
            return Html.Empty;
        var canvas = context.Options.Preview && !onlyWhenTruncated;
        var more = "";
        if ((!onlyWhenTruncated || automatic && truncated) && context.TypedAttrs?.MoreText is { Length: > 0 } label &&
            label != "0" && PostData.Permalink(context, content) is { } url)
        {
            if (onlyWhenTruncated)
                url = context.Services.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()?.HttpContext?.Request.PathBase.Value + url;
            var sanitizer = context.Sanitizer();
            var href = canvas ? "" : " href=\"" + Html.Escape(url) + "\"";
            more = "<a class=\"np-post-excerpt__more-link\"" + href + ">" + QuoteBlock.SanitizeCitation(label, sanitizer) + "</a>";
        }
        var sourceAttribute = "";
        if (context.Options.Preview)
        {
            if (!native)
                source = PostExcerptSource.PlainText(PostData.Excerpt(content, int.MaxValue / 4, translator));
            var (sourceText, _) = NativeExcerpt(source, 101, wordCountType);
            sourceAttribute = " data-np-excerpt-source=\"" + Html.Escape(sourceText) + "\"";
        }
        if (canvas && text.Length == 0)
            text = translator["PostLeafSettings.NoExcerpt"].Value;
        var classes = "np-post-excerpt" + (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align ? " " + align : "");
        var inline = context.TypedAttrs?.ShowMoreOnNewLine == false;
        var paragraph = canvas && inline ? "np-post-excerpt__excerpt is-inline" : "np-post-excerpt__excerpt";
        var html = new StringBuilder("<div").Append(context.Wrapper(classes)).Append(PostData.PreviewIdentity(context.Inner, content)).Append(sourceAttribute)
            .Append("><p class=\"").Append(paragraph).Append("\">").Append(Html.Escape(text));
        if (canvas && inline)
            return new Html(html.Append("</p> ").Append(more).Append("</div>\n").ToString());
        if (more.Length > 0 && !inline)
            html.Append("</p><p class=\"np-post-excerpt__more np-post-excerpt__more-text\">").Append(more);
        else if (more.Length > 0)
            html.Append(' ').Append(more);
        return new Html(html.Append("</p></div>\n").ToString());
    }

    private static (string Text, bool Truncated) NativeExcerpt(string text, int length, string countType)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text, "[\\n\\r\\t ]+", " ", RegexOptions.CultureInvariant).Trim(' ');
        if (countType.StartsWith("characters", StringComparison.Ordinal))
        {
            var characters = text.EnumerateRunes().Take(length + 1).ToArray();
            var truncated = characters.Length > length;
            return (string.Concat(characters.Take(length).Select(static character => character.ToString())) + (truncated ? "…" : ""), truncated);
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (string.Join(' ', words.Take(length)) + (words.Length > length ? "…" : ""), words.Length > length);
    }
}

/// <summary>特色图的属性。</summary>
/// <param name="Size">尺寸：<c>thumbnail</c>、<c>medium</c>、<c>large</c>、<c>full</c>（缺省 <c>large</c>）。</param>
/// <param name="IsLink">链到这篇。</param>
public sealed record PostFeaturedImageAttrs(string? Size, bool? IsLink)
{
    /// <summary>链接目标与关系，非链接图像不输出。</summary>
    public string? LinkTarget { get; set; }
    /// <summary>链接关系。</summary>
    public string? Rel { get; set; }
    /// <summary>安全图像比例。</summary>
    public string? AspectRatio { get; set; }
    /// <summary>图像宽度。</summary>
    public JsonElement? Width { get; set; }
    /// <summary>图像高度。</summary>
    public JsonElement? Height { get; set; }
    /// <summary>裁切、包含或填充。</summary>
    public string? Scale { get; set; }
    /// <summary>遮罩百分比。</summary>
    public int DimRatio { get; set; }
}

/// <summary>显示当前内容的特色图；样板可指定使用正文首图回退。</summary>
public sealed class PostFeaturedImageBlock : BlockRenderer<PostFeaturedImageAttrs>
{
    private sealed record ImageSource(string Url, string Alt, int? Width, int? Height, string? SrcSet = null);

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<PostFeaturedImageAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await PostData.CurrentAsync(context.Inner).ConfigureAwait(false) is not { } content)
            return context.Options.UseTemplateExamples ? TemplateExample(context) : Html.Empty;
        var size = context.TypedAttrs?.Size is { Length: > 0 } wanted ? wanted : "large";
        var source = await ResolveFeaturedAsync(context.Inner, content, size).ConfigureAwait(false);
        if (source is null && context.Block.GetBoolean("useFirstImageFromPost") &&
            await CanReadBodyAsync(context.Inner, content).ConfigureAwait(false))
        {
            source = await FirstBodyImageAsync(context.Inner, content.Body).ConfigureAwait(false);
        }
        if (source is null)
        {
            if (context.Options.UseTemplateExamples ||
                context.Options.Preview && context.Context.GetValueOrDefault(BlockContextKeys.PatternThumbnail) is true)
            {
                return TemplateExample(context);
            }
            return context.Inner.Options.Preview
                ? new Html($"<figure{context.Wrapper("np-post-featured-image")}{PostData.PreviewIdentity(context.Inner, content)}></figure>\n") : Html.Empty;
        }

        var image = new StringBuilder(160);
        var filter = ImageDuotone.AppendDefinition(image, context.Block, context.Services);
        image.Append("<img src=\"").Append(Html.Escape(source.Url)).Append("\" alt=\"").Append(Html.Escape(source.Alt)).Append('"');
        var effects = ImageEffects.Build(context.Definition, context.Attrs);
        var styles = new List<string>();
        if (effects.Style is { Length: > 0 } effectStyle)
            styles.Add(effectStyle);
        if (filter is not null)
            styles.Add("filter:url(#" + filter + ")");
        var ratio = ImageDimensions.Ratio(context.TypedAttrs?.AspectRatio);
        var cssWidth = ImageDimensions.Length(context.TypedAttrs?.Width);
        var cssHeight = ImageDimensions.Length(context.TypedAttrs?.Height);
        if (ratio is not null)
            styles.Add("aspect-ratio:" + ratio);
        styles.Add("width:" + (cssWidth ?? "100%"));
        styles.Add("max-width:100%");
        styles.Add("height:" + (cssHeight ?? "auto"));
        styles.Add("object-fit:" + (context.TypedAttrs?.Scale is ("contain" or "fill") and var scale ? scale : "cover"));
        styles.Add("vertical-align:bottom");
        styles.Add("box-sizing:border-box");
        image.Append((effects with { Style = styles.Count > 0 ? string.Join(';', styles) : null }).ToAttributes());
        if (source.Width is { } width && width > 0)
        {
            image.Append(" width=\"").Append(width.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (source.Height is { } height && height > 0)
        {
            image.Append(" height=\"").Append(height.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (source.SrcSet is { } srcSet && source.Width is > 0 and var sourceWidth)
        {
            image.Append(" srcset=\"").Append(Html.Escape(srcSet)).Append('"')
                .Append(CultureInfo.InvariantCulture, $" sizes=\"auto, (max-width: {sourceWidth}px) 100vw, {sourceWidth}px\"");
        }

        image.Append(" loading=\"lazy\" decoding=\"async\">");
        var opacity = Math.Clamp(context.TypedAttrs?.DimRatio ?? 0, 0, 100);
        if (opacity > 0)
        {
            var palette = context.Services.GetService<IThemePalette>();
            var overlay = context.Block.GetString("customOverlayColor");
            if (context.Block.GetString("overlayColor") is { Length: > 0 } slug)
                overlay = palette?.Colors.FirstOrDefault(color => color.Slug == slug)?.Value;
            var gradient = context.Block.GetString("customGradient");
            if (!BlockGradient.IsValid(gradient) && context.Block.GetString("gradient") is { Length: > 0 } preset)
                gradient = palette?.Gradients.FirstOrDefault(item => item.Slug == preset)?.Value;

            var border = ImageEffects.Build(context.Definition, context.Attrs, includeShadow: false);
            var overlayStyle = new StringBuilder("opacity:").Append((opacity / 100d).ToString("0.##", CultureInfo.InvariantCulture));
            if (border.Style is { } borderStyle)
                overlayStyle.Append(';').Append(borderStyle);
            if (gradient is not null && BlockGradient.IsValid(gradient))
                overlayStyle.Append(";background-color:transparent;background-image:").Append(gradient);
            else if (BlockDuotone.TryColor(overlay, out var color))
                overlayStyle.Append(CultureInfo.InvariantCulture, $";background-color:#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}");
            else
                overlayStyle.Append(";background-color:#000");
            image.Append("<span").Append((border with { Style = overlayStyle.ToString() }).ToAttributes("np-post-featured-image__overlay"))
                .Append(" aria-hidden=\"true\"></span>");
        }
        var newTab = context.TypedAttrs?.LinkTarget == "_blank";
        var rel = context.TypedAttrs?.Rel ?? "";
        if (newTab)
            rel = string.Join(' ', rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(static token => !token.Equals("opener", StringComparison.OrdinalIgnoreCase)).Append("noopener").Distinct(StringComparer.OrdinalIgnoreCase));
        var linkLabel = string.IsNullOrWhiteSpace(content.Title) ? "" : " aria-label=\"" + Html.Escape(content.Title) + "\"";
        var inner = context.TypedAttrs?.IsLink == true && PostData.Permalink(context, content) is { } url
            ? $"<a href=\"{Html.Escape(url)}\"{linkLabel}{(newTab ? " target=\"_blank\"" : "")}{(rel.Length > 0 ? " rel=\"" + Html.Escape(rel) + "\"" : "")}>{image}</a>"
            : image.ToString();
        return new Html($"<figure{context.Wrapper("np-post-featured-image")}{PostData.PreviewIdentity(context.Inner, content)}>{inner}</figure>\n");
    }

    private static Html TemplateExample(BlockRenderContext<PostFeaturedImageAttrs> context)
    {
        var width = ImageDimensions.Length(context.TypedAttrs?.Width) ?? "100%";
        var height = ImageDimensions.Length(context.TypedAttrs?.Height);
        var ratio = ImageDimensions.Ratio(context.TypedAttrs?.AspectRatio) ?? "3 / 2";
        var style = $"display:block;width:{width};max-width:100%;aspect-ratio:{ratio}" + (height is null ? "" : ";height:" + height);
        return new Html("<figure" + context.Wrapper("np-post-featured-image") + ">" +
            "<svg aria-hidden=\"true\" class=\"np-post-featured-image__placeholder\" viewBox=\"0 0 100 100\" preserveAspectRatio=\"none\" style=\"" + Html.Escape(style) + "\">" +
            "<rect width=\"100\" height=\"100\" fill=\"#f0f0f0\"/><path d=\"M0 100L100 0\" stroke=\"#a0a0a0\" vector-effect=\"non-scaling-stroke\"/></svg></figure>\n");
    }

    private static async ValueTask<ImageSource?> ResolveFeaturedAsync(BlockRenderContext context, Content content, string size)
    {
        var library = context.Services.GetService<IMediaLibrary>();
        MediaItem? preloaded = null;
        var hasPreloaded = false;
        if (content.FeaturedMediaId is { } mediaId && context.Context.GetValueOrDefault(MediaReadScope.Key) is MediaReadScope scope)
        {
            context.AddCacheTag("media:" + mediaId.ToString(CultureInfo.InvariantCulture));
            preloaded = await scope.ReadAsync(context, mediaId).ConfigureAwait(false);
            hasPreloaded = true;
        }

        FeaturedImage? resolved;
        if (context.Services.GetService<IFeaturedImageResolver>() is { } resolver)
        {
            resolved = await resolver.ResolveAsync(content, new FeaturedImageResolveOptions
            {
                Size = size,
                PreloadedMedia = preloaded,
                HasPreloadedMedia = hasPreloaded,
                AddCacheTag = context.AddCacheTag,
            }, context.CancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (content.FeaturedMediaId is { } id && !hasPreloaded)
            {
                context.AddCacheTag("media:" + id.ToString(CultureInfo.InvariantCulture));
                if (library is not null)
                {
                    preloaded = await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
                }
            }

            resolved = FeaturedImage.From(content, preloaded, library is null ? null : library.UrlFor, size);
        }

        if (resolved is null || !InlineImage.IsSafeSource(resolved.Url))
        {
            return null;
        }

        var sizes = context.Services.GetService<IImageSizeRegistry>();
        var srcSet = !resolved.IsUrlRewritten && library is not null && resolved.Media is { IsImage: true } item &&
            resolved.Width is > 0 and var w && resolved.Height is > 0 and var h
            ? ResponsiveSources(library, sizes, item, resolved.Size, resolved.Url, w, h)
            : null;
        return new ImageSource(resolved.Url, resolved.Alt, resolved.Width, resolved.Height, srcSet);
    }

    private static async ValueTask<ImageSource?> FromMediaAsync(BlockRenderContext context, long id, string size)
    {
        context.AddCacheTag("media:" + id.ToString(CultureInfo.InvariantCulture));
        if (context.Services.GetService<IMediaLibrary>() is not { } library)
        {
            return null;
        }

        var scope = context.Context.GetValueOrDefault(MediaReadScope.Key) as MediaReadScope;
        var item = scope is not null
            ? await scope.ReadAsync(context, id).ConfigureAwait(false)
            : await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return null;
        }
        var variant = size != "full" && item.Variants.TryGetValue(size, out var found) ? found : null;
        var url = variant is null ? item.Url : library.UrlFor(item, size);
        var width = variant?.Width ?? item.Width;
        var height = variant?.Height ?? item.Height;
        var sizes = context.Services.GetService<IImageSizeRegistry>();
        var srcSet = item.IsImage && width is > 0 and var w && height is > 0 and var h
            ? ResponsiveSources(library, sizes, item, variant is null ? null : size, url, w, h)
            : null;
        return new ImageSource(url, item.Alt ?? "", width, height, srcSet);
    }

    private static string? ResponsiveSources(IMediaLibrary library, IImageSizeRegistry? sizes, MediaItem item,
        string? selectedSize, string url, int width, int height)
    {
        if (!IsCandidate(url))
            return null;

        var candidates = new SortedDictionary<int, string> { [width] = url };
        // 单独编辑过的缩略图或裁切尺寸使用自己的内容，其余档只选等比缩放的小图。
        // 原图格式可能含动画时保留原件，现有派生文件只存一帧。
        if (selectedSize is null ? item.MimeType == "image/jpeg" : selectedSize != ImageSizes.Thumbnail && sizes?.Find(selectedSize)?.Crop != true)
        {
            foreach (var (name, variant) in item.Variants)
            {
                if (name == ImageSizes.Thumbnail || sizes?.Find(name)?.Crop == true ||
                    variant.Width <= 0 || variant.Width >= width || variant.Height <= 0 ||
                    Math.Abs((double)variant.Width * height / width - variant.Height) > 1)
                {
                    continue;
                }

                var candidate = library.UrlFor(item, name);
                if (IsCandidate(candidate))
                    candidates.TryAdd(variant.Width, candidate);
            }
        }

        // 只有源图时也声明其尺寸，让纵向布局能在图片下载前用 auto 计算高度。
        return string.Join(", ", candidates.Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Value} {pair.Key}w")));

        static bool IsCandidate(string value) =>
            InlineImage.IsSafeSource(value) && !value.Contains(',', StringComparison.Ordinal) && !value.Any(char.IsWhiteSpace);
    }

    private static async ValueTask<bool> CanReadBodyAsync(BlockRenderContext context, Content content)
    {
        var locked = content.IsProtected && (context.Services.GetService<IContentPasswordGate>()?.IsLocked(content) ?? true);
        if (content.IsPublished && !locked)
            return true;
        if ((!context.Options.Preview && locked) ||
            context.Services.GetService<IHttpContextAccessor>()?.HttpContext is not { } http ||
            context.Services.GetService<IContentAuthorizer>() is not { } authorizer)
        {
            return false;
        }
        return await authorizer.CanAsync(http.User, context.Options.Preview ? ContentOperation.Edit : ContentOperation.Read,
            content, context.CancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<ImageSource?> FirstBodyImageAsync(BlockRenderContext context, BlockTree body)
    {
        foreach (var block in BodyImageOrder(body.Blocks))
        {
            var mediaText = block.Type == "core/media-text";
            if (block.Type == "core/image" || mediaText && block.GetString("mediaType") != "video" && !block.GetBoolean("useFeaturedImage"))
            {
                var url = mediaText ? block.GetString("mediaUrl") : block.GetString("src");
                if (!mediaText && string.IsNullOrEmpty(url))
                    url = block.GetString("url");
                var media = Attribute(block, mediaText ? "mediaId" : "media");
                var fromMedia = media is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var id) && id > 0
                    ? await FromMediaAsync(context, id, block.GetString(mediaText ? "mediaSizeSlug" : "size") ?? "full").ConfigureAwait(false)
                    : null;
                if (!InlineImage.IsSafeSource(url))
                    url = fromMedia?.Url;
                if (InlineImage.IsSafeSource(url))
                {
                    var alt = mediaText ? block.GetString("mediaAlt") ?? "" :
                        block.GetBoolean("isDecorative") ? "" : block.GetString("alt") ?? fromMedia?.Alt ?? "";
                    return new ImageSource(url, alt,
                        ImageDimensions.Pixels(Attribute(block, "width")) ?? fromMedia?.Width,
                        ImageDimensions.Pixels(Attribute(block, "height")) ?? fromMedia?.Height,
                        fromMedia?.Url == url ? fromMedia.SrcSet : null);
                }
            }

            var markup = block.Type switch
            {
                "core/html" or "core/freeform" => block.GetString("html"),
                "core/paragraph" or "core/heading" or "core/list-item" => block.GetString("text"),
                _ => null,
            };
            if (markup?.Contains("<img", StringComparison.OrdinalIgnoreCase) != true)
                continue;
            using var document = new HtmlParser().ParseDocument(markup);
            foreach (var image in document.QuerySelectorAll("img"))
            {
                var url = image.GetAttribute("src");
                if (InlineImage.IsSafeSource(url))
                {
                    return new ImageSource(url, image.GetAttribute("alt") ?? "",
                        PositivePixels(image.GetAttribute("width")), PositivePixels(image.GetAttribute("height")));
                }
            }
        }
        return null;

        static JsonElement? Attribute(Block block, string name) =>
            block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty(name, out var value) ? value : null;

        static int? PositivePixels(string? raw) =>
            int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

        // 右置媒体的保存 HTML 先输出正文，再输出媒体。
        static IEnumerable<Block> BodyImageOrder(IReadOnlyList<Block> blocks)
        {
            foreach (var block in blocks)
            {
                var mediaAfterContent = block.Type == "core/media-text" && block.GetString("mediaPosition") == "right";
                if (!mediaAfterContent)
                    yield return block;
                foreach (var child in BodyImageOrder(block.Children))
                    yield return child;
                if (mediaAfterContent)
                    yield return block;
            }
        }
    }
}

/// <summary>作者的属性。</summary>
/// <param name="IsLink">链到作者归档。</param>
/// <param name="Prefix">名字前的文字（如「作者：」）。</param>
public sealed record PostAuthorAttrs(bool? IsLink, string? Prefix)
{
    /// <summary>头像尺寸。</summary>
    public int? AvatarSize { get; set; }
    /// <summary>显示头像；旧版本迁移显式保留关闭状态。</summary>
    public bool? ShowAvatar { get; set; }
    /// <summary>显示作者介绍。</summary>
    public bool? ShowBio { get; set; }
    /// <summary>原生作者署名前言。</summary>
    public string? Byline { get; set; }
    /// <summary>姓名链接打开目标。</summary>
    public string? LinkTarget { get; set; }
}

/// <summary>作者（<c>core/post-author</c>）：当前内容作者的显示名。</summary>
public sealed class PostAuthorBlock : BlockRenderer<PostAuthorAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<PostAuthorAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await PostData.CurrentAsync(context.Inner).ConfigureAwait(false);
        if (content is not null && context.Services.GetService<IContentTypeRegistry>()?.Find(content.Type) is { } type && !type.Supports.HasFlag(ContentFeature.Author))
            return Html.Empty;
        User? author;
        if (content?.AuthorId is { } authorId)
        {
            var scope = context.Context.GetValueOrDefault(PostAuthorReadScope.Key) as PostAuthorReadScope ?? new PostAuthorReadScope([]);
            author = await scope.ReadAsync(context.Inner, authorId).ConfigureAwait(false);
        }
        else
        {
            author = PostData.ContentId(context.Context) is null && context.Services.GetService<IRequestContext>() is { IsAuthorArchive: true } request ? request.Author : null;
        }
        if (author is null && !(context.Options.UseTemplateExamples && content is null))
            return Html.Empty;
        if (author is not null)
            context.Inner.AddCacheTag("user:" + author.Id.ToString(CultureInfo.InvariantCulture));
        var translator = PostData.Translator(context.Services);
        var name = Html.Escape(author?.DisplayName ?? translator[NetPress.Localization.I18n.Mark("PostAuthor.TemplatePlaceholder")].Value);
        if (author is not null && context.TypedAttrs?.IsLink == true && context.Services.GetService<IPermalinkRouter>() is { } router)
        {
            var link = context.Options.Preview ? "#author-pseudo-link" : Html.Escape(router.AuthorArchiveFor(author.Slug));
            var linkTarget = context.TypedAttrs.LinkTarget ?? "_self";
            var target = context.Options.Preview ? "" : " target=\"" + Html.Escape(linkTarget) + "\"" + (linkTarget == "_blank" ? " rel=\"noopener noreferrer\"" : "");
            name = "<a href=\"" + link + "\"" + target + ">" + name + "</a>";
        }
        var sanitizer = context.Sanitizer();
        var attrs = context.TypedAttrs;
        var classes = "np-post-author" + (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align ? " " + align : "");
        var html = new StringBuilder("<div").Append(context.Wrapper(classes)).Append('>');
        if (attrs?.ShowAvatar == true)
        {
            var size = Math.Clamp(attrs.AvatarSize ?? 48, 1, 512);
            var avatar = author is not null ? await AvatarBlock.RenderUserImageAsync(context.Inner, author, size).ConfigureAwait(false) :
                $"<svg role=\"img\" aria-label=\"{Html.Escape(translator["Avatar.Default"].Value)}\" width=\"{size.ToString(CultureInfo.InvariantCulture)}\" height=\"{size.ToString(CultureInfo.InvariantCulture)}\" viewBox=\"0 0 48 48\"><rect width=\"48\" height=\"48\" fill=\"#f0f0f0\"/><circle cx=\"24\" cy=\"17\" r=\"8\" fill=\"#aaa\"/><path d=\"M8 43a16 16 0 0 1 32 0\" fill=\"#aaa\"/></svg>";
            html.Append("<div class=\"np-post-author__avatar\">").Append(avatar).Append("</div>");
        }
        html.Append("<div class=\"np-post-author__content\">");
        if (attrs?.Byline is { Length: > 0 } byline && byline != "0")
            html.Append("<p class=\"np-post-author__byline\">").Append(QuoteBlock.SanitizeCitation(byline, sanitizer)).Append("</p>");
        else if (attrs?.Byline is null && attrs?.Prefix is { Length: > 0 } prefix)
            html.Append("<span class=\"np-post-author__prefix\">").Append(Html.Escape(prefix)).Append("</span>");
        html.Append("<p class=\"np-post-author__name\">").Append(name).Append("</p>");
        if (attrs?.ShowBio == true && author?.Bio is { Length: > 0 } bio && bio != "0")
            html.Append("<p class=\"np-post-author__bio\">").Append(QuoteBlock.SanitizeCitation(bio, sanitizer)).Append("</p>");
        return new Html(html.Append("</div></div>\n").ToString());
    }
}

/// <summary>文章类区块与绑定数据源共用的取数：当前内容（上下文里的那篇）、固定链接、按站点格式的日期、摘要。</summary>
internal static partial class PostData
{
    /// <summary>没写摘要时从正文截的字数（同 Liquid 的 <c>excerpt</c>）。</summary>
    internal const int DefaultExcerptLength = 120;

    /// <summary>显示标题先加原生密码/私密装饰，再交给现有标题钩子；不改变原始草稿。</summary>
    internal static string DisplayTitle(BlockRenderContext context, Content content)
    {
        var title = content.Title;
        var translator = Translator(context.Services);
        var editorTitle = content.Status == ContentStatus.Private &&
            context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Features.Get<IContentEditorCanvasFeature>()?.ContentId == content.Id;
        if (!string.IsNullOrEmpty(content.Password) && content.Password != "0")
            title = translator["PostTitle.Protected", title].Value;
        else if (content.Status == ContentStatus.Private && !editorTitle)
            title = translator["PostTitle.Private", title].Value;
        return context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(content.Type), title, content.Ref) ?? title;
    }

    /// <summary>只读预览携带实际文章身份，供编辑器核对宿主归属；不进入访客或作者数据。</summary>
    internal static string PreviewIdentity(BlockRenderContext context, Content content) => context.Options.Preview
        ? " data-np-post-id=\"" + content.Id.ToString(CultureInfo.InvariantCulture) + "\" data-np-post-type=\"" + Html.Escape(content.Type) + "\"" : "";

    /// <summary>上下文里放查询循环当前那篇（<see cref="Content"/>）的键，免得每个区块再查一次。</summary>
    internal const string ContentKey = BlockContextKeys.Content;

    /// <summary>取翻译器：容器里没有翻译子系统（脱离 Shell 渲染）时用原文翻译器兜底。</summary>
    /// <param name="services">服务。</param>
    /// <returns>翻译器。</returns>
    internal static IStringLocalizer Translator(IServiceProvider services) => services.GetService<IStringLocalizer>() ?? I18n.Source;

    /// <summary>查询循环里每一篇的上下文。</summary>
    internal static Dictionary<string, object?> ContextFor(Content content) => new(StringComparer.Ordinal)
    {
        [BlockContextKeys.ContentId] = content.Id,
        [BlockContextKeys.ContentType] = content.Type,
        [BlockContextKeys.ContentRef] = new ContentRef(content.Id, content.Type),
        [ContentKey] = content,
    };

    /// <summary>上下文里的内容 ID。</summary>
    internal static long? ContentId(IReadOnlyDictionary<string, object?> context) =>
        context.TryGetValue(BlockContextKeys.ContentId, out var value) ? value switch
        {
            long id => id,
            int id => id,
            _ => null,
        }
        : null;

    /// <summary>上下文里的那篇内容：查询循环给的直接用，否则按 ID 读；给 <paramref name="context"/> 加缓存标签 <c>content:{id}</c>（传无类型的上下文，管线才收得到）。</summary>
    internal static Task<Content?> CurrentAsync(BlockRenderContext context)
    {
        if (ContentId(context.Context) is { } id)
        {
            context.AddCacheTag("content:" + id.ToString(CultureInfo.InvariantCulture));
        }

        return CurrentAsync(context.Context, context.Services, context.CancellationToken);
    }

    /// <summary>上下文里的那篇内容。</summary>
    internal static async Task<Content?> CurrentAsync(IReadOnlyDictionary<string, object?> context, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (ContentId(context) is not { } id)
        {
            return null;
        }

        if (context.TryGetValue(ContentKey, out var value) && value is Content known && known.Id == id)
        {
            return known;
        }

        return services.GetService<IContentStore>() is { } store ? await store.GetAsync(id, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>固定链接（没有前台页面的类型为 <see langword="null"/>）。</summary>
    internal static string? Permalink(BlockRenderContext context, Content content) => Permalink(context.Services, content);

    /// <summary>固定链接。</summary>
    internal static string? Permalink(IServiceProvider services, Content content) =>
        content.Id > 0 && content.Slug.Length > 0 ? services.GetService<IPermalinkRouter>()?.PermalinkFor(content) : null;

    /// <summary>日期区块的机器可读值。WordPress 以秒比较更新与发布的先后。</summary>
    internal static string MachineDate(IServiceProvider services, Content content, bool modified)
    {
        var published = content.PublishedAt ?? content.CreatedAt;
        if (modified && content.UpdatedAt.ToUnixTimeSeconds() <= published.ToUnixTimeSeconds())
            return "";
        return MachineDate(services, modified ? content.UpdatedAt : published);
    }

    /// <summary>保留文章所在站点的时区偏移。</summary>
    internal static string MachineDate(IServiceProvider services, DateTimeOffset date) =>
        WordPressDateFormat.Format(date, SiteZone(services), CultureInfo.InvariantCulture, "Y-m-d\\TH:i:sP");

    private static string SiteZone(IServiceProvider services) => SiteTime.ZoneId(services.GetService<ISiteInfo>()?.Current.TimeZone);

    /// <summary>按站点时区、区域性与日期格式（区块给的优先，没给用「常规」设置的）格式化。</summary>
    internal static Task<string> FormatDateAsync(BlockRenderContext context, DateTimeOffset at, string? format) =>
        FormatDateAsync(context.Services, at, format, context.CancellationToken, context.Block.GetString("wpDateFormat"));

    /// <summary>按站点时区、区域性与日期格式格式化。</summary>
    internal static async Task<string> FormatDateAsync(IServiceProvider services, DateTimeOffset at, string? format, CancellationToken cancellationToken, string? wordPressFormat = null)
    {
        var site = services.GetService<ISiteInfo>()?.Current;
        var zone = SiteZone(services);
        var culture = CultureInfo.InvariantCulture;
        if (site?.Locale is { Length: > 0 } locale)
        {
            try
            {
                culture = CultureInfo.GetCultureInfo(locale);
            }
            catch (CultureNotFoundException)
            {
                // 认不出的区域性按固定区域性
            }
        }

        if (wordPressFormat == "human-diff")
        {
            var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
            var seconds = Math.Abs(now.ToUnixTimeSeconds() - at.ToUnixTimeSeconds());
            var (unit, key) = seconds switch
            {
                < 3600 => (60, ""),
                < 86400 => (3600, I18n.Mark("Time.HourCount")),
                < 604800 => (86400, I18n.Mark("Time.DayCount")),
                < 2592000 => (604800, I18n.Mark("ContentDates.Week")),
                < 31536000 => (2592000, I18n.Mark("Datepicker.Month")),
                _ => (31536000, I18n.Mark("Time.YearCount")),
            };
            var count = Math.Max(1, (long)Math.Round((double)seconds / unit, MidpointRounding.AwayFromZero));
            var translator = Translator(services);
            var unitFormat = unit == 60 ? translator.TranslatePlural("PostDateSettings.Minutes", "PostDateSettings.Minutes", count)
                : translator.TranslatePlural(key, key, count);
            var duration = string.Format(culture, unitFormat, count);
            return at.ToUnixTimeSeconds() > now.ToUnixTimeSeconds()
                ? translator["PostDateSettings.FromNow", duration].Value : translator["ContentRevisions.Ago", duration].Value;
        }
        if (!string.IsNullOrEmpty(wordPressFormat))
            return WordPressDateFormat.Format(at, zone, culture, wordPressFormat);

        if (string.IsNullOrWhiteSpace(format))
        {
            format = services.GetService<IGeneralSettings>() is { } general ? (await general.GetAsync(cancellationToken).ConfigureAwait(false)).DateFormat : "yyyy-MM-dd";
        }

        try
        {
            return SiteTime.DisplayTime(at, zone).ToString(format, culture);
        }
        catch (FormatException)
        {
            return SiteTime.DisplayTime(at, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>摘要：写了用写的；没写从正文的文字截 <paramref name="length"/> 个字；受密码保护的给一句说明。</summary>
    /// <param name="content">内容。</param>
    /// <param name="length">截多少字。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>摘要。</returns>
    internal static string Excerpt(Content content, int length, IStringLocalizer translator)
    {
        if (!string.IsNullOrEmpty(content.Password))
        {
            // 受密码保护的内容不给摘要（照 WordPress 中文版的说法）
            return translator["QueryBlocks.ThereIsNoExcerptBecauseThisIsAProtectedPost"].Value;
        }

        if (!string.IsNullOrWhiteSpace(content.Excerpt))
        {
            return content.Excerpt.Trim();
        }

        var text = new StringBuilder();
        foreach (var block in BlockVisibilitySupport.PublishedBlocks(content.Body.Blocks))
        {
            string[] names = block.Type == "core/pullquote" ? ["value", "citation"] : block.Type is "core/preformatted" or "core/verse" ? ["content"] : ["text", "html", "caption", "citation"];
            foreach (var name in names)
            {
                if (block.GetString(name) is { Length: > 0 } value)
                {
                    text.Append(' ').Append(System.Net.WebUtility.HtmlDecode(Tags().Replace(value, " ")));
                }
            }

            if (text.Length > length * 4)
            {
                break;
            }
        }

        var plain = Spaces().Replace(text.ToString(), " ").Trim();
        return plain.Length <= length ? plain : plain[..length].TrimEnd() + "…";
    }

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}

/// <summary>单次 Query 循环内按 ID 批量预加载封面/特色媒体，避免子块逐条往返读取。</summary>
internal sealed class MediaReadScope(IReadOnlyList<long> ids)
{
    internal const string Key = "netpress.mediaReadScope";

    private readonly HashSet<long> _pageIds = [.. ids];
    private readonly Dictionary<long, Task<MediaItem?>> _single = [];
    private Task<IReadOnlyDictionary<long, MediaItem>>? _page;

    internal async Task<MediaItem?> ReadAsync(BlockRenderContext context, long id)
    {
        if (id <= 0 || context.Services.GetService<IMediaLibrary>() is not { } library)
        {
            return null;
        }

        if (_pageIds.Contains(id))
        {
            _page ??= library.ForIdsAsync(ids, context.CancellationToken);
            var page = await _page.ConfigureAwait(false);
            return page.GetValueOrDefault(id);
        }

        if (!_single.TryGetValue(id, out var result))
        {
            _single[id] = result = library.GetAsync(id, context.CancellationToken);
        }

        return await result.ConfigureAwait(false);
    }
}
