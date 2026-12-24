using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Abilities;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Api.Abilities;

/// <summary>核心自动化操作、只读资源与提示词，沿用内容存储、分类法、授权和保存钩子。</summary>
internal static class CoreAbilities
{
    private static readonly JsonSerializerOptions ReadableJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        TypeInfoResolver = CoreAbilityJsonContext.Default,
    };

    private static readonly JsonElement PostOutput = Schema("""
        {"type":"object","properties":{
          "id":{"type":"integer"},"type":{"type":"string"},"title":{"type":"string"},"status":{"type":"string"},
          "slug":{"type":"string"},"excerpt":{"type":["string","null"]},
          "version":{"type":"integer"},"authorId":{"type":["integer","null"]},"body":{"type":"object"}
        },"required":["id","type","title","status","slug","excerpt","version","authorId","body"],"additionalProperties":false}
        """);

    internal static void Register(IAbilityRegistry registry)
    {
        RegisterTools(registry);
        RegisterResources(registry);
        RegisterPrompts(registry);
    }

    private static void RegisterTools(IAbilityRegistry registry)
    {
        registry.Add(new AbilityDefinition
        {
            Name = "core.site.get",
            Title = I18n.Mark("CoreAbilities.GetSiteInformation"),
            Description = I18n.Mark("CoreAbilities.ReadTheSiteNameDescriptionURLLanguageAndTimeZone"),
            Category = "site",
            RequiredCapabilities = [Capabilities.SiteSettings],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""{"type":"object","additionalProperties":false}"""),
            OutputSchema = Schema("""
                {"type":"object","properties":{
                  "name":{"type":"string"},"description":{"type":["string","null"]},
                  "url":{"type":"string"},"locale":{"type":"string"},"timeZone":{"type":"string"}
                },"required":["name","description","url","locale","timeZone"],"additionalProperties":false}
                """),
            Execute = static context => ValueTask.FromResult(ReadSiteInfoJson(context.Services)),
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.user.me",
            Title = I18n.Mark("CoreAbilities.GetCurrentUser"),
            Description = I18n.Mark("CoreAbilities.ReadCurrentAuthenticatedUserProfileRolesAndEffectiveCapabilities"),
            Category = "user",
            RequiredCapabilities = [],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""{"type":"object","additionalProperties":false}"""),
            OutputSchema = Schema("""
                {"type":"object","properties":{
                  "id":{"type":["integer","null"]},"userName":{"type":"string"},"displayName":{"type":"string"},
                  "roles":{"type":"array","items":{"type":"string"}},
                  "capabilities":{"type":"array","items":{"type":"string"}}
                },"required":["id","userName","displayName","roles","capabilities"],"additionalProperties":false}
                """),
            Execute = ReadCurrentUserAsync,
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.content.types",
            Title = I18n.Mark("CoreAbilities.ListContentTypes"),
            Description = I18n.Mark("CoreAbilities.ListRegisteredContentTypesAndTaxonomiesOnThisSite"),
            Category = "content",
            RequiredCapabilities = [],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""{"type":"object","additionalProperties":false}"""),
            OutputSchema = Schema("""
                {"type":"object","properties":{
                  "contentTypes":{"type":"array","items":{"type":"object","properties":{
                    "name":{"type":"string"},"label":{"type":"string"},"isPublic":{"type":"boolean"},
                    "taxonomies":{"type":"array","items":{"type":"string"}}
                  },"required":["name","label","isPublic","taxonomies"],"additionalProperties":false}},
                  "taxonomies":{"type":"array","items":{"type":"object","properties":{
                    "name":{"type":"string"},"label":{"type":"string"},"hierarchical":{"type":"boolean"},
                    "isPublic":{"type":"boolean"},"contentTypes":{"type":"array","items":{"type":"string"}}
                  },"required":["name","label","hierarchical","isPublic","contentTypes"],"additionalProperties":false}}
                },"required":["contentTypes","taxonomies"],"additionalProperties":false}
                """),
            Execute = static context => ValueTask.FromResult(ReadContentTypesJson(context.Services)),
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.content.list",
            Title = I18n.Mark("CoreAbilities.ListContent"),
            Description = I18n.Mark("CoreAbilities.QueryContentItemsVisibleOrEditableByTheCurrentUser"),
            Category = "content",
            RequiredCapabilities = [],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""
                {"type":"object","properties":{
                  "type":{"type":"string","minLength":1},
                  "search":{"type":"string"},
                  "status":{"type":"string","minLength":1},
                  "authorId":{"type":"integer","minimum":1,"maximum":9223372036854775807},
                  "taxonomy":{"type":"string","minLength":1},
                  "termSlug":{"type":"string","minLength":1},
                  "termId":{"type":"integer","minimum":1,"maximum":9223372036854775807},
                  "page":{"type":"integer","minimum":1,"maximum":10000},
                  "pageSize":{"type":"integer","minimum":1,"maximum":50}
                },"additionalProperties":false}
                """),
            OutputSchema = Schema("""
                {"type":"object","properties":{
                  "items":{"type":"array","items":{"type":"object","properties":{
                    "id":{"type":"integer"},"type":{"type":"string"},"title":{"type":"string"},"slug":{"type":"string"},
                    "status":{"type":"string"},"excerpt":{"type":["string","null"]},"version":{"type":"integer"},
                    "authorId":{"type":["integer","null"]},"protected":{"type":"boolean"},
                    "updatedAt":{"type":"string"},"publishedAt":{"type":["string","null"]}
                  },"required":["id","type","title","slug","status","excerpt","version","authorId","protected","updatedAt","publishedAt"],"additionalProperties":false}},
                  "page":{"type":"integer"},"pageSize":{"type":"integer"},"total":{"type":"integer"},"totalPages":{"type":"integer"}
                },"required":["items","page","pageSize","total","totalPages"],"additionalProperties":false}
                """),
            Execute = ListContentAsync,
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.content.get",
            Title = I18n.Mark("CoreAbilities.ReadContent"),
            Description = I18n.Mark("CoreAbilities.ReadAContentItemByTypeAndIdSubjectToAuthorization"),
            Category = "content",
            RequiredCapabilities = [],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""
                {"type":"object","properties":{
                  "type":{"type":"string","minLength":1},
                  "id":{"type":"integer","minimum":1,"maximum":9223372036854775807}
                },"required":["id"],"additionalProperties":false}
                """),
            OutputSchema = PostOutput,
            Execute = static async context =>
            {
                var type = Text(context.Input, "type") ?? "post";
                var id = ReadInt64(context.Input, "id");
                return Write(await ReadAuthorizedContentAsync(context.User, context.Services, type, id, requireEdit: false, context.CancellationToken));
            },
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.taxonomy.terms",
            Title = I18n.Mark("CoreAbilities.ListTaxonomyTerms"),
            Description = I18n.Mark("CoreAbilities.ListTermsInARegisteredTaxonomyWithOptionalSearchAndPagination"),
            Category = "taxonomy",
            RequiredCapabilities = [],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""
                {"type":"object","properties":{
                  "taxonomy":{"type":"string","minLength":1},
                  "search":{"type":"string"},
                  "hideEmpty":{"type":"boolean"},
                  "page":{"type":"integer","minimum":1,"maximum":10000},
                  "pageSize":{"type":"integer","minimum":1,"maximum":100}
                },"required":["taxonomy"],"additionalProperties":false}
                """),
            OutputSchema = Schema("""
                {"type":"object","properties":{
                  "taxonomy":{"type":"string"},
                  "items":{"type":"array","items":{"type":"object","properties":{
                    "id":{"type":"integer"},"name":{"type":"string"},"slug":{"type":"string"},
                    "description":{"type":["string","null"]},"parentId":{"type":["integer","null"]},"count":{"type":"integer"}
                  },"required":["id","name","slug","description","parentId","count"],"additionalProperties":false}},
                  "page":{"type":"integer"},"pageSize":{"type":"integer"},"total":{"type":"integer"},"totalPages":{"type":"integer"}
                },"required":["taxonomy","items","page","pageSize","total","totalPages"],"additionalProperties":false}
                """),
            Execute = ListTaxonomyTermsAsync,
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.post.create-draft",
            Title = I18n.Mark("CoreAbilities.CreateAPostDraft"),
            Description = I18n.Mark("CoreAbilities.CreateAPostDraftWithATitlePlainTextBody"),
            Category = "content",
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Create)],
            ReadOnly = false,
            Destructive = false,
            Idempotent = false,
            OpenWorld = false,
            InputSchema = Schema("""
                {"type":"object","properties":{
                  "title":{"type":"string","minLength":1},"text":{"type":"string"},"excerpt":{"type":"string"}
                },"required":["title"],"additionalProperties":false}
                """),
            OutputSchema = PostOutput,
            Execute = CreateDraftAsync,
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.post.get",
            Title = I18n.Mark("CoreAbilities.ReadAPost"),
            Description = I18n.Mark("CoreAbilities.ReadAPostYouHavePermissionToEditReturningIts"),
            Category = "content",
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Edit)],
            ReadOnly = true,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""
                {"type":"object","properties":{"id":{"type":"integer","minimum":1,"maximum":9223372036854775807}},
                 "required":["id"],"additionalProperties":false}
                """),
            OutputSchema = PostOutput,
            Execute = static async context => Write(await ReadEditablePostAsync(context)),
        });

        registry.Add(new AbilityDefinition
        {
            Name = "core.post.update-draft",
            Title = I18n.Mark("CoreAbilities.UpdateAPostDraft"),
            Description = I18n.Mark("CoreAbilities.UpdateADraftSTitlePlainTextBodyOrExcerpt"),
            Category = "content",
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Edit)],
            ReadOnly = false,
            Destructive = true,
            Idempotent = true,
            OpenWorld = false,
            InputSchema = Schema("""
                {"type":"object","properties":{
                  "id":{"type":"integer","minimum":1,"maximum":9223372036854775807},
                  "version":{"type":"integer","minimum":0,"maximum":2147483647},
                  "title":{"type":"string","minLength":1},"text":{"type":"string"},"excerpt":{"type":"string"}
                },"required":["id","version"],"additionalProperties":false}
                """),
            OutputSchema = PostOutput,
            Execute = UpdateDraftAsync,
        });
    }

    private static void RegisterResources(IAbilityRegistry registry)
    {
        registry.AddResource(new AbilityResourceDefinition
        {
            Uri = "netpress://site/info",
            Name = "core.site.info",
            Title = I18n.Mark("CoreAbilities.SiteInfoResourceTitle"),
            Description = I18n.Mark("CoreAbilities.ReadTheSiteNameDescriptionURLLanguageAndTimeZone"),
            MimeType = "application/json",
            Category = "site",
            RequiredCapabilities = [Capabilities.SiteSettings],
            Read = static context => ValueTask.FromResult(new AbilityResourceContent
            {
                Uri = context.Uri,
                MimeType = "application/json",
                Text = JsonSerializer.Serialize(ReadSiteInfoJson(context.Services), ReadableJsonOptions),
            }),
        });

        registry.AddResource(new AbilityResourceDefinition
        {
            Uri = "netpress://site/content-types",
            Name = "core.site.content-types",
            Title = I18n.Mark("CoreAbilities.ContentTypesResourceTitle"),
            Description = I18n.Mark("CoreAbilities.ListRegisteredContentTypesAndTaxonomiesOnThisSite"),
            MimeType = "application/json",
            Category = "content",
            RequiredCapabilities = [],
            Read = static context => ValueTask.FromResult(new AbilityResourceContent
            {
                Uri = context.Uri,
                MimeType = "application/json",
                Text = JsonSerializer.Serialize(ReadContentTypesJson(context.Services), ReadableJsonOptions),
            }),
        });

        registry.AddResourceTemplate(new AbilityResourceTemplateDefinition
        {
            UriTemplate = "netpress://content/{type}/{id}",
            Name = "core.content.item",
            Title = I18n.Mark("CoreAbilities.ContentItemResourceTitle"),
            Description = I18n.Mark("CoreAbilities.ReadAContentItemByTypeAndIdSubjectToAuthorization"),
            MimeType = "application/json",
            Category = "content",
            RequiredCapabilities = [],
            Read = static async context =>
            {
                var translator = context.Services.GetRequiredService<IStringLocalizer>();
                var type = context.Parameters["type"];
                if (!long.TryParse(context.Parameters["id"], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 1)
                {
                    throw new AbilityException("resource_not_found", translator["Ability.ResourceNotFound"]);
                }

                var content = await ReadAuthorizedContentAsync(context.User, context.Services, type, id, requireEdit: false, context.CancellationToken);
                return new AbilityResourceContent
                {
                    Uri = context.Uri,
                    MimeType = "application/json",
                    Text = JsonSerializer.Serialize(Write(content), ReadableJsonOptions),
                };
            },
        });

        registry.AddResourceTemplate(new AbilityResourceTemplateDefinition
        {
            UriTemplate = "netpress://taxonomy/{taxonomy}/terms",
            Name = "core.taxonomy.terms-resource",
            Title = I18n.Mark("CoreAbilities.TaxonomyTermsResourceTitle"),
            Description = I18n.Mark("CoreAbilities.ListTermsInARegisteredTaxonomyWithOptionalSearchAndPagination"),
            MimeType = "application/json",
            Category = "taxonomy",
            RequiredCapabilities = [],
            Read = static async context =>
            {
                var taxonomy = context.Parameters["taxonomy"];
                var json = await ReadTaxonomyTermsJsonAsync(context.Services, taxonomy, search: null, hideEmpty: false, page: 1, pageSize: 100, context.CancellationToken);
                return new AbilityResourceContent
                {
                    Uri = context.Uri,
                    MimeType = "application/json",
                    Text = JsonSerializer.Serialize(json, ReadableJsonOptions),
                };
            },
        });
    }

    private static void RegisterPrompts(IAbilityRegistry registry)
    {
        registry.AddPrompt(new AbilityPromptDefinition
        {
            Name = "core.post.draft-review",
            Title = I18n.Mark("CoreAbilities.ReviewPostDraftPromptTitle"),
            Description = I18n.Mark("CoreAbilities.ReviewPostDraftPromptDescription"),
            Category = "content",
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Edit)],
            Arguments =
            [
                new AbilityPromptArgument
                {
                    Name = "id",
                    Title = I18n.Mark("CoreAbilities.PostIdArgumentTitle"),
                    Description = I18n.Mark("CoreAbilities.PostIdArgumentDescription"),
                    Required = true,
                },
                new AbilityPromptArgument
                {
                    Name = "focus",
                    Title = I18n.Mark("CoreAbilities.ReviewFocusArgumentTitle"),
                    Description = I18n.Mark("CoreAbilities.ReviewFocusArgumentDescription"),
                    Required = false,
                },
            ],
            Render = RenderDraftReviewPromptAsync,
        });
    }

    private static JsonElement ReadSiteInfoJson(IServiceProvider services)
    {
        var site = services.GetRequiredService<ISiteInfo>().Current;
        var result = new CoreSiteResult(site.Name, site.Description, site.Url, site.Locale, site.TimeZone);
        return JsonSerializer.SerializeToElement(result, CoreAbilityJsonContext.Default.CoreSiteResult);
    }

    private static async ValueTask<JsonElement> ReadCurrentUserAsync(AbilityExecutionContext context)
    {
        var current = context.Services.GetRequiredService<ICurrentUser>();
        var checker = context.Services.GetRequiredService<ICapabilityChecker>();
        var account = await current.GetUserAsync(context.CancellationToken);
        var capabilities = await checker.CapabilitiesAsync(context.User, context.CancellationToken);
        var roles = context.User.FindAll(System.Security.Claims.ClaimTypes.Role)
            .Select(static c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var userName = account?.UserName ?? context.User.Identity?.Name ?? "";
        var displayName = string.IsNullOrWhiteSpace(account?.DisplayName) ? userName : account.DisplayName;
        var result = new CoreCurrentUserResult(
            current.Id,
            userName,
            displayName,
            roles,
            [.. capabilities.Order(StringComparer.Ordinal)]);
        return JsonSerializer.SerializeToElement(result, CoreAbilityJsonContext.Default.CoreCurrentUserResult);
    }

    private static JsonElement ReadContentTypesJson(IServiceProvider services)
    {
        var types = services.GetRequiredService<IContentTypeRegistry>();
        var taxonomies = services.GetRequiredService<ITaxonomyRegistry>();
        var localizers = services.GetRequiredService<IStringLocalizerFactory>();

        var contentTypes = types.All.Select(type =>
        {
            var localizer = localizers.Create(type.PluginId, string.Empty);
            var attached = taxonomies.All
                .Where(tax => tax.AppliesTo(type))
                .Select(static tax => tax.Name)
                .Order(StringComparer.Ordinal)
                .ToArray();
            return new CoreContentTypeSummary(type.Name, ApiText.Translate(localizer, type.Label), type.IsPublic, attached);
        }).ToArray();

        var taxonomyItems = taxonomies.All.Select(tax =>
        {
            var localizer = localizers.Create(tax.PluginId, string.Empty);
            var boundTypes = tax.ContentTypes
                .Union(types.All.Where(tax.AppliesTo).Select(static t => t.Name), StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            return new CoreTaxonomySummary(tax.Name, ApiText.Translate(localizer, tax.Label), tax.Hierarchical, tax.IsPublic, boundTypes);
        }).ToArray();

        return JsonSerializer.SerializeToElement(
            new CoreContentTypesResult(contentTypes, taxonomyItems),
            CoreAbilityJsonContext.Default.CoreContentTypesResult);
    }

    private static async ValueTask<JsonElement> ListContentAsync(AbilityExecutionContext context)
    {
        var translator = context.Services.GetRequiredService<IStringLocalizer>();
        var types = context.Services.GetRequiredService<IContentTypeRegistry>();
        var statuses = context.Services.GetRequiredService<IContentStatusRegistry>();
        var taxonomies = context.Services.GetRequiredService<ITaxonomyRegistry>();
        var checker = context.Services.GetRequiredService<ICapabilityChecker>();
        var contents = context.Services.GetRequiredService<IContentStore>();

        var typeName = Text(context.Input, "type") ?? "post";
        if (types.Find(typeName) is not { } definition)
        {
            throw new AbilityException("not_found", translator["BlockPreviewContext.ContentTypeIsNotRegistered", typeName]);
        }

        if (definition.Name is NavigationOverlayTemplate.Type or TemplatePartContent.Type
            && !await checker.HasAsync(context.User, Capabilities.SiteThemes, context.CancellationToken))
        {
            throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
        }

        var status = Text(context.Input, "status");
        if (status is not null && statuses.Find(status) is null)
        {
            throw new AbilityException("invalid_input", translator[I18n.Mark("CoreAbilities.ContentStatusIsNotRegistered"), status]);
        }

        var requestedStatuses = status is null ? Array.Empty<string>() : new[] { status };
        var restricted = (!definition.IsPublic && definition.Name != NavigationContent.Type)
            || requestedStatuses.Length == 0
            || requestedStatuses.Any(s => statuses.Find(s)?.IsPublic != true);

        var authorId = OptionalInt64(context.Input, "authorId");
        long? privateAuthorId = null;

        if (definition.Name == NavigationContent.Type && restricted)
        {
            if (!await checker.HasAsync(context.User, Capabilities.SiteThemes, context.CancellationToken))
            {
                throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
            }
        }
        else if (restricted)
        {
            var capabilityType = definition.CapabilityType ?? definition.Name;
            if (!await checker.HasAsync(context.User, Capabilities.Content(capabilityType, Capabilities.EditOthers), context.CancellationToken))
            {
                if (!await checker.HasAsync(context.User, Capabilities.Content(capabilityType, Capabilities.Edit), context.CancellationToken)
                    || context.User.GetUserId() is not { } self)
                {
                    throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
                }

                authorId = self;
            }
            else if (!await checker.HasAsync(context.User, Capabilities.Content(capabilityType, Capabilities.ReadPrivate), context.CancellationToken))
            {
                privateAuthorId = context.User.GetUserId() ?? -1;
            }
        }

        var page = OptionalInt32(context.Input, "page") ?? 1;
        var pageSize = OptionalInt32(context.Input, "pageSize") ?? 20;
        var query = new ContentQuery
        {
            Types = [definition.Name],
            Statuses = requestedStatuses,
            Search = Text(context.Input, "search"),
            AuthorId = authorId,
            PrivateAuthorId = privateAuthorId,
            Page = page,
            PageSize = pageSize,
            NoCache = restricted,
        };

        var taxonomy = Text(context.Input, "taxonomy");
        var termSlug = Text(context.Input, "termSlug");
        var termId = OptionalInt64(context.Input, "termId");
        if (taxonomy is not null)
        {
            if (taxonomies.Find(taxonomy) is null)
            {
                throw new AbilityException("not_found", translator["Term.TaxonomyIsNotRegistered", taxonomy]);
            }

            if (termSlug is null && termId is null)
            {
                throw new AbilityException("invalid_input", translator[I18n.Mark("CoreAbilities.TermFilterRequiresSlugOrId")]);
            }

            query = query with
            {
                TermFilters =
                [
                    new TermFilter(
                        taxonomy,
                        termSlug is null ? [] : [termSlug],
                        termId is { } tid ? [tid] : []),
                ],
            };
        }
        else if (termSlug is not null || termId is not null)
        {
            throw new AbilityException("invalid_input", translator[I18n.Mark("CoreAbilities.TermFilterRequiresTaxonomy")]);
        }

        var result = await contents.QueryAsync(query, context.CancellationToken);
        var authorizer = context.Services.GetRequiredService<IContentAuthorizer>();
        var items = new CoreContentSummary[result.Items.Count];
        for (var i = 0; i < result.Items.Count; i++)
        {
            var item = result.Items[i];
            var hideExcerpt = item.IsProtected
                && !await authorizer.CanAsync(context.User, ContentOperation.Edit, item, context.CancellationToken);
            items[i] = new CoreContentSummary(
                item.Id,
                item.Type,
                item.Title,
                item.Slug,
                item.Status,
                hideExcerpt ? null : item.Excerpt,
                item.Version,
                item.AuthorId,
                item.IsProtected,
                item.UpdatedAt.ToString("O", CultureInfo.InvariantCulture),
                item.PublishedAt?.ToString("O", CultureInfo.InvariantCulture));
        }

        return JsonSerializer.SerializeToElement(
            new CoreContentListResult(items, result.Page, result.PageSize, result.Total, result.TotalPages),
            CoreAbilityJsonContext.Default.CoreContentListResult);
    }

    private static async ValueTask<JsonElement> ListTaxonomyTermsAsync(AbilityExecutionContext context)
    {
        var taxonomy = context.Input.GetProperty("taxonomy").GetString()!;
        var search = Text(context.Input, "search");
        var hideEmpty = context.Input.TryGetProperty("hideEmpty", out var he) && he.ValueKind == JsonValueKind.True;
        var page = OptionalInt32(context.Input, "page") ?? 1;
        var pageSize = OptionalInt32(context.Input, "pageSize") ?? 50;
        return await ReadTaxonomyTermsJsonAsync(context.Services, taxonomy, search, hideEmpty, page, pageSize, context.CancellationToken);
    }

    private static async ValueTask<JsonElement> ReadTaxonomyTermsJsonAsync(
        IServiceProvider services,
        string taxonomy,
        string? search,
        bool hideEmpty,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var translator = services.GetRequiredService<IStringLocalizer>();
        var taxonomies = services.GetRequiredService<ITaxonomyRegistry>();
        if (taxonomies.Find(taxonomy) is not { } definition)
        {
            throw new AbilityException("not_found", translator["Term.TaxonomyIsNotRegistered", taxonomy]);
        }

        var terms = services.GetRequiredService<ITermStore>();
        var result = await terms.QueryAsync(new TermQuery
        {
            Taxonomy = definition.Name,
            Search = search,
            HideEmpty = hideEmpty,
            Page = page,
            PageSize = pageSize,
        }, cancellationToken);

        var items = result.Items.Select(static term => new CoreTermSummary(
            term.Id,
            term.Name,
            term.Slug,
            term.Description,
            term.ParentId,
            term.Count)).ToArray();

        return JsonSerializer.SerializeToElement(
            new CoreTermListResult(definition.Name, items, result.Page, result.PageSize, result.Total, result.TotalPages),
            CoreAbilityJsonContext.Default.CoreTermListResult);
    }

    private static async ValueTask<AbilityPromptResult> RenderDraftReviewPromptAsync(AbilityPromptContext context)
    {
        var translator = context.Services.GetRequiredService<IStringLocalizer>();
        if (!context.Arguments.TryGetValue("id", out var rawId)
            || !long.TryParse(rawId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || id < 1)
        {
            throw new AbilityException("invalid_input", translator[I18n.Mark("CoreAbilities.InvalidPostIdArgument")]);
        }

        var post = await ReadAuthorizedContentAsync(context.User, context.Services, "post", id, requireEdit: true, context.CancellationToken);
        if (post.Status != ContentStatus.Draft)
        {
            throw new AbilityException("invalid_input", translator[I18n.Mark("CoreAbilities.ReviewPostDraftOnlySupportsDrafts")]);
        }

        var focus = context.Arguments.TryGetValue("focus", out var rawFocus) && !string.IsNullOrWhiteSpace(rawFocus)
            ? rawFocus.Trim()
            : translator[I18n.Mark("CoreAbilities.DefaultReviewFocus")].Value;
        var postJson = JsonSerializer.Serialize(Write(post), ReadableJsonOptions);
        var promptText = translator[I18n.Mark("CoreAbilities.ReviewPostDraftPromptBody"), post.Title, post.Status, post.Version, focus, postJson].Value;

        return new AbilityPromptResult(
            translator[I18n.Mark("CoreAbilities.ReviewPostDraftPromptResultDescription"), post.Title].Value,
            [new AbilityPromptMessage(AbilityPromptRole.User, promptText)]);
    }

    private static async ValueTask<JsonElement> CreateDraftAsync(AbilityExecutionContext context)
    {
        var translator = context.Services.GetRequiredService<IStringLocalizer>();
        var authorizer = context.Services.GetRequiredService<IContentAuthorizer>();
        if (!await authorizer.CanCreateAsync(context.User, "post", context.CancellationToken))
        {
            throw new AbilityException("forbidden", translator["CoreAbilities.YouDoNotHavePermissionToCreatePosts"]);
        }

        var draft = new ContentDraft("post")
        {
            Title = context.Input.GetProperty("title").GetString()!,
            Body = BlockTree.FromText(Text(context.Input, "text") ?? ""),
            Excerpt = Text(context.Input, "excerpt"),
            AuthorId = context.User.GetUserId(),
        };
        return await SaveAsync(context, draft);
    }

    private static async ValueTask<JsonElement> UpdateDraftAsync(AbilityExecutionContext context)
    {
        var translator = context.Services.GetRequiredService<IStringLocalizer>();
        var content = await ReadEditablePostAsync(context);
        if (content.Status != ContentStatus.Draft)
        {
            throw new AbilityException("invalid_input", translator["CoreAbilities.ThisOperationCanOnlyModifyDrafts"]);
        }

        var text = Text(context.Input, "text");
        var draft = content.ToDraft() with
        {
            Version = decimal.ToInt32(context.Input.GetProperty("version").GetDecimal()),
            Title = Text(context.Input, "title") ?? content.Title,
            Body = text is not null ? BlockTree.FromText(text) : content.Body,
            // 未传 text 时使用 KeepExisting 保留原富区块正文与样式，避免触发二次清洗；显式传 text 时保留旧修订后替换。
            BodyUpdate = text is not null ? ContentBodyUpdate.ReplaceWithRevision : ContentBodyUpdate.KeepExisting,
            Excerpt = Text(context.Input, "excerpt") ?? content.Excerpt,
        };
        return await SaveAsync(context, draft);
    }

    private static Task<Content> ReadEditablePostAsync(AbilityExecutionContext context) =>
        ReadAuthorizedContentAsync(context.User, context.Services, "post", ReadInt64(context.Input, "id"), requireEdit: true, context.CancellationToken);

    private static async Task<Content> ReadAuthorizedContentAsync(
        System.Security.Claims.ClaimsPrincipal user,
        IServiceProvider services,
        string type,
        long id,
        bool requireEdit,
        CancellationToken cancellationToken)
    {
        var translator = services.GetRequiredService<IStringLocalizer>();
        var types = services.GetRequiredService<IContentTypeRegistry>();
        if (types.Find(type) is not { } typeDefinition)
        {
            throw new AbilityException("not_found", translator["BlockPreviewContext.ContentTypeIsNotRegistered", type]);
        }

        if (typeDefinition.Name is NavigationOverlayTemplate.Type or TemplatePartContent.Type
            && !await services.GetRequiredService<ICapabilityChecker>().HasAsync(user, Capabilities.SiteThemes, cancellationToken))
        {
            throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
        }

        var content = await services.GetRequiredService<IContentStore>().GetAsync(id, cancellationToken);
        if (content is null || !string.Equals(content.Type, typeDefinition.Name, StringComparison.Ordinal))
        {
            throw new AbilityException("not_found", translator["CoreAbilities.PostNotFound"]);
        }

        var authorizer = services.GetRequiredService<IContentAuthorizer>();
        var isPublicPublished = typeDefinition.IsPublic && content.Status == ContentStatus.Published && !content.IsProtected;
        if (requireEdit || !isPublicPublished)
        {
            if (!await authorizer.CanAsync(user, ContentOperation.Edit, content, cancellationToken))
            {
                throw new AbilityException("forbidden", translator["CoreAbilities.YouDoNotHavePermissionToEditThisPost"]);
            }
        }
        else if (!await authorizer.CanAsync(user, ContentOperation.Read, content, cancellationToken))
        {
            throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
        }

        return content;
    }

    private static async ValueTask<JsonElement> SaveAsync(AbilityExecutionContext context, ContentDraft draft)
    {
        var result = await context.Services.GetRequiredService<IContentStore>().SaveAsync(draft, context.CancellationToken);
        if (result.Vetoed)
        {
            throw new AbilityException("rejected", string.Join("; ", result.Messages));
        }

        return Write(result.Content!);
    }

    private static JsonElement Write(Content content) => JsonSerializer.SerializeToElement(
        new CorePostResult(content.Id, content.Type, content.Title, content.Status, content.Slug, content.Excerpt,
            content.Version, content.AuthorId, JsonSerializer.SerializeToElement(content.Body, BlockTreeJsonContext.Default.BlockTree)),
        CoreAbilityJsonContext.Default.CorePostResult);

    private static string? Text(JsonElement input, string name) => input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // JSON Schema 的 integer 也接受 1.0、1e0 这类整数表示。
    private static long ReadInt64(JsonElement input, string name) => decimal.ToInt64(input.GetProperty(name).GetDecimal());

    private static long? OptionalInt64(JsonElement input, string name) =>
        input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? decimal.ToInt64(value.GetDecimal()) : null;

    private static int? OptionalInt32(JsonElement input, string name) =>
        input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? decimal.ToInt32(value.GetDecimal()) : null;

    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

internal sealed record CorePostResult(long Id, string Type, string Title, string Status, string Slug, string? Excerpt, int Version, long? AuthorId, JsonElement Body);

internal sealed record CoreSiteResult(string Name, string? Description, string Url, string Locale, string TimeZone);

internal sealed record CoreCurrentUserResult(long? Id, string UserName, string DisplayName, string[] Roles, string[] Capabilities);

internal sealed record CoreContentTypeSummary(string Name, string Label, bool IsPublic, string[] Taxonomies);

internal sealed record CoreTaxonomySummary(string Name, string Label, bool Hierarchical, bool IsPublic, string[] ContentTypes);

internal sealed record CoreContentTypesResult(CoreContentTypeSummary[] ContentTypes, CoreTaxonomySummary[] Taxonomies);

internal sealed record CoreContentSummary(long Id, string Type, string Title, string Slug, string Status, string? Excerpt, int Version, long? AuthorId, bool Protected, string UpdatedAt, string? PublishedAt);

internal sealed record CoreContentListResult(CoreContentSummary[] Items, int Page, int PageSize, int Total, int TotalPages);

internal sealed record CoreTermSummary(long Id, string Name, string Slug, string? Description, long? ParentId, int Count);

internal sealed record CoreTermListResult(string Taxonomy, CoreTermSummary[] Items, int Page, int PageSize, int Total, int TotalPages);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CorePostResult))]
[JsonSerializable(typeof(CoreSiteResult))]
[JsonSerializable(typeof(CoreCurrentUserResult))]
[JsonSerializable(typeof(CoreContentTypesResult))]
[JsonSerializable(typeof(CoreContentListResult))]
[JsonSerializable(typeof(CoreTermListResult))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class CoreAbilityJsonContext : JsonSerializerContext;
