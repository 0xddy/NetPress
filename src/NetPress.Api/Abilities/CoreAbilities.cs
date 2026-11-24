using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Abilities;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Api.Abilities;

/// <summary>核心自动化操作，沿用内容存储、授权和保存钩子。</summary>
internal static class CoreAbilities
{
    private static readonly JsonElement PostOutput = Schema("""
        {"type":"object","properties":{
          "id":{"type":"integer"},"title":{"type":"string"},"status":{"type":"string"},
          "slug":{"type":"string"},"excerpt":{"type":["string","null"]},
          "version":{"type":"integer"},"authorId":{"type":["integer","null"]},"body":{"type":"object"}
        },"required":["id","title","status","slug","excerpt","version","authorId","body"],"additionalProperties":false}
        """);

    internal static void Register(IAbilityRegistry registry)
    {
        registry.Add(new AbilityDefinition
        {
            Name = "core.site.get",
            Title = I18n.Mark("CoreAbilities.GetSiteInformation"),
            Description = I18n.Mark("CoreAbilities.ReadTheSiteNameDescriptionURLLanguageAndTimeZone"),
            RequiredCapabilities = [Capabilities.SiteSettings],
            ReadOnly = true,
            Idempotent = true,
            InputSchema = Schema("""{"type":"object","additionalProperties":false}"""),
            OutputSchema = Schema("""
                {"type":"object","properties":{
                  "name":{"type":"string"},"description":{"type":["string","null"]},
                  "url":{"type":"string"},"locale":{"type":"string"},"timeZone":{"type":"string"}
                },"required":["name","description","url","locale","timeZone"],"additionalProperties":false}
                """),
            Execute = static context =>
            {
                var site = context.Services.GetRequiredService<ISiteInfo>().Current;
                var result = new CoreSiteResult(site.Name, site.Description, site.Url, site.Locale, site.TimeZone);
                return ValueTask.FromResult(JsonSerializer.SerializeToElement(result, CoreAbilityJsonContext.Default.CoreSiteResult));
            },
        });
        registry.Add(new AbilityDefinition
        {
            Name = "core.post.create-draft",
            Title = I18n.Mark("CoreAbilities.CreateAPostDraft"),
            Description = I18n.Mark("CoreAbilities.CreateAPostDraftWithATitlePlainTextBody"),
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Create)],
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
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Edit)],
            ReadOnly = true,
            Idempotent = true,
            InputSchema = Schema("""
                {"type":"object","properties":{"id":{"type":"integer","minimum":1,"maximum":9223372036854775807}},
                 "required":["id"],"additionalProperties":false}
                """),
            OutputSchema = PostOutput,
            Execute = static async context => Write(await ReadEditableAsync(context)),
        });
        registry.Add(new AbilityDefinition
        {
            Name = "core.post.update-draft",
            Title = I18n.Mark("CoreAbilities.UpdateAPostDraft"),
            Description = I18n.Mark("CoreAbilities.UpdateADraftSTitlePlainTextBodyOrExcerpt"),
            RequiredCapabilities = [Capabilities.Content("post", Capabilities.Edit)],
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
        var content = await ReadEditableAsync(context);
        if (content.Status != ContentStatus.Draft)
        {
            throw new AbilityException("invalid_input", translator["CoreAbilities.ThisOperationCanOnlyModifyDrafts"]);
        }

        var draft = content.ToDraft() with
        {
            Version = decimal.ToInt32(context.Input.GetProperty("version").GetDecimal()),
            Title = Text(context.Input, "title") ?? content.Title,
            Body = Text(context.Input, "text") is { } text ? BlockTree.FromText(text) : content.Body,
            Excerpt = Text(context.Input, "excerpt") ?? content.Excerpt,
        };
        return await SaveAsync(context, draft);
    }

    private static async ValueTask<Content> ReadEditableAsync(AbilityExecutionContext context)
    {
        var translator = context.Services.GetRequiredService<IStringLocalizer>();
        // JSON Schema 的 integer 也接受 1.0、1e0 这类整数表示。
        var id = decimal.ToInt64(context.Input.GetProperty("id").GetDecimal());
        var content = await context.Services.GetRequiredService<IContentStore>().GetAsync(id, context.CancellationToken);
        if (content is null || content.Type != "post")
        {
            throw new AbilityException("not_found", translator["CoreAbilities.PostNotFound"]);
        }

        if (!await context.Services.GetRequiredService<IContentAuthorizer>().CanAsync(context.User, ContentOperation.Edit, content, context.CancellationToken))
        {
            throw new AbilityException("forbidden", translator["CoreAbilities.YouDoNotHavePermissionToEditThisPost"]);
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
        new CorePostResult(content.Id, content.Title, content.Status, content.Slug, content.Excerpt,
            content.Version, content.AuthorId, JsonSerializer.SerializeToElement(content.Body, BlockTreeJsonContext.Default.BlockTree)),
        CoreAbilityJsonContext.Default.CorePostResult);

    private static string? Text(JsonElement input, string name) => input.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

internal sealed record CorePostResult(long Id, string Title, string Status, string Slug, string? Excerpt, int Version, long? AuthorId, JsonElement Body);

internal sealed record CoreSiteResult(string Name, string? Description, string Url, string Locale, string TimeZone);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CorePostResult))]
[JsonSerializable(typeof(CoreSiteResult))]
internal sealed partial class CoreAbilityJsonContext : JsonSerializerContext;
