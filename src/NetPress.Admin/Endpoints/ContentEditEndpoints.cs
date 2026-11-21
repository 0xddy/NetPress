using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 编辑页（35 P05）脚本用的自动保存：npui.js 停止输入 10 秒后把整张编辑表单 <c>POST /admin/_actions/content-autosave</c>
/// （和页面表单同样的字段，加 <c>type</c> 与 <c>id</c>），返回 JSON <c>{ savedAt, revisionId }</c>。只存当前用户的自动保存修订，不改内容与版本号。
/// 页面本身的保存 / 发布 / 回收站 / 恢复走 Blazor 的表单处理（<c>ContentEdit.razor</c>），这样没通过时用户填的值还在。
/// </summary>
public static class ContentEditEndpoints
{
    /// <summary>自动保存的地址。</summary>
    public const string AutosavePath = "/admin/_actions/content-autosave";

    /// <summary>列表页快速编辑的保存（WordPress 的 inline-save）：回 JSON <c>{ row }</c>（新的一行 HTML）或 <c>{ error }</c>。</summary>
    public const string InlinePath = "/admin/_actions/content-inline";

    /// <summary>固定链接的样子（WordPress 的 sample-permalink）：字段 <c>type</c>、<c>id</c>、<c>slug</c>、<c>title</c>，回 JSON <c>{ slug }</c>。</summary>
    public const string SamplePermalinkPath = "/admin/_actions/content-sample-permalink";

    /// <summary>
    /// 区块编辑页的元框解析：表单（防伪令牌、<c>type</c>、<c>id</c>、<c>field.*</c>）按字段定义读成字段 JSON，
    /// 回 <c>{ fields, errors }</c>；前端再随 REST 保存一起发。与经典编辑页同一套字段编辑器与校验。
    /// </summary>
    public const string FieldsPath = "/admin/_actions/content-fields";

    /// <summary>标签联想（WordPress 的 ajax-tag-search）：<c>GET ?taxonomy=&amp;q=</c>，回名字数组（最多 20 个）。</summary>
    public const string TagSearchPath = "/admin/_actions/tag-search";

    /// <summary>常用标签（WordPress 的 get-tagcloud）：<c>GET ?taxonomy=</c>，回用得最多的 45 个 <c>[{ name, count }]</c>（按名字排）。</summary>
    public const string TagCloudPath = "/admin/_actions/tag-cloud";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(AutosavePath, AutosaveAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(FieldsPath, FieldsAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(InlinePath, ContentInlineEndpoints.InlineSaveAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(SamplePermalinkPath, ContentInlineEndpoints.SamplePermalinkAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapGet(TagSearchPath, ContentInlineEndpoints.TagSearchAsync).ExcludeFromDescription();
        endpoints.MapGet(TagCloudPath, ContentInlineEndpoints.TagCloudAsync).ExcludeFromDescription();
    }

    private static async Task AutosaveAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        ContentEditService edit,
        ClassicEditorSelection editors,
        AdminClock clock,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, new AutosaveResponse(null, null, translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value), cancellationToken);
            return;
        }

        if (types.Find(form["type"].ToString()) is not { } type
            || !long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            || await contents.GetAsync(id, cancellationToken) is not { } existing
            || existing.Type != type.Name)
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, new AutosaveResponse(null, null, translator["ContentEdit.TheContentDoesNotExist"].Value), cancellationToken);
            return;
        }

        var (input, _) = edit.Parse(form, type, existing);
        if (input.Mode == ContentEditService.Modes.Blocks ||
            await editors.ResolveAsync(type, existing, http.User, ClassicEditorSelection.Classic, cancellationToken) != ClassicEditorSelection.Classic)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        Revision? revision;
        try
        {
            revision = await edit.AutosaveAsync(type, existing, input, http.User, cancellationToken);
        }
        catch (ContentConflictException)
        {
            await WriteAsync(http, StatusCodes.Status409Conflict, new AutosaveResponse(null, null, translator["ConflictDialog.ThisContentWasChangedAfterYouOpenedIt"].Value), cancellationToken);
            return;
        }
        if (revision is null)
        {
            await WriteAsync(http, StatusCodes.Status403Forbidden, new AutosaveResponse(null, null, translator["ContentEdit.YouDoNotHavePermissionToEditThisContent"].Value), cancellationToken);
            return;
        }

        var local = clock.Local(revision.CreatedAt);
        await WriteAsync(http, StatusCodes.Status200OK, new AutosaveResponse(local.ToString("HH:mm", CultureInfo.InvariantCulture), revision.Id, null, translator["ContentEdit.DraftSavedAt", DraftSavedTime(local, translator)].Value), cancellationToken);
    }

    private static async Task FieldsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        IContentAuthorizer authorizer,
        IAdminFieldEditorRegistry editors,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (types.Find(form["type"].ToString()) is not { } type)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        Content? existing = null;
        if (long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            existing = await contents.GetAsync(id, cancellationToken);
            if (existing is null || existing.Type != type.Name)
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
        }

        var allowed = existing is null
            ? await authorizer.CanCreateAsync(http.User, type.Name, cancellationToken)
            : await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken);
        if (!allowed)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var result = AdminFieldForm.Read(type.Fields, form, http.RequestServices, editors, existing?.Fields);
        var fields = new JsonObject();
        foreach (var (name, value) in result.Values)
        {
            fields[name] = JsonNode.Parse(value.GetRawText());
        }

        var errors = new JsonObject();
        foreach (var (name, message) in result.Errors)
        {
            errors[name] = message;
        }

        http.Response.ContentType = "application/json; charset=utf-8";
        await http.Response.WriteAsync(new JsonObject { ["fields"] = fields, ["errors"] = errors }.ToJsonString(), cancellationToken);
    }

    /// <summary>WordPress 简体中文的「ag:i:s」：上午 / 下午 + 12 小时制的时（不补零）:分:秒。</summary>
    /// <param name="local">站点时区的时刻。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>如「下午5:30:12」。</returns>
    internal static string DraftSavedTime(DateTimeOffset local, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(translator);
        var hour = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        return (local.Hour < 12 ? translator["DateTimePicker.Am"].Value : translator["DateTimePicker.Pm"].Value) + hour.ToString(CultureInfo.InvariantCulture) + local.ToString(":mm:ss", CultureInfo.InvariantCulture);
    }

    private static Task WriteAsync(HttpContext http, int status, AutosaveResponse body, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, AutosaveJsonContext.Default.AutosaveResponse, cancellationToken: cancellationToken);
    }
}

/// <summary>自动保存的响应。</summary>
/// <param name="SavedAt">保存时刻（站点时区的 <c>HH:mm</c>）。</param>
/// <param name="RevisionId">自动保存修订的 ID。</param>
/// <param name="Error">没保存成的原因。</param>
/// <param name="Message">状态栏里那句（WordPress 的 autosave-message：「草稿保存于 下午5:30:12。」）。</param>
public sealed record AutosaveResponse(string? SavedAt, long? RevisionId, string? Error, string? Message = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AutosaveResponse))]
internal sealed partial class AutosaveJsonContext : JsonSerializerContext;
