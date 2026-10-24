using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Menus;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 菜单页（35 P09）的表单动作：全部提交到 <c>POST /admin/_actions/menus</c>，做完写闪存 cookie、302 回 <c>returnUrl</c>。
/// 公共字段：<c>menu</c>（菜单 ID）、<c>version</c>（并发版本）、<c>returnUrl</c>、防伪令牌；<c>action</c> 取
/// <c>create</c>（新建，<c>name</c>）、<c>save</c>（名称 / 别名 / 位置：<c>name</c>、<c>slug</c>、<c>location</c> 可多个）、
/// <c>delete</c>（删菜单）、<c>add-content</c> / <c>add-term</c>（<c>target</c> 可多个）、<c>add-url</c>（<c>label</c>、<c>url</c>）、
/// <c>edit:{项}</c>（<c>label</c>、<c>url</c>）、<c>move-up:{项}</c>、<c>move-down:{项}</c>、<c>promote:{项}</c>、
/// <c>demote:{项}</c>、<c>remove:{项}</c>。菜单项的每个动作都改完整棵树再整体保存，所以点一下就存住了；
/// 版本号过时（别人刚改过）时闪存一句让用户重新打开。
/// </summary>
public static class MenuActionEndpoints
{
    /// <summary>菜单动作的地址。</summary>
    public const string MenuPath = "/admin/_actions/menus";

    private const string Conflict = "菜单刚被人改过，重新打开再试。";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(MenuPath, MenusAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task MenusAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IMenuStore menus,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.Menus;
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

        if (!await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限管理菜单。");
            http.Response.Redirect(returnUrl);
            return;
        }

        var action = form["action"].ToString();
        if (action == "create")
        {
            http.Response.Redirect(await CreateAsync(http, menus, form, returnUrl, cancellationToken));
            return;
        }

        var menu = Number(form["menu"].ToString()) is { } id ? await menus.GetAsync(id, cancellationToken) : null;
        if (menu is null)
        {
            AdminFlash.Error(http.Response, "这个菜单已经不在了。");
            http.Response.Redirect(AdminPaths.Menus);
            return;
        }

        if (action == "delete")
        {
            await menus.DeleteAsync(menu.Id, cancellationToken);
            AdminFlash.Success(http.Response, "已删除。");
            http.Response.Redirect(AdminPaths.Menus);
            return;
        }

        http.Response.Redirect(await ApplyAsync(http, menus, menu, form, action, returnUrl, cancellationToken));
    }

    /// <summary>新建一个空菜单，建完切到它。</summary>
    private static async Task<string> CreateAsync(HttpContext http, IMenuStore menus, IFormCollection form, string returnUrl, CancellationToken cancellationToken)
    {
        var name = form["name"].ToString().Trim();
        if (name.Length == 0)
        {
            return Failed(returnUrl, ["菜单名称不能为空。"]);
        }

        try
        {
            var result = await menus.SaveAsync(new MenuDraft { Name = name }, cancellationToken);
            if (result.Vetoed)
            {
                return Failed(returnUrl, result.Messages);
            }

            AdminFlash.Success(http.Response, "已新建。");
            return AdminPaths.Menus + "?menu=" + result.Menu!.Id.ToString(CultureInfo.InvariantCulture);
        }
        catch (ContentException exception)
        {
            return Failed(returnUrl, [exception.Message]);
        }
    }

