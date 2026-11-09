using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>GET /api/v1/patterns</c>（要登录）：编辑器插入器「样板」页签的数据——插件、主题与已发布的用户样板，加分类。
/// 用户样板的增删改走 <c>/api/v1/content/pattern</c>（同别的内容类型，能力 <c>content:pattern:*</c>）。
/// </summary>
public static class PatternEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/patterns", ListAsync)
            .WithTags("区块")  // i18n: ignore
            .WithName("ListPatterns")
            .WithSummary("插入器的样板：插件、主题、已发布的用户样板（type 只要能在这类内容里用的），加分类（用户样板分类法里有同名术语的带 termId）；要登录");  // i18n: ignore
    }

    private static async Task<IResult> ListAsync(HttpContext http, string? type, IStringLocalizer translator, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (http.RequestServices.GetService<IBlockPatterns>() is not { } patterns)
        {
            return Results.Ok(new PatternsResponse());
        }

        var items = await patterns.ListAsync(string.IsNullOrWhiteSpace(type) ? null : type.Trim(), cancellationToken);
        var editable = new HashSet<long>();
        if (http.RequestServices.GetService<IContentStore>() is { } contents && http.RequestServices.GetService<IContentAuthorizer>() is { } authorizer)
        {
            var ids = items.Where(static item => item.Source == BlockPatternSource.User && item.ContentId is not null).Select(static item => item.ContentId!.Value).Distinct();
            foreach (var batch in ids.Chunk(ContentQuery.MaxPageSize))
            {
                var page = await contents.QueryAsync(new ContentQuery { Types = [PatternContent.Type], Statuses = ContentStatus.All, Ids = batch, PageSize = batch.Length }, cancellationToken);
                foreach (var item in page.Items)
                {
                    if (await authorizer.CanAsync(http.User, ContentOperation.Edit, item, cancellationToken))
                        editable.Add(item.Id);
                }
            }
        }
        var categories = (await patterns.CategoriesAsync(cancellationToken)).ToList();
        foreach (var name in items.SelectMany(static p => p.Categories).Distinct(StringComparer.Ordinal))
        {
            if (!categories.Exists(c => c.Name == name))
            {
                categories.Add(new BlockPatternCategory(name, name));   // 样板里写了没登记的分类：按名字显示
            }
        }

        // 用户样板的分类是术语：同名（slug）的术语给出 ID，编辑器「创建样板」勾分类时要用
        var termIds = new Dictionary<string, long>(StringComparer.Ordinal);
        if (categories.Count > 0
            && http.RequestServices.GetService<ITaxonomyRegistry>()?.Find(PatternContent.CategoryTaxonomy) is not null
            && http.RequestServices.GetService<ITermStore>() is { } terms)
        {
            var found = await terms.QueryAsync(new TermQuery { Taxonomy = PatternContent.CategoryTaxonomy, Slugs = [.. categories.Select(static c => c.Name)], PageSize = categories.Count }, cancellationToken);
            foreach (var term in found.Items)
            {
                termIds[term.Slug] = term.Id;
            }
        }

        return Results.Ok(new PatternsResponse
        {
            Items = [.. items.Select(p => new PatternResponse
            {
                Name = p.Name,
                Title = p.Source == BlockPatternSource.User ? p.Title : ApiText.Translate(factory.Create(p.Owner, string.Empty), p.Title),
                Description = p.Source == BlockPatternSource.User || p.Description is null ? p.Description : ApiText.Translate(factory.Create(p.Owner, string.Empty), p.Description),
                Categories = p.Categories,
                Keywords = p.Source == BlockPatternSource.User ? p.Keywords : [.. p.Keywords.Select(keyword => ApiText.Translate(factory.Create(p.Owner, string.Empty), keyword))],
                BlockTypes = p.BlockTypes,
                ViewportWidth = p.ViewportWidth,
                Source = p.Source switch
                {
                    BlockPatternSource.Theme => "theme",
                    BlockPatternSource.User => "user",
                    _ => "plugin",
                },
                Synced = p.Synced,
                Id = p.ContentId,
                CanEdit = p.ContentId is { } id && editable.Contains(id),
                Content = p.Content,
            })],
            Categories = [.. categories.Select(c => new PatternCategoryResponse
            {
                Name = c.Name,
                Label = c.Label,
                Description = c.Description,
                TermId = termIds.TryGetValue(c.Name, out var id) ? id : null,
            })],
        });
    }
}
