using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Contents;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 「显示选项」的保存：<c>POST /admin/_actions/screen-options</c>，字段 <c>list</c>（列表键）、<c>perPage</c>、
/// <c>columns</c>（可开关的全部列 / 编辑框 ID，多个）、<c>show</c>（勾上的 ID，多个）、<c>layout</c>（编辑页的 1 / 2 栏）、<c>returnUrl</c>、防伪令牌。
/// 写 cookie 后 302 回列表（去掉地址里的 pageSize 与 page，让新设置生效）；带 <c>ajax=1</c> 时回 204（编辑页的勾选框由脚本当场显隐）。
/// </summary>
public static class ScreenOptionsEndpoints
{
    /// <summary>地址。</summary>
    public const string Path = "/admin/_actions/screen-options";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(Path, SaveAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task SaveAsync(HttpContext http, IAntiforgery antiforgery, IStringLocalizer translator, PostListMode postMode, IContentTypeRegistry types, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.Root;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        var list = form["list"].ToString();
        if (!AdminScreenOptions.IsValidKey(list))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (form.ContainsKey("mode") && list.StartsWith("content.", StringComparison.Ordinal) && types.Find(list["content.".Length..]) is { ShowInAdmin: true })
        {
            var mode = form["mode"].ToString();
            if (mode is not ("list" or "excerpt"))
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            await postMode.SaveAsync(mode == "excerpt", cancellationToken);
        }

        int? per = int.TryParse(form["perPage"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? Math.Min(n, AdminScreenOptions.MaxPerPage) : null;
        var shown = form["show"].Where(static v => !string.IsNullOrEmpty(v)).ToHashSet(StringComparer.Ordinal);
        var hidden = form["columns"].Where(c => !string.IsNullOrEmpty(c) && !shown.Contains(c!)).Select(static c => c!).ToHashSet(StringComparer.Ordinal);
        int? columns = int.TryParse(form["layout"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var layout) && layout is 1 or 2 ? layout : null;
        AdminScreenOptions.Write(http.Response, list, new AdminScreenPreferences(per, hidden) { Columns = columns });
        if (form["ajax"].ToString() == "1")
        {
            // 编辑页的「显示选项」：勾选框当场显隐编辑框，脚本只要把设置存下来
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        http.Response.Redirect(ListQuery.Parse(returnUrl).Without(["pageSize"]));
    }
}
