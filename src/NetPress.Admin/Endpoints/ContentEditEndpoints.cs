using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Contents;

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

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(AutosavePath, AutosaveAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task AutosaveAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        ContentEditService edit,
        AdminClock clock,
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
            await WriteAsync(http, StatusCodes.Status400BadRequest, new AutosaveResponse(null, null, "表单已过期，请刷新页面。"), cancellationToken);
            return;
        }

        if (types.Find(form["type"].ToString()) is not { } type
            || !long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            || await contents.GetAsync(id, cancellationToken) is not { } existing
            || existing.Type != type.Name)
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, new AutosaveResponse(null, null, "内容不存在。"), cancellationToken);
            return;
        }

        var (input, _) = edit.Parse(form, type, existing);
        var revision = await edit.AutosaveAsync(type, existing, input, http.User, cancellationToken);
        if (revision is null)
        {
            await WriteAsync(http, StatusCodes.Status403Forbidden, new AutosaveResponse(null, null, "没有权限编辑这条内容。"), cancellationToken);
            return;
        }

        await WriteAsync(http, StatusCodes.Status200OK, new AutosaveResponse(clock.Local(revision.CreatedAt).ToString("HH:mm", CultureInfo.InvariantCulture), revision.Id, null), cancellationToken);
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
public sealed record AutosaveResponse(string? SavedAt, long? RevisionId, string? Error);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AutosaveResponse))]
internal sealed partial class AutosaveJsonContext : JsonSerializerContext;
