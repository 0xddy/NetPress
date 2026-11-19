using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;
using NetPress.Settings;

namespace NetPress.Blocks;

/// <summary>依据外层请求生成面包屑；单篇分支才使用区块内容上下文。</summary>
public sealed class BreadcrumbsBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services.GetService<IPermalinkRouter>() is not { } router)
            return Html.Empty;
        var request = context.Options.Preview ? null : context.Services.GetService<IRequestContext>();
        if (request?.IsFrontPage == true && !context.Block.GetBoolean("showOnHomePage"))
            return Html.Empty;
        context.AddCacheTag(CacheTags.Contents);
        context.AddCacheTag(CacheTags.Terms);
        context.AddCacheTag(CacheTags.Settings(ReadingSettings.Key));
        var translator = PostData.Translator(context.Services);
        var items = new List<Item>();
        var paged = request?.Page > 1;
        var reading = context.Services.GetService<ISiteOptions>() is { } options
            ? await options.ReadingAsync(context.CancellationToken).ConfigureAwait(false) : new ReadingSettings();
        var store = context.Services.GetService<IContentStore>();
        if (context.Block.GetBoolean("showHomeItem", true))
            items.Add(new(translator["BreadcrumbsBlock.Home"].Value, request?.IsFrontPage == true && !paged ? null : router.FrontPage()));
        if (request?.IsPostsPage == true || request?.IsFrontPage == true && reading.FrontPage == FrontPageMode.Posts)
        {
            if (reading.PostsPageId is { } postsId && store is not null && await store.GetAsync(postsId, context.CancellationToken).ConfigureAwait(false) is { } postsPage)
                items.Add(new(Title(postsPage.Title), paged ? router.PermalinkFor(postsPage) : null, true));
            if (paged)
                AddPage(request.Page);
        }
        else if (request?.IsFrontPage == true)
        {
            if (request.Page > 1)
                AddPage(request.Page);
        }
        else if (request?.IsSearch == true)
        {
            var words = (request.Route.Search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var search = string.Join(' ', words.Take(10)) + (words.Length > 10 ? "…" : "");
            if (translator["LatestPosts.WordCountType"].Value.StartsWith("characters", StringComparison.Ordinal))
            {
                var runes = string.Join(' ', words).EnumerateRunes().Take(11).ToArray();
                search = string.Concat(runes.Take(10).Select(value => value.ToString())) + (runes.Length > 10 ? "…" : "");
            }
            items.Add(new(translator["BreadcrumbsBlock.Search", search].Value, paged ? router.PageFor(request.Route, 1) : null));
            if (paged)
                AddPage(request.Page);
        }
        else if (request?.Is404 == true)
        {
            items.Add(new(translator["BreadcrumbsBlock.NotFound"].Value));
        }
        else if (request?.IsArchive == true)
        {
            if (request.Term is { } term)
            {
                await AddTermAncestorsAsync(term).ConfigureAwait(false);
                items.Add(new(term.Name, paged ? router.TermArchiveFor(term.Taxonomy, term.Slug) : null));
            }
            else if (request.Date is { } date)
            {
                var culture = DateWidgetData.Culture(context);
                var year = date.Year.ToString(culture);
                items.Add(new(year, date.Month is not null || paged ? router.DateArchiveFor(new DateArchive(date.Year)) : null));
                if (date.Month is { } month)
                    items.Add(new(DateWidgetData.MonthName(culture, month, false), date.Day is not null || paged ? router.DateArchiveFor(new DateArchive(date.Year, month)) : null));
                if (date.Day is { } day)
                    items.Add(new(day.ToString(culture), paged ? router.DateArchiveFor(date) : null));
            }
            else if (request.Author is { } author)
            {
                items.Add(new(author.DisplayName, paged ? router.AuthorArchiveFor(author.Slug) : null));
            }
            else if (request.Route.Type is { } type && context.Services.GetService<IContentTypeRegistry>()?.Find(type) is { } definition)
            {
                items.Add(new(definition.Label, paged ? router.ArchiveFor(type) : null));
            }
            if (paged)
                AddPage(request.Page);
        }
        else
        {
            var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
            if (content is null)
                return context.Options.Preview ? Placeholder(false) : Html.Empty;
            var trail = content;
            var types = context.Services.GetService<IContentTypeRegistry>();
            var definition = types?.Find(trail.Type);
            if (definition?.Supports.HasFlag(ContentFeature.Hierarchy) != true && trail.ParentId is > 0 && store is not null)
            {
                // 附件沿父文章构建路径，当前项仍是附件；不把父文章额外插入原生路径。
                var parentId = trail.ParentId.Value;
                var parent = await store.QueryAsync(new ContentQuery { Ids = [parentId], Statuses = [ContentStatus.Published], PageSize = 1, NoCache = context.Options.Preview }, context.CancellationToken).ConfigureAwait(false);
                trail = parent.Items.FirstOrDefault(value => value.Id == parentId) ?? trail;
                definition = types?.Find(trail.Type);
            }
            var taxonomies = context.Services.GetService<ITaxonomyRegistry>()?.All
                .Where(value => value.IsPublic && definition is not null && value.AppliesTo(definition)).ToArray() ?? [];
            var showTerms = definition?.Supports.HasFlag(ContentFeature.Hierarchy) != true && trail.ParentId is null or 0
                || taxonomies.Length > 0 && context.Block.GetBoolean("prefersTaxonomy");
            if (context.Options.Preview && !showTerms && definition?.Supports.HasFlag(ContentFeature.Hierarchy) != true)
                return Placeholder(false);
            Term? selectedTerm = null;
            if (showTerms && context.Services.GetService<ITermStore>() is { } assignedTerms)
            {
                foreach (var taxonomy in taxonomies)
                {
                    if (!trail.Terms.TryGetValue(taxonomy.Name, out var ids) || ids.Count == 0)
                        continue;
                    var result = await assignedTerms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, Ids = ids, PageSize = 1, Order = TermOrder.Name }, context.CancellationToken).ConfigureAwait(false);
                    selectedTerm = result.Items.FirstOrDefault(value => value.Taxonomy == taxonomy.Name && ids.Contains(value.Id));
                    if (selectedTerm is not null)
                        break;
                }
            }
            if (context.Options.Preview && showTerms && selectedTerm is null)
                return Placeholder(true);
            if (router.ArchiveFor(trail.Type) is { } archive && archive.TrimEnd('/') != router.FrontPage().TrimEnd('/'))
            {
                var label = definition?.Label ?? trail.Type;
                if (trail.Type == "post" && reading.PostsPageId is { } postsId && store is not null && await store.GetAsync(postsId, context.CancellationToken).ConfigureAwait(false) is { } postsPage)
                    label = Title(postsPage.Title);
                items.Add(new(label, archive));
            }
            if (showTerms && selectedTerm is { } selected)
            {
                await AddTermAncestorsAsync(selected).ConfigureAwait(false);
                items.Add(new(selected.Name, router.TermArchiveFor(selected.Taxonomy, selected.Slug)));
            }
            else if (!showTerms && store is not null)
            {
                await AddContentAncestorsAsync(context, store, router, trail, items).ConfigureAwait(false);
            }
            var query = context.Options.Preview ? null : context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Query;
            var commentPage = PositivePage(query?["cpage"].ToString());
            var contentPage = Math.Max(request?.Page ?? 1, PositivePage(query?["page"].ToString()));
            var page = commentPage > 1 ? commentPage : contentPage;
            items.Add(new(Title(content.Title), page > 1 ? router.PermalinkFor(content) : null, true));
            if (page > 1)
                AddPage(page, commentPage > 1);
        }
        if (!context.Block.GetBoolean("showCurrentItem", true) && items.Count > 0)
            items.RemoveAt(items.Count - 1);
        return RenderItems(context, items);

        Html Placeholder(bool terms)
        {
            if (context.Context.GetValueOrDefault("templateSlug") is string { Length: > 0 } && PostData.ContentId(context.Context) is null)
            {
                items.Add(new(translator["BreadcrumbsBlock.SamplePage"].Value, "#breadcrumbs-page"));
            }
            else if (terms)
            {
                items.Add(new(translator["BreadcrumbsBlock.Category"].Value, "#breadcrumbs-category"));
            }
            else
            {
                items.Add(new(translator["BreadcrumbsBlock.Ancestor"].Value, "#breadcrumbs-ancestor"));
                items.Add(new(translator["BreadcrumbsBlock.Parent"].Value, "#breadcrumbs-parent"));
            }
            if (context.Block.GetBoolean("showCurrentItem", true))
                items.Add(new(translator["BreadcrumbsBlock.Current"].Value));
            return RenderItems(context, items);
        }

        string Title(string value) => value.Length == 0 ? translator["BreadcrumbsBlock.NoTitle"].Value : value;
        void AddPage(int page, bool comments = false) => items.Add(new(translator[comments ? NetPress.Localization.I18n.Mark("BreadcrumbsBlock.CommentsPage") : NetPress.Localization.I18n.Mark("BreadcrumbsBlock.Page"), page].Value));
        async Task AddTermAncestorsAsync(Term term)
        {
            if (context.Services.GetService<ITaxonomyRegistry>()?.Find(term.Taxonomy)?.Hierarchical != true || context.Services.GetService<ITermStore>() is not { } terms)
                return;
            if (terms is ITermAncestryStore ancestors)
            {
                var path = await ancestors.QueryAncestorsAsync(term.Id, term.Taxonomy, cancellationToken: context.CancellationToken).ConfigureAwait(false);
                foreach (var parent in path.Items)
                    items.Add(new(parent.Name, router.TermArchiveFor(parent.Taxonomy, parent.Slug)));
            }
            else
            {
                // 自定义旧存储兼容路径仍有上限；内置存储始终使用一次 SQL 的精简投影。
                var parents = new List<Term>();
                var seen = new HashSet<long> { term.Id };
                for (var id = term.ParentId; id is > 0 && parents.Count < 256 && seen.Add(id.Value);)
                {
                    if (await terms.GetAsync(id.Value, context.CancellationToken).ConfigureAwait(false) is not { } parent || parent.Taxonomy != term.Taxonomy)
                        break;
                    parents.Add(parent);
                    id = parent.ParentId;
                }
                parents.Reverse();
                foreach (var parent in parents)
                    items.Add(new(parent.Name, router.TermArchiveFor(parent.Taxonomy, parent.Slug)));
            }
        }
    }

    private static Html RenderItems(BlockRenderContext context, List<Item> items)
    {
        if (items.Count == 0)
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var separator = new StringBuilder("--separator:\"");
        // 每个 Unicode 标量均转为 CSS 十六进制转义，控制字符和声明分隔符不能逃逸字符串。
        foreach (var rune in (context.Block.GetString("separator") ?? "/").EnumerateRunes())
            separator.Append('\\').Append((rune.Value == 0 ? 0xfffd : rune.Value).ToString("x", CultureInfo.InvariantCulture)).Append(' ');
        separator.Append('"');
        var wrapper = context.WrapperAttributes with { Style = separator + ";" + context.WrapperAttributes.Style };
        var html = new StringBuilder("<nav").Append(wrapper.ToAttributes("np-block-breadcrumbs wp-block-breadcrumbs"))
            .Append(" aria-label=\"").Append(Html.Escape(translator["BreadcrumbsBlock.Title"].Value)).Append("\"><ol>");
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        foreach (var item in items)
        {
            var label = item.Rich ? sanitizer.SanitizeBlockInline(item.Label) : Html.Escape(item.Label);
            html.Append("<li>");
            if (item.Url is { Length: > 0 } url && (url.StartsWith("#breadcrumbs-", StringComparison.Ordinal) || url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) || Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
                html.Append("<a href=\"").Append(Html.Escape(url)).Append("\">").Append(label).Append("</a>");
            else
                html.Append("<span aria-current=\"page\">").Append(label).Append("</span>");
            html.Append("</li>");
        }
        return new Html(html.Append("</ol></nav>\n").ToString());

    }

    private static int PositivePage(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : 1;

    private static async Task AddContentAncestorsAsync(BlockRenderContext context, IContentStore store, IPermalinkRouter router, Content content, List<Item> items)
    {
        if (content.ParentId is not > 0 || content.ParentId == content.Id)
            return;
        var query = new ContentQuery { Statuses = [ContentStatus.Published], NoCache = context.Options.Preview };
        var outlines = new List<ContentOutline>();
        if (store is IContentAncestryStore ancestors)
        {
            // 从快照父级开始，未保存的父级改动也能预览，不误用数据库里旧的起点父级。
            var path = await ancestors.QueryAncestorsAsync(content.ParentId.Value, query, context.CancellationToken).ConfigureAwait(false);
            // 草稿把后代选为父级时，遇到当前文章即停止，不继续显示其数据库旧父链。
            var cycleIndex = path.Items.ToList().FindIndex(value => value.Id == content.Id);
            outlines.AddRange(path.Items.Skip(cycleIndex + 1).TakeLast(255));
            var parentQuery = query with { Ids = [content.ParentId.Value], PageSize = 1 };
            if (store is IContentOutlineStore projection)
                outlines.AddRange((await projection.QueryOutlineAsync(parentQuery, context.CancellationToken).ConfigureAwait(false)).Items.Where(value => value.Id == content.ParentId.Value && value.Id != content.Id));
            else
                outlines.AddRange((await store.QueryAsync(parentQuery, context.CancellationToken).ConfigureAwait(false)).Items.Where(value => value.Id == content.ParentId.Value && value.Id != content.Id).Select(value => new ContentOutline(value.Id, value.ParentId, value.Type, value.Slug, value.Title)));
        }
        else
        {
            var seen = new HashSet<long> { content.Id };
            for (var id = content.ParentId; id is > 0 && outlines.Count < 256 && seen.Add(id.Value);)
            {
                var page = await store.QueryAsync(query with { Ids = [id.Value], PageSize = 1 }, context.CancellationToken).ConfigureAwait(false);
                var parent = page.Items.FirstOrDefault(value => value.Id == id.Value);
                if (parent is null)
                    break;
                outlines.Add(new(parent.Id, parent.ParentId, parent.Type, parent.Slug, parent.Title));
                id = parent.ParentId;
            }
            outlines.Reverse();
        }
        var complexIds = outlines.Where(value => router is not ISlugPermalinkRouter slugRouter || !slugRouter.CanLinkBySlug(value.Type)).Select(value => value.Id).Distinct().ToArray();
        var full = new Dictionary<long, Content>();
        // 复杂固定链接需要日期/作者等字段；只批量读取有界祖先，不对每层读取正文。
        foreach (var chunk in complexIds.Chunk(ContentQuery.MaxPageSize))
        {
            var page = await store.QueryAsync(query with { Ids = chunk, PageSize = chunk.Length }, context.CancellationToken).ConfigureAwait(false);
            foreach (var value in page.Items.Where(value => chunk.Contains(value.Id)))
                full.TryAdd(value.Id, value);
        }
        foreach (var value in outlines.DistinctBy(value => value.Id))
        {
            var url = complexIds.Contains(value.Id) ? full.TryGetValue(value.Id, out var complete) ? router.PermalinkFor(complete) : null : router.PermalinkFor(value.Type, value.Slug);
            if (url is null)
                continue;
            var label = value.Title.Length == 0 ? PostData.Translator(context.Services)[NetPress.Localization.I18n.Mark("BreadcrumbsBlock.NoTitle")].Value : value.Title;
            items.Add(new(label, url, true));
        }
    }

    private sealed record Item(string Label, string? Url = null, bool Rich = false);
}
