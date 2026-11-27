using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Localization;
using Microsoft.OpenApi;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;

namespace NetPress.Api.OpenApi;

/// <summary>把当前 Shell 的内容类型、字段定义、分类法反映到 OpenAPI 文档：每个内容类型一个 <c>Content_{type}</c> 模式，字段按类型映射，客户端可按站点生成强类型 SDK。</summary>
public sealed class ContentSchemaTransformer : IOpenApiDocumentTransformer
{
    private readonly IStringLocalizerFactory _factory;
    private readonly IContentTypeRegistry _types;
    private readonly ITaxonomyRegistry _taxonomies;

    /// <summary>创建转换器。</summary>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="factory">当前请求翻译器。</param>
    public ContentSchemaTransformer(IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IStringLocalizerFactory factory)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(taxonomies);
        _factory = factory;
        _types = types;
        _taxonomies = taxonomies;
    }

    /// <inheritdoc />
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Info ??= new OpenApiInfo();
        document.Info.Title = "NetPress API";
        document.Info.Version = "v1";
        document.Info.Description = "核心资源的 REST 接口：内容（类型注册即出现）、术语、媒体、用户、评论、菜单、设置、区块、搜索、管理。错误用 RFC 9457 Problem Details；列表带 X-Total-Count / X-Total-Pages / Link 头；单条资源带 ETag，修改用 If-Match；cookie 登录的写请求要带防伪头，脚本用个人访问令牌（Authorization: Bearer np_…）。";  // i18n: ignore
        var core = _factory.Create(NetPress.Localization.TextDomains.Core, string.Empty);
        foreach (var path in document.Paths.Values)
        {
            if (path.Operations is null)
            {
                continue;
            }

            foreach (var operation in path.Operations.Values)
            {
                if (operation.Summary is { } summary)
                {
                    operation.Summary = core[summary].Value;
                }

                if (operation.Description is { } description)
                {
                    operation.Description = core[description].Value;
                }
            }
        }

        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);

        foreach (var type in _types.All)
        {
            document.Components.Schemas[$"Content_{type.Name}"] = ContentSchema(type);
        }

        foreach (var taxonomy in _taxonomies.All)
        {
            document.Components.Schemas[$"Term_{taxonomy.Name}"] = TermSchema(taxonomy);
        }

        return Task.CompletedTask;
    }

    private OpenApiSchema ContentSchema(ContentTypeDefinition type)
    {
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = $"{ApiText.Translate(_factory.Create(type.PluginId, string.Empty), type.Label)}（内容类型 {type.Name}，由 {type.PluginId} 注册）",  // i18n: ignore
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                ["id"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64", ReadOnly = true },
                ["uid"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid", ReadOnly = true },
                ["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [type.Name] },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [.. ContentStatus.All] },
                ["slug"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["excerpt"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null },
                ["body"] = new OpenApiSchema { Type = JsonSchemaType.Object, Description = "区块树（v、blocks）" },  // i18n: ignore
                ["fields"] = FieldsSchema(type.Fields, _factory.Create(type.PluginId, string.Empty)),
                ["terms"] = TermsSchema(type),
                ["featuredMediaId"] = new OpenApiSchema { Type = JsonSchemaType.Integer | JsonSchemaType.Null, Format = "int64" },
                ["featuredImageUrl"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, Format = "uri", MaxLength = FeaturedImageLimits.MaxUrlLength },
                ["featuredImageAlt"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, MaxLength = FeaturedImageLimits.MaxAltLength },
                ["authorId"] = new OpenApiSchema { Type = JsonSchemaType.Integer | JsonSchemaType.Null, Format = "int64" },
                ["parentId"] = new OpenApiSchema { Type = JsonSchemaType.Integer | JsonSchemaType.Null, Format = "int64" },
                ["sortOrder"] = new OpenApiSchema { Type = JsonSchemaType.Integer },
                ["template"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null },
                ["locale"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["publishedAt"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, Format = "date-time" },
                ["createdAt"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time", ReadOnly = true },
                ["updatedAt"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time", ReadOnly = true },
                ["version"] = new OpenApiSchema { Type = JsonSchemaType.Integer },
                ["url"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, ReadOnly = true },
            },
            Required = new HashSet<string>(StringComparer.Ordinal) { "id", "type", "status", "slug", "title" },
        };
        return schema;
    }

    private OpenApiSchema TermSchema(TaxonomyDefinition taxonomy) => new()
    {
        Type = JsonSchemaType.Object,
        Description = $"{ApiText.Translate(_factory.Create(taxonomy.PluginId, string.Empty), taxonomy.Label)}（分类法 {taxonomy.Name}{(taxonomy.Hierarchical ? "，分层" : "")}）",  // i18n: ignore
        Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
        {
            ["id"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64", ReadOnly = true },
            ["taxonomy"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [taxonomy.Name] },
            ["name"] = new OpenApiSchema { Type = JsonSchemaType.String },
            ["slug"] = new OpenApiSchema { Type = JsonSchemaType.String },
            ["description"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null },
            ["parentId"] = new OpenApiSchema { Type = JsonSchemaType.Integer | JsonSchemaType.Null, Format = "int64" },
            ["fields"] = FieldsSchema(taxonomy.Fields, _factory.Create(taxonomy.PluginId, string.Empty)),
            ["count"] = new OpenApiSchema { Type = JsonSchemaType.Integer, ReadOnly = true },
            ["version"] = new OpenApiSchema { Type = JsonSchemaType.Integer },
        },
    };

    private OpenApiSchema TermsSchema(ContentTypeDefinition type)
    {
        var properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        foreach (var taxonomy in _taxonomies.All.Where(t => t.ContentTypes.Contains(type.Name, StringComparer.Ordinal) || type.Taxonomies.Contains(t.Name, StringComparer.Ordinal)))
        {
            properties[taxonomy.Name] = new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" }, Description = $"{ApiText.Translate(_factory.Create(taxonomy.PluginId, string.Empty), taxonomy.Label)}的术语 ID" };  // i18n: ignore
        }

        return new OpenApiSchema { Type = JsonSchemaType.Object, Properties = properties, Description = "分类法 → 术语 ID 数组" };  // i18n: ignore
    }

    private static OpenApiSchema FieldsSchema(IReadOnlyList<FieldDefinition> fields, IStringLocalizer translator)
    {
        var properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        var required = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var schema = FieldSchema(field);
            schema.Title = ApiText.Translate(translator, field.Label);
            schema.Description = string.IsNullOrEmpty(field.Description) ? schema.Title : ApiText.Translate(translator, field.Description);  // i18n: ignore
            properties[field.Name] = schema;
            if (field.Required)
            {
                required.Add(field.Name);
            }
        }

        return new OpenApiSchema { Type = JsonSchemaType.Object, Properties = properties, Required = required, Description = "字段值（按内容类型的字段定义）" };  // i18n: ignore
    }

    private static OpenApiSchema FieldSchema(FieldDefinition field)
    {
        var multiple = field.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("multiple", out var m) && m.ValueKind == JsonValueKind.True;
        OpenApiSchema single = field.Type switch
        {
            FieldTypes.Integer => new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" },
            FieldTypes.Decimal => new OpenApiSchema { Type = JsonSchemaType.Number },
            FieldTypes.Boolean => new OpenApiSchema { Type = JsonSchemaType.Boolean },
            FieldTypes.DateTime => new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" },
            FieldTypes.Date => new OpenApiSchema { Type = JsonSchemaType.String, Format = "date" },
            FieldTypes.Email => new OpenApiSchema { Type = JsonSchemaType.String, Format = "email" },
            FieldTypes.Url => new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" },
            FieldTypes.Media or FieldTypes.Relation => new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" },
            FieldTypes.Select => new OpenApiSchema { Type = JsonSchemaType.String, Enum = Options(field) },
            _ => new OpenApiSchema { Type = JsonSchemaType.String },
        };
        return multiple ? new OpenApiSchema { Type = JsonSchemaType.Array, Items = single } : single;
    }

    private static List<JsonNode> Options(FieldDefinition field)
    {
        var options = new List<JsonNode>();
        if (field.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("options", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in array.EnumerateArray())
            {
                if (option.ValueKind == JsonValueKind.String && option.GetString() is { } value)
                {
                    options.Add(JsonValue.Create(value));
                }
                else if (option.ValueKind == JsonValueKind.Object && option.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } nested)
                {
                    options.Add(JsonValue.Create(nested));
                }
            }
        }

        return options;
    }
}
