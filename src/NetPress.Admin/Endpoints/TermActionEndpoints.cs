using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 术语页（35 P07）的表单动作：左栏的新建 / 编辑与行上的删除都提交到 <c>POST /admin/_actions/terms</c>，
/// 做完写闪存 cookie、302 回列表。字段：<c>taxonomy</c>、<c>action</c>（<c>save</c> / <c>delete:{id}</c> / 批量的 <c>delete</c> + <c>ids</c>）、
/// <c>id</c>、<c>version</c>、<c>name</c>、<c>slug</c>、<c>parentId</c>、<c>description</c>、<c>field.{名}</c>、<c>returnUrl</c>、防伪令牌。
/// 保存没通过时把原因拼进回跳地址的 <c>error</c>（多条用 <c>|</c> 分隔），页面用 <c>NpErrorSummary</c> 列出来。
/// </summary>
public static class TermActionEndpoints
{
    /// <summary>术语动作的地址。</summary>
    public const string TermPath = "/admin/_actions/terms";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(TermPath, TermsAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task TermsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ITaxonomyRegistry taxonomies,
        ITermStore terms,
        ICapabilityChecker checker,
        IAdminFieldEditorRegistry editors,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var name = form["taxonomy"].ToString();
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.Terms(name);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            AdminFlash.Error(http.Response, "表单已过期，请重试。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (taxonomies.Find(name) is not { } taxonomy)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限管理这些术语。");
            http.Response.Redirect(returnUrl);
            return;
        }

        var action = form["action"].ToString();
        if (action == "delete")
        {
            // 列表底下的批量删除（同 WordPress edit-tags.php 的「批量操作 → 删除」）：勾选的 ids
            await DeleteManyAsync(http, terms, form["ids"], cancellationToken);
            http.Response.Redirect(Done(returnUrl));
            return;
        }

        if (action.StartsWith("delete:", StringComparison.Ordinal))
        {
            await DeleteAsync(http, terms, action["delete:".Length..], cancellationToken);
            http.Response.Redirect(Done(returnUrl));
            return;
        }

        if (action != "save")
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            http.Response.Redirect(returnUrl);
            return;
        }

        http.Response.Redirect(await SaveAsync(http, taxonomy, terms, editors, form, returnUrl, cancellationToken));
    }

    private static async Task DeleteAsync(HttpContext http, ITermStore terms, string raw, CancellationToken cancellationToken)
    {
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            return;
        }

        try
        {
            if (await terms.DeleteAsync(id, cancellationToken))
            {
                AdminFlash.Success(http.Response, "已删除。");
            }
            else
            {
                AdminFlash.Error(http.Response, "这一项已经不在了。");
            }
        }
        catch (ContentException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
        }
    }

    private static async Task DeleteManyAsync(HttpContext http, ITermStore terms, Microsoft.Extensions.Primitives.StringValues raw, CancellationToken cancellationToken)
    {
        var ids = raw
            .Select(static v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(static id => id > 0)
            .Distinct()
            .ToList();
        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            return;
        }

        var deleted = 0;
        try
        {
            foreach (var id in ids)
            {
                if (await terms.DeleteAsync(id, cancellationToken))
                {
                    deleted++;
                }
            }
        }
        catch (ContentException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
            return;
        }

        AdminFlash.Success(http.Response, "已删除 " + deleted.ToString(CultureInfo.InvariantCulture) + " 项。");
    }

    private static async Task<string> SaveAsync(
        HttpContext http,
        TaxonomyDefinition taxonomy,
        ITermStore terms,
        IAdminFieldEditorRegistry editors,
        IFormCollection form,
        string returnUrl,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var termName = form["name"].ToString().Trim();
        if (termName.Length == 0)
        {
            errors.Add("名称不能为空。");
        }

        // 自定义字段经编辑器注册表读（与内容编辑页、设置页同一套）
        var read = AdminFieldForm.Read(taxonomy.Fields, form, http.RequestServices, editors);
        errors.AddRange(read.Errors.Values);
        var fields = read.Values;
        if (errors.Count > 0)
        {
            return Failed(returnUrl, errors);
        }

        var id = long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : (long?)null;
        var draft = new TermDraft(taxonomy.Name)
        {
            Id = id,
            Version = int.TryParse(form["version"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0,
            Name = termName,
            Slug = form["slug"].ToString().Trim() is { Length: > 0 } slug ? slug : null,
            Description = form["description"].ToString().Trim() is { Length: > 0 } description ? description : null,
            ParentId = taxonomy.Hierarchical && long.TryParse(form["parentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent) && parent > 0 ? parent : null,
            Fields = fields,
        };

        try
        {
            var result = await terms.SaveAsync(draft, cancellationToken);
            if (result.Vetoed)
            {
                return Failed(returnUrl, result.Messages.Count > 0 ? result.Messages : ["没有保存。"]);
            }

            AdminFlash.Success(http.Response, id is null ? "已添加。" : "已保存。");
            return Done(returnUrl);
        }
        catch (ContentConflictException)
        {
            return Failed(returnUrl, ["这一项刚被人改过，重新打开再试。"]);
        }
        catch (ContentException exception)
        {
            return Failed(returnUrl, [exception.Message]);
        }
    }

    /// <summary>保存没通过：回原地址并把原因带上，左栏还停在刚填的那条。</summary>
    private static string Failed(string returnUrl, IReadOnlyList<string> errors) =>
        ListQuery.Parse(returnUrl).With("error", TermListService.Pack(errors), resetPage: false);

    /// <summary>做完了：回列表，去掉编辑态与上一次的错误（页码保留）。</summary>
    private static string Done(string returnUrl)
    {
        var cleared = ListQuery.Parse(returnUrl).With("edit", null, resetPage: false);
        return ListQuery.Parse(cleared).With("error", null, resetPage: false);
    }
}
