using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/terms/{taxonomy}</c>：术语的列表与增删改查。读不用登录，写要 <c>terms:{taxonomy}:manage</c>。</summary>
public static class TermEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/terms/{taxonomy}").WithTags("术语");  // i18n: ignore
        group.MapGet("/", ListAsync).WithName("ListTerms").WithSummary("列出某分类法的术语：search、parent、topLevel、hideEmpty、order=count、page、pageSize");  // i18n: ignore
        group.MapPost("/", CreateAsync).WithName("CreateTerm");
        group.MapGet("/{id:long}", GetAsync).WithName("GetTerm");
        group.MapPut("/{id:long}", UpdateAsync).WithName("UpdateTerm");
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteTerm");
    }

    private static async Task<IResult> ListAsync(HttpContext http, string taxonomy, ITaxonomyRegistry taxonomies, ITermStore terms, IPermalinkRouter router, ApiOptions options, ITranslator translator, CancellationToken cancellationToken)
    {
        if (taxonomies.Find(taxonomy) is not { } definition)
        {
            return Problems.NotFound(translator, translator["分类法 {0} 没有注册", taxonomy]);
        }

        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, TermQuery.DefaultPageSize, options.MaxPageSize);
        var query = new TermQuery
        {
            Taxonomy = definition.Name,
            Search = ContentEndpoints.Value(q["search"]) ?? ContentEndpoints.Value(q["q"]),
            ParentId = ContentEndpoints.Long(q["parent"]),
            TopLevel = string.Equals(ContentEndpoints.Value(q["topLevel"]), "true", StringComparison.OrdinalIgnoreCase),
            HideEmpty = string.Equals(ContentEndpoints.Value(q["hideEmpty"]), "true", StringComparison.OrdinalIgnoreCase),
            Slugs = ContentEndpoints.Split(q["slug"]),
            Page = page,
            PageSize = size,
            Order = string.Equals(ContentEndpoints.Value(q["order"]), "count", StringComparison.OrdinalIgnoreCase) ? TermOrder.CountDescending : TermOrder.Name,
        };
        var result = await terms.QueryAsync(query, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<TermResponse>([.. result.Items.Select(t => Mappers.ToResponse(t, router))], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetAsync(HttpContext http, string taxonomy, long id, ITaxonomyRegistry taxonomies, ITermStore terms, IPermalinkRouter router, ITranslator translator, CancellationToken cancellationToken)
    {
        if (taxonomies.Find(taxonomy) is not { } definition)
        {
            return Problems.NotFound(translator, translator["分类法 {0} 没有注册", taxonomy]);
        }

        var term = await terms.GetAsync(id, cancellationToken);
        if (term is null || term.Taxonomy != definition.Name)
        {
            return Problems.NotFound(translator, translator["术语 {0} 不存在", id]);
        }

        if (Etags.NotModified(http, term.Version))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        Etags.Write(http, term.Version);
        return Results.Ok(Mappers.ToResponse(term, router));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, string taxonomy, TermWriteRequest body, ITaxonomyRegistry taxonomies, ITermStore terms, ICapabilityChecker checker, IPermalinkRouter router, ITranslator translator, CancellationToken cancellationToken)
    {
        if (taxonomies.Find(taxonomy) is not { } definition)
        {
            return Problems.NotFound(translator, translator["分类法 {0} 没有注册", taxonomy]);
        }

        if (await Manage(http, definition.Name, checker, cancellationToken) is { } denied)
        {
            return denied;
        }

        var result = await terms.SaveAsync(Apply(new TermDraft(definition.Name), body), cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(translator, result.Messages);
        }

        Etags.Write(http, result.Term!.Version);
        return Results.Created($"/api/v1/terms/{definition.Name}/{result.Term.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Term, router));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, string taxonomy, long id, TermWriteRequest body, ITaxonomyRegistry taxonomies, ITermStore terms, ICapabilityChecker checker, IPermalinkRouter router, ITranslator translator, CancellationToken cancellationToken)
    {
        if (taxonomies.Find(taxonomy) is not { } definition)
        {
            return Problems.NotFound(translator, translator["分类法 {0} 没有注册", taxonomy]);
        }

        if (await Manage(http, definition.Name, checker, cancellationToken) is { } denied)
        {
            return denied;
        }

        var existing = await terms.GetAsync(id, cancellationToken);
        if (existing is null || existing.Taxonomy != definition.Name)
        {
            return Problems.NotFound(translator, translator["术语 {0} 不存在", id]);
        }

        if (Etags.PreconditionFails(http, existing.Version))
        {
            return Problems.PreconditionFailed(translator);
        }

        var result = await terms.SaveAsync(Apply(existing.ToDraft(), body) with { Version = body.Version ?? existing.Version }, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(translator, result.Messages);
        }

        Etags.Write(http, result.Term!.Version);
        return Results.Ok(Mappers.ToResponse(result.Term, router));
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, string taxonomy, long id, ITaxonomyRegistry taxonomies, ITermStore terms, ICapabilityChecker checker, ITranslator translator, CancellationToken cancellationToken)
    {
        if (taxonomies.Find(taxonomy) is not { } definition)
        {
            return Problems.NotFound(translator, translator["分类法 {0} 没有注册", taxonomy]);
        }

        if (await Manage(http, definition.Name, checker, cancellationToken) is { } denied)
        {
            return denied;
        }

        var existing = await terms.GetAsync(id, cancellationToken);
        if (existing is null || existing.Taxonomy != definition.Name)
        {
            return Problems.NotFound(translator, translator["术语 {0} 不存在", id]);
        }

        await terms.DeleteAsync(id, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult?> Manage(HttpContext http, string taxonomy, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var required = Capabilities.Terms(taxonomy, Capabilities.Manage);
        return await checker.HasAsync(http.User, required, cancellationToken) ? null : CapabilityEndpointExtensions.Forbidden([required]);
    }

    private static TermDraft Apply(TermDraft draft, TermWriteRequest body) => draft with
    {
        Name = body.Name ?? draft.Name,
        Slug = body.Slug ?? draft.Slug,
        Description = body.Description ?? draft.Description,
        ParentId = body.ParentId ?? draft.ParentId,
        Fields = body.Fields is { } fields ? JsonFields.ToDictionary(fields) : draft.Fields,
    };
}