    /// <summary>其余动作：都是改一遍草稿再整体保存。</summary>
    private static async Task<string> ApplyAsync(
        HttpContext http,
        IMenuStore menus,
        Menu menu,
        IFormCollection form,
        string action,
        string returnUrl,
        CancellationToken cancellationToken)
    {
        var version = Number(form["version"].ToString()) is { } parsed ? (int)parsed : menu.Version;
        var draft = menu.ToDraft() with { Version = version };
        string done;
        if (action == "save")
        {
            var name = form["name"].ToString().Trim();
            if (name.Length == 0)
            {
                return Failed(returnUrl, ["菜单名称不能为空。"]);
            }

            draft = draft with
            {
                Name = name,
                Slug = form["slug"].ToString().Trim() is { Length: > 0 } slug ? slug : null,
                Locations = [.. form["location"].Where(static l => !string.IsNullOrWhiteSpace(l))!],
            };
            done = "已保存。";
        }
        else
        {
            var edit = Edit(menu, form, action);
            if (edit.Items is null)
            {
                return edit.Error is { } error ? Failed(returnUrl, [error]) : returnUrl;
            }

            draft = draft with { Items = edit.Items };
            done = Done(action);
        }

        try
        {
            var result = await menus.SaveAsync(draft, cancellationToken);
            if (result.Vetoed)
            {
                return Failed(returnUrl, result.Messages.Count > 0 ? result.Messages : ["没有保存。"]);
            }

            AdminFlash.Success(http.Response, done);
            return Cleared(returnUrl, action);
        }
        catch (ContentConflictException)
        {
            return Failed(returnUrl, [Conflict]);
        }
        catch (ContentNotFoundException)
        {
            return Failed(returnUrl, ["这个菜单已经不在了。"]);
        }
        catch (ContentException exception)
        {
            return Failed(returnUrl, [exception.Message]);
        }
    }

    /// <summary>按动作改菜单项树。</summary>
    private static MenuTreeEdit Edit(Menu menu, IFormCollection form, string action)
    {
        switch (action)
        {
            case "add-content":
                return MenuEditorService.Append(menu, [.. Targets(form).Select(static id => new MenuItemDraft(MenuItemKinds.Content) { TargetId = id })]);
            case "add-term":
                return MenuEditorService.Append(menu, [.. Targets(form).Select(static id => new MenuItemDraft(MenuItemKinds.Term) { TargetId = id })]);
            case "add-url":
                var label = form["label"].ToString().Trim();
                if (label.Length == 0)
                {
                    return new MenuTreeEdit(null, "导航标签不能为空。");
                }

                var url = form["url"].ToString().Trim();
                return MenuEditorService.Append(
                    menu,
                    [url.Length == 0
                        ? new MenuItemDraft(MenuItemKinds.Custom) { Label = label }
                        : new MenuItemDraft(MenuItemKinds.Url) { Label = label, Url = url }]);
            default:
                break;
        }

        var (verb, raw) = Split(action);
        if (Number(raw) is not { } itemId)
        {
            return new MenuTreeEdit(null, "不认识的操作。");
        }

        return verb switch
        {
            "edit" => MenuEditorService.Relabel(menu, itemId, form["label"].ToString(), form["url"].ToString()),
            "move-up" => MenuEditorService.Move(menu, itemId, MenuItemMove.Up),
            "move-down" => MenuEditorService.Move(menu, itemId, MenuItemMove.Down),
            "promote" => MenuEditorService.Move(menu, itemId, MenuItemMove.Promote),
            "demote" => MenuEditorService.Move(menu, itemId, MenuItemMove.Demote),
            "remove" => MenuEditorService.Remove(menu, itemId),
            _ => new MenuTreeEdit(null, "不认识的操作。"),
        };
    }

    private static (string Verb, string Id) Split(string action) =>
        action.IndexOf(':', StringComparison.Ordinal) is var i && i > 0 ? (action[..i], action[(i + 1)..]) : (action, "");

    private static IEnumerable<long> Targets(IFormCollection form) =>
        form["target"].Select(static t => Number(t ?? "")).Where(static id => id is not null).Select(static id => id!.Value);

    private static long? Number(string raw) =>
        long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static string Done(string action) => Split(action).Verb switch
    {
        "add-content" or "add-term" or "add-url" => "已加入菜单。",
        "remove" => "已移除。",
        _ => "已保存。",
    };

    private static string Failed(string returnUrl, IReadOnlyList<string> errors) =>
        ListQuery.Parse(returnUrl).With("error", MenuEditorService.Pack(errors), resetPage: false);

    /// <summary>做完了：去掉上一次的错误；删掉某一项后也收起它的编辑表单。</summary>
    private static string Cleared(string returnUrl, string action)
    {
        var url = ListQuery.Parse(returnUrl).With("error", null, resetPage: false);
        return Split(action).Verb == "remove" ? ListQuery.Parse(url).With("item", null, resetPage: false) : url;
    }
}
