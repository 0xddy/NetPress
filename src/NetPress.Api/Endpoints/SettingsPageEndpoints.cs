using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api.Models;
using NetPress.Contents.Fields;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// 声明式设置页（35 P23）的 REST：<c>GET /api/v1/settings/{key}</c> 给声明（标题、说明、字段）与当前值，<c>PUT</c> 按声明校验后保存。
/// 值是设置存储里的一行 JSON 对象；没声明的属性原样保留。<c>/settings/site</c> 由 <see cref="SiteEndpoints"/> 单独处理。
/// </summary>
public static class SettingsPageEndpoints
{
    /// <summary>映射到 <c>/settings</c> 组。</summary>
    /// <param name="settings">设置组。</param>
    public static void Map(RouteGroupBuilder settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.MapGet("/{key}", GetAsync).WithName("GetSettingsPage").WithSummary("某个声明式设置页：标题、说明、字段声明与当前值（要页面声明的能力，缺省 site:settings）");  // i18n: ignore
        settings.MapPut("/{key}", PutAsync).WithName("UpdateSettingsPage").WithSummary("保存某个声明式设置页：请求体是「字段名 → 值」的对象，按字段类型校验；没声明的属性原样保留");  // i18n: ignore
    }

    private static async Task<IResult> GetAsync(HttpContext http, string key, IAdminSettingsRegistry pages, ISettingStore store, ICapabilityChecker checker, IStringLocalizer translator, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (pages.Find(key) is not { } page)
        {
            return Problems.NotFound("SettingsPage.ThereIsNoSettingsPage", key);
        }

        if (await DeniedAsync(http, page, checker, cancellationToken) is { } denied)
        {
            return denied;
        }

        return Results.Ok(await DescribeAsync(page, store, factory.Create(page.PluginId, string.Empty), factory, cancellationToken));
    }

    private static async Task<IResult> PutAsync(HttpContext http, string key, JsonElement body, IAdminSettingsRegistry pages, ISettingStore store, ICapabilityChecker checker, IFieldTypeRegistry fieldTypes, IStringLocalizer translator, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (pages.Find(key) is not { } page)
        {
            return Problems.NotFound("SettingsPage.ThereIsNoSettingsPage", key);
        }

        if (await DeniedAsync(http, page, checker, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (body.ValueKind != JsonValueKind.Object)
        {
            return Problems.Rejected("SettingsPage.TheRequestBodyMustBeAnObjectOfFieldName");
        }

        var errors = new List<string>();
        var stored = await store.GetAsync(page.Key, cancellationToken);
        var merged = stored is { ValueKind: JsonValueKind.Object } ? (JsonNode.Parse(stored.Value.GetRawText()) as JsonObject ?? []) : [];
        foreach (var field in page.Fields)
        {
            if (!body.TryGetProperty(field.Name, out var value))
            {
                continue;   // 没给的不动
            }

            if (value.ValueKind == JsonValueKind.Null)
            {
                if (field.Required)
                {
                    errors.Add(translator["SettingsPage.IsRequired", ApiText.Translate(translator, field.Label)]);
                }

                merged.Remove(field.Name);
                continue;
            }

            var normalized = fieldTypes.Find(field.Type) is { } type ? type.Normalize(value, new FieldContext(field, "settings:" + page.Key), errors) : value;
            merged[field.Name] = JsonNode.Parse(normalized.GetRawText());
        }

        if (errors.Count > 0)
        {
            return Problems.Rejected(errors);
        }

        using (var document = JsonDocument.Parse(merged.ToJsonString()))
        {
            await store.SaveAsync(page.Key, document.RootElement.Clone(), string.IsNullOrEmpty(page.PluginId) ? null : page.PluginId, cancellationToken);
        }

        return Results.Ok(await DescribeAsync(page, store, factory.Create(page.PluginId, string.Empty), factory, cancellationToken));
    }

    private static async Task<IResult?> DeniedAsync(HttpContext http, AdminSettingsPage page, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        return await checker.HasAsync(http.User, page.Capability, cancellationToken) ? null : CapabilityEndpointExtensions.Forbidden([page.Capability]);
    }

    private static async Task<SettingsPageResponse> DescribeAsync(AdminSettingsPage page, ISettingStore store, IStringLocalizer translator, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        var values = new JsonObject();
        foreach (var field in page.Fields)
        {
            if (field.Default is { } fallback)
            {
                values[field.Name] = JsonNode.Parse(fallback.GetRawText());
            }
        }

        if (await store.GetAsync(page.Key, cancellationToken) is { ValueKind: JsonValueKind.Object } stored)
        {
            foreach (var property in stored.EnumerateObject())
            {
                values[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return new SettingsPageResponse(
            page.Key,
            ApiText.Translate(translator, page.Title),
            page.Description is { } description ? ApiText.Translate(translator, description) : null,
            page.Capability,
            [.. page.Fields.Select(f => new FieldDefinitionResponse(f.Name, ApiText.Translate(translator, f.Label), f.Type, f.Required, f.Indexed, f.Default, f.Description is { } description ? ApiText.Translate(translator, description) : null, f.Settings))],
            values);
    }
}
