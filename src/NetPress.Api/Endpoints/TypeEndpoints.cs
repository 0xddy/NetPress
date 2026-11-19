using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/types</c>、<c>/api/v1/taxonomies</c>：把内容类型、字段、分类法、状态与字段类型几张注册表读出来，
/// 后台的侧栏、列表页、编辑器表单与筛选器都按它生成。登录即可读（注册信息里没有站点数据，但也不公开）。
/// </summary>
public static class TypeEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var types = api.MapGroup("/types").WithTags("注册表 · 内容类型").RequireAuthorization();  // i18n: ignore
        types.MapGet("/", ListTypes).WithName("ListContentTypes").WithSummary("内容类型注册表：缺省只给在后台出现的类型，all=true 给全部；响应里另带全部内容状态与字段类型");  // i18n: ignore
        types.MapGet("/{type}", GetTypeDefinition).WithName("GetContentType").WithSummary("单个内容类型的注册信息");  // i18n: ignore

        var taxonomies = api.MapGroup("/taxonomies").WithTags("注册表 · 分类法").RequireAuthorization();  // i18n: ignore
        taxonomies.MapGet("/", ListTaxonomies).WithName("ListTaxonomies").WithSummary("分类法注册表：每项带挂接的内容类型（两边声明取并集）");  // i18n: ignore
    }

    private static IResult ListTypes(
        HttpContext http,
        IContentTypeRegistry types,
        ITaxonomyRegistry taxonomies,
        ICapabilityRegistry capabilities,
        IContentStatusRegistry statuses,
        IFieldTypeRegistry fieldTypes,
        IStringLocalizer translator, IStringLocalizerFactory factory)
    {
        var all = string.Equals(ContentEndpoints.Value(http.Request.Query["all"]), "true", StringComparison.OrdinalIgnoreCase);
        var items = types.All
            .Where(t => all || t.ShowInAdmin)
            .Select(t => ToResponse(t, taxonomies, capabilities, translator, factory))
            .ToArray();
        return Results.Ok(new ContentTypesResponse(items, [.. statuses.All.Select(status => ToResponse(status, factory.Create(status.PluginId, string.Empty)))], [.. fieldTypes.All.Select(static f => new FieldTypeDefinitionResponse(f.Name, f.IndexKind != FieldIndexKind.None))]));
    }

    private static IResult GetTypeDefinition(
        string type,
        IContentTypeRegistry types,
        ITaxonomyRegistry taxonomies,
        ICapabilityRegistry capabilities, IStringLocalizer translator, IStringLocalizerFactory factory) =>
        types.Find(type) is { } definition
            ? Results.Ok(ToResponse(definition, taxonomies, capabilities, translator, factory))
            : Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);

    private static IResult ListTaxonomies(IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IStringLocalizer translator, IStringLocalizerFactory factory) =>
        Results.Ok(taxonomies.All.Select(t => ToResponse(t, ContentTypesOf(t, types), factory.Create(t.PluginId, string.Empty), factory)).ToArray());

    /// <summary>挂接的内容类型：分类法自己声明的，并上声明了这个分类法的类型。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <returns>类型名。</returns>
    private static IReadOnlyList<string> ContentTypesOf(TaxonomyDefinition taxonomy, IContentTypeRegistry types) =>
        [.. taxonomy.ContentTypes.Union(types.All.Where(taxonomy.AppliesTo).Select(static t => t.Name), StringComparer.Ordinal)];

    private static ContentTypeDefinitionResponse ToResponse(ContentTypeDefinition type, ITaxonomyRegistry taxonomies, ICapabilityRegistry capabilities, IStringLocalizer translator, IStringLocalizerFactory factory) =>
        new(
            type.Name,
            ApiText.Translate(factory.Create(type.PluginId, string.Empty), type.Label),
            type.NewLabel is { } newLabel ? ApiText.Translate(factory.Create(type.PluginId, string.Empty), newLabel) : translator["ContentEdit.AddNew", ApiText.Translate(factory.Create(type.PluginId, string.Empty), type.Label)].Value,
            ApiText.Translate(factory.Create(type.PluginId, string.Empty), string.IsNullOrEmpty(type.ItemLabel) ? type.Label : type.ItemLabel),
            type.Icon,
            type.MenuOrder,
            Supports(type),
            type.IsPublic,
            type.Permalink,
            type.Archive,
            type.ShowOnFrontPage,
            type.EffectiveCapabilityType,
            capabilities.ForContentType(type.EffectiveCapabilityType),
            [.. taxonomies.ForContentType(type).Select(t => ToResponse(t, null, factory.Create(t.PluginId, string.Empty), factory))],
            Fields(type.Fields, factory.Create(type.PluginId, string.Empty)),
            type.PluginId);

    private static TaxonomyDefinitionResponse ToResponse(TaxonomyDefinition taxonomy, IReadOnlyList<string>? contentTypes, IStringLocalizer translator, IStringLocalizerFactory factory) =>
        new(
            taxonomy.Name,
            ApiText.Translate(translator, taxonomy.Label),
            taxonomy.Hierarchical,
            taxonomy.IsPublic,
            taxonomy.Archive,
            [Capabilities.Terms(taxonomy.Name, Capabilities.Manage), Capabilities.Terms(taxonomy.Name, Capabilities.Assign)],
            Fields(taxonomy.Fields, translator),
            contentTypes)
        {
            ItemLabel = ApiText.Translate(translator, taxonomy.ItemLabel.Length == 0 ? taxonomy.Label : taxonomy.ItemLabel),
            ShowTagCloud = taxonomy.ShowTagCloud ?? taxonomy.ShowInAdmin,
        };

    private static ContentStatusDefinitionResponse ToResponse(ContentStatusDefinition status, IStringLocalizer translator) =>
        new(status.Name, ApiText.Translate(translator, status.Label), status.IsPublic, status.RequiredCapability);

    private static IReadOnlyList<FieldDefinitionResponse> Fields(IReadOnlyList<FieldDefinition> fields, IStringLocalizer translator) =>
        [.. fields.Select(f => new FieldDefinitionResponse(f.Name, ApiText.Translate(translator, f.Label), f.Type, f.Required, f.Indexed, f.Default, f.Description is { } description ? ApiText.Translate(translator, description) : null, f.Settings))];

    /// <summary>把特性位展开成名字，顺序固定（后台按它决定编辑器要显示哪些面板）。</summary>
    /// <param name="type">类型定义。</param>
    /// <returns>特性名。</returns>
    private static List<string> Supports(ContentTypeDefinition type)
    {
        var names = new List<string>(9);
        Add(ContentFeature.Title, "title");
        Add(ContentFeature.Body, "body");
        Add(ContentFeature.Excerpt, "excerpt");
        Add(ContentFeature.FeaturedImage, "featuredImage");
        Add(ContentFeature.Revisions, "revisions");
        Add(ContentFeature.Comments, "comments");
        Add(ContentFeature.Hierarchy, "hierarchy");
        Add(ContentFeature.Ordering, "ordering");
        Add(ContentFeature.Author, "author");
        return names;

        void Add(ContentFeature feature, string name)
        {
            if (type.Has(feature))
            {
                names.Add(name);
            }
        }
    }
}
