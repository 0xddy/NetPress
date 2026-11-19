using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 编辑模板页（照 WordPress theme-editor.php）脚本用的保存：npui 的 file-editor.ts 把「更新文件」拦下来，
/// <c>POST /admin/_actions/template-save</c>（<c>theme</c>、<c>path</c>、<c>content</c>、防伪令牌），回 JSON <see cref="TemplateSaveResponse"/>，
/// 页面不刷新、在代码框下面出提示（WordPress 的 wp_ajax_edit_theme_plugin_file）。没有脚本时页面本身的 Blazor 表单照常提交。要 <c>site:themes</c>。
/// </summary>
public static class TemplateActionEndpoints
{
    /// <summary>地址。</summary>
    public const string SavePath = "/admin/_actions/template-save";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(SavePath, SaveAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task SaveAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ICapabilityChecker checker,
        IThemeCatalog themes,
        TemplateEditorService editor,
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
            await WriteAsync(http, StatusCodes.Status400BadRequest, new TemplateSaveResponse(false) { Error = translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value }, cancellationToken);
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.SiteThemes, cancellationToken))
        {
            await WriteAsync(http, StatusCodes.Status403Forbidden, new TemplateSaveResponse(false) { Error = translator["TemplateAction.YouDoNotHavePermissionToEditTemplates"].Value }, cancellationToken);
            return;
        }

        var themeId = form["theme"].ToString();
        if (themeId.Length == 0 || themes.Find(themeId) is null)
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, new TemplateSaveResponse(false) { Error = translator["TemplateAction.TheThemeDoesNotExist"].Value }, cancellationToken);
            return;
        }

        var result = await editor.SaveAsync(themeId, form["path"].ToString(), form["content"].ToString(), cancellationToken);
        var body = new TemplateSaveResponse(!result.Vetoed)
        {
            Message = result.Vetoed ? null : translator["Fileeditor.FileEditedSuccessfully"].Value,
            Errors = [.. TemplateEditorService.Issues(result.Messages).Select(static i => new TemplateSaveIssue(i.Line, i.Message))],
            Warnings = [.. TemplateEditorService.Issues(result.Warnings).Select(static i => new TemplateSaveIssue(i.Line, i.Message))],
            Version = result.Override?.Version,
            SavedAt = result.Override is { } saved ? clock.Brief(saved.UpdatedAt) : null,
        };
        await WriteAsync(http, StatusCodes.Status200OK, body, cancellationToken);
    }

    private static Task WriteAsync(HttpContext http, int status, TemplateSaveResponse body, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, TemplateSaveJsonContext.Default.TemplateSaveResponse, cancellationToken: cancellationToken);
    }
}

/// <summary>模板保存的响应。</summary>
/// <param name="Success">存上了（可能带警告）。</param>
public sealed record TemplateSaveResponse(bool Success)
{
    /// <summary>存上时的一句话。</summary>
    public string? Message { get; init; }

    /// <summary>请求本身没成（过期、没权限）的原因。</summary>
    public string? Error { get; init; }

    /// <summary>校验错误（没存）。</summary>
    public IReadOnlyList<TemplateSaveIssue> Errors { get; init; } = [];

    /// <summary>警告（存了）。</summary>
    public IReadOnlyList<TemplateSaveIssue> Warnings { get; init; } = [];

    /// <summary>覆盖的版本号。</summary>
    public int? Version { get; init; }

    /// <summary>保存时刻（站点时区的简短写法）。</summary>
    public string? SavedAt { get; init; }
}

/// <summary>一条校验结果。</summary>
/// <param name="Line">行号；认不出为 <see langword="null"/>。</param>
/// <param name="Message">说明。</param>
public sealed record TemplateSaveIssue(int? Line, string Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TemplateSaveResponse))]
internal sealed partial class TemplateSaveJsonContext : JsonSerializerContext;
