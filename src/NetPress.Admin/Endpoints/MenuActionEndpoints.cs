using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Components.Shared;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Menus;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 菜单页（35 P09，照 WordPress nav-menus.php）的表单动作。
/// <para>
/// <c>POST /admin/_actions/menus</c>：做完写闪存 cookie、302 回 <c>returnUrl</c>。公共字段 <c>menu</c>（菜单 ID）、<c>version</c>（并发版本）、
/// <c>returnUrl</c>、防伪令牌；<c>action</c> 取 <c>create</c>（新建，<c>name</c>）、<c>delete</c>（删菜单）、
/// <c>add-content</c> / <c>add-term</c>（<c>target</c> 可多个）、<c>add-url</c>（<c>label</c>、<c>url</c>）——这三个是没有脚本时直接存的——
/// 以及 <c>save</c>（「保存菜单」：<c>name</c>、<c>slug</c>、<c>location</c> 可多个；带 <c>structure=1</c> 时整棵菜单项也在表单里：
/// <c>order</c> 按先序重复给每项的键，<c>depth.{键}</c>、<c>label.{键}</c>、<c>url.{键}</c>；刚加进来还没存的键是 <c>n1</c>、<c>n2</c>……，
/// 另带 <c>kind.{键}</c>、<c>target.{键}</c>；高级属性 <c>attr.{键}</c>、<c>blank.{键}</c>、<c>classes.{键}</c>、<c>xfn.{键}</c>、<c>desc.{键}</c> 与标记 <c>adv.{键}=1</c>）。
/// <c>locations</c>（「管理位置」：<c>assign.{位置}</c>=菜单 ID，0 摘下，只认主题链声明的位置）；<c>create</c> 另读 <c>use-location</c>。
/// 没有脚本时「移动至」与「移除」也是提交这张表单：<c>move=up|down|top|left|right:{键}</c>、
/// <c>remove={键}</c>，先按表单里的结构与标签重建，再照 WordPress nav-menu.js 的规则挪 / 删，一起存。版本号过时（别人刚改过）时闪存一句让用户重新打开。
/// </para>
/// <para>
/// <c>POST /admin/_actions/menus/items</c>：「添加至菜单」的脚本请求（WordPress 的 <c>add-menu-item</c>）：<c>kind</c>（content / term / url）、
/// <c>target</c> 可多个、<c>label</c>、<c>url</c>、<c>start</c>（新键从几编号），返回这几项的 <c>&lt;li&gt;</c> HTML（和页面上同一个组件画的），
/// 脚本把它们追加到菜单结构末尾；保存菜单时才真的存。
/// </para>
/// </summary>
public static class MenuActionEndpoints
{
    /// <summary>菜单动作的地址。</summary>
    public const string MenuPath = "/admin/_actions/menus";

    /// <summary>「添加至菜单」脚本请求的地址。</summary>
    public const string ItemsPath = "/admin/_actions/menus/items";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(MenuPath, MenusAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(ItemsPath, ItemsAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task MenusAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IMenuStore menus,
        ICapabilityChecker checker,
        MenuEditorService editor,
        IStringLocalizer translator,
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
            AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["MenuAction.YouDoNotHavePermissionToManageMenus"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        var action = form["action"].ToString();
        if (action == "create")
        {
            http.Response.Redirect(await CreateAsync(http, menus, editor, form, returnUrl, translator, cancellationToken));
            return;
        }

        // 「管理位置」不针对哪个菜单，在查菜单之前处理
        if (action == "locations")
        {
            http.Response.Redirect(await LocationsAsync(http, menus, editor, form, translator, cancellationToken));
            return;
        }

        var menu = Number(form["menu"].ToString()) is { } id ? await menus.GetAsync(id, cancellationToken) : null;
        if (menu is null)
        {
            AdminFlash.Error(http.Response, translator["MenuAction.ThisMenuNoLongerExists"].Value);
            http.Response.Redirect(AdminPaths.Menus);
            return;
        }

        if (action == "delete")
        {
            await menus.DeleteAsync(menu.Id, cancellationToken);
            AdminFlash.Success(http.Response, translator["Roles.Deleted"].Value);
            http.Response.Redirect(AdminPaths.Menus);
            return;
        }

        http.Response.Redirect(await ApplyAsync(http, menus, menu, form, action, returnUrl, translator, cancellationToken));
    }

    /// <summary>「添加至菜单」的脚本请求：返回新行的 HTML。</summary>
    private static async Task<IResult> ItemsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ICapabilityChecker checker,
        MenuEditorService editor,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return Results.Unauthorized();
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Text(translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value, "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
        {
            return Results.Text(translator["MenuAction.YouDoNotHavePermissionToManageMenus"].Value, "text/plain; charset=utf-8", statusCode: StatusCodes.Status403Forbidden);
        }

        var kind = form["kind"].ToString();
        var targets = Targets(form["target"]).Distinct().ToList();
        var label = form["label"].ToString().Trim();
        if (kind is MenuItemKinds.Content or MenuItemKinds.Term ? targets.Count == 0 : kind != MenuItemKinds.Url)
        {
            return Results.Text(translator["AccountAction.NoItemsSelected"].Value, "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
        }

        if (kind == MenuItemKinds.Url && label.Length == 0)
        {
            return Results.Text(translator["MenuAction.TheNavigationLabelCannotBeEmpty"].Value, "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
        }

        var start = int.TryParse(form["start"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : 1;
        var rows = await editor.PendingRowsAsync(kind, targets, label, form["url"].ToString(), start, cancellationToken);
        http.Response.Headers.CacheControl = "no-store";
        return new RazorComponentResult<MenuItemRows>(new Dictionary<string, object?> { [nameof(MenuItemRows.Rows)] = rows });
    }

    /// <summary>新建一个空菜单，建完切到它；带着「使用新菜单」的 <c>use-location</c> 且主题链声明了这个位置时，顺手挂上（同 WordPress）。</summary>
    private static async Task<string> CreateAsync(HttpContext http, IMenuStore menus, MenuEditorService editor, IFormCollection form, string returnUrl, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var name = form["name"].ToString().Trim();
        if (name.Length == 0)
        {
            return Failed(returnUrl, [translator["MenuAction.TheMenuNameCannotBeEmpty"].Value]);
        }

        var useLocation = form["use-location"].ToString().Trim();
        IReadOnlyList<string> locations = useLocation.Length > 0 && editor.DeclaredLocations().ContainsKey(useLocation) ? [useLocation] : [];
        try
        {
            var result = await menus.SaveAsync(new MenuDraft { Name = name, Locations = locations }, cancellationToken);
            if (result.Vetoed)
            {
                return Failed(returnUrl, result.Messages);
            }

            AdminFlash.Success(http.Response, translator["MenuAction.Created"].Value);
            return AdminPaths.Menus + "?menu=" + result.Menu!.Id.ToString(CultureInfo.InvariantCulture);
        }
        catch (ContentException exception)
        {
            return Failed(returnUrl, [exception.Message]);
        }
    }

    /// <summary>
    /// 「管理位置」的「保存更改」（WordPress nav-menus.php?action=locations）：只读主题链声明的位置的 <c>assign.{位置}</c>，
    /// 合并进已有的指派（没提交的位置不动，0 摘下），闪存「菜单位置已更新。」回到位置页签。
    /// </summary>
    private static async Task<string> LocationsAsync(HttpContext http, IMenuStore menus, MenuEditorService editor, IFormCollection form, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var declared = editor.DeclaredLocations();
        if (declared.Count == 0)
        {
            return AdminPaths.Menus;
        }

        var back = AdminPaths.Menus + "?action=locations";
        var assignments = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach (var location in declared.Keys)
        {
            if (form.TryGetValue("assign." + location, out var raw))
            {
                assignments[location] = Number(raw.ToString());
            }
        }

        try
        {
            await menus.AssignLocationsAsync(assignments, cancellationToken);
        }
        catch (ContentNotFoundException)
        {
            return Failed(back, [translator["MenuAction.TheSelectedMenuNoLongerExists"].Value]);
        }
        catch (ContentConflictException)
        {
            return Failed(back, [translator["MenuAction.TheMenuWasJustChangedBySomeoneElseReopenIt"].Value]);
        }
        catch (ArgumentException exception)
        {
            return Failed(back, [exception.Message]);
        }

        AdminFlash.Success(http.Response, translator["MenuAction.MenuLocationsUpdated"].Value);
        return back;
    }

    /// <summary>其余动作：都是改一遍草稿再整体保存。</summary>
    private static async Task<string> ApplyAsync(
        HttpContext http,
        IMenuStore menus,
        Menu menu,
        IFormCollection form,
        string action,
        string returnUrl,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var version = Number(form["version"].ToString()) is { } parsed ? (int)parsed : menu.Version;
        var draft = menu.ToDraft() with { Version = version };
        string done;
        var back = ListQuery.Parse(returnUrl).With("error", null, resetPage: false);
        if (action == "save")
        {
            var name = form["name"].ToString().Trim();
            if (name.Length == 0)
            {
                return Failed(returnUrl, [translator["MenuAction.TheMenuNameCannotBeEmpty"].Value]);
            }

            draft = draft with
            {
                Name = name,
                Slug = form["slug"].ToString().Trim() is { Length: > 0 } slug ? slug : null,
                Locations = [.. form["location"].Where(static l => !string.IsNullOrWhiteSpace(l))!],
            };
            if (form["structure"].ToString() == "1")
            {
                var structure = Structure(menu, form, translator);
                if (structure.Error is { } error)
                {
                    return Failed(returnUrl, [error]);
                }

                draft = draft with { Items = structure.Items! };
                back = structure.Open is { } open ? ListQuery.Parse(back).With("item", open, resetPage: false) : ListQuery.Parse(back).With("item", null, resetPage: false);
            }

            // WordPress：「<strong>菜单名</strong> 已更新。」
            done = translator["MenuAction.Updated", name].Value;
        }
        else
        {
            var edit = Append(menu, form, action, translator);
            if (edit.Items is null)
            {
                return edit.Error is { } error ? Failed(returnUrl, [error]) : returnUrl;
            }

            draft = draft with { Items = edit.Items };
            done = translator["MenuAction.AddedToTheMenu"].Value;
        }

        try
        {
            var result = await menus.SaveAsync(draft, cancellationToken);
            if (result.Vetoed)
            {
                return Failed(returnUrl, result.Messages.Count > 0 ? result.Messages : [translator["Comments.NothingWasSaved"].Value]);
            }

            AdminFlash.Success(http.Response, done);
            return back;
        }
        catch (ContentConflictException)
        {
            return Failed(returnUrl, [translator["MenuAction.TheMenuWasJustChangedBySomeoneElseReopenIt"].Value]);
        }
        catch (ContentNotFoundException)
        {
            return Failed(returnUrl, [translator["MenuAction.ThisMenuNoLongerExists"].Value]);
        }
        catch (ContentException exception)
        {
            return Failed(returnUrl, [exception.Message]);
        }
    }

    /// <summary>
    /// 「保存菜单」带上来的整棵菜单项：按 <c>order</c> 的先后与 <c>depth.{键}</c> 排成扁平表，套上 <c>move</c> / <c>remove</c>，
    /// 再还原成树；已有项的种类与目标取库里的（不信表单），只改标签与地址。
    /// </summary>
    private static (IReadOnlyList<MenuItemDraft>? Items, string? Error, string? Open) Structure(Menu menu, IFormCollection form, IStringLocalizer translator)
    {
        var existing = menu.Items.ToDictionary(static i => i.Id.ToString(CultureInfo.InvariantCulture));
        var flat = new List<MenuFlatItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in form["order"])
        {
            var key = raw?.Trim() ?? "";
            if (key.Length == 0 || !seen.Add(key) || !(existing.ContainsKey(key) || IsPending(key)))
            {
                continue;
            }

            var depth = int.TryParse(form["depth." + key].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
            flat.Add(new MenuFlatItem(key, depth));
        }

        MenuEditorService.Normalize(flat);
        string? open = null;
        if (Split(form["move"].ToString()) is ({ Length: > 0 } verb, { Length: > 0 } target))
        {
            if (!Enum.TryParse<MenuItemMove>(verb, ignoreCase: true, out var move) || !Enum.IsDefined(move))
            {
                return (null, translator["AccountAction.UnrecognizedAction"].Value, null);
            }

            if (MenuEditorService.Move(translator, flat, target, move) is { } refused)
            {
                return (null, refused, null);
            }

            open = target;
        }

        if (form["remove"].ToString() is { Length: > 0 } removed && !MenuEditorService.Remove(flat, removed))
        {
            return (null, translator["MenuAction.ThisItemNoLongerExists"].Value, null);
        }

        MenuEditorService.Normalize(flat);
        var items = MenuEditorService.ToTree(flat, key => Draft(key, existing, form));
        return (items, null, open);
    }

    /// <summary>
    /// 一项的草稿（不带子项）。文本字段表单里有就用、没有就沿用旧值；「在新标签页中打开链接」是复选框，
    /// 这一行带着标记 <c>adv.{键}</c> 时没勾就是关掉，没带标记（旧页面、别的客户端）就沿用旧值。
    /// </summary>
    private static MenuItemDraft? Draft(string key, Dictionary<string, MenuItem> existing, IFormCollection form)
    {
        var label = form.TryGetValue("label." + key, out var labelValue) ? labelValue.ToString().Trim() : null;
        var url = form.TryGetValue("url." + key, out var urlValue) ? urlValue.ToString().Trim() : null;
        var attr = form.TryGetValue("attr." + key, out var attrValue) ? attrValue.ToString() : null;
        var classes = form.TryGetValue("classes." + key, out var classesValue) ? classesValue.ToString() : null;
        var xfn = form.TryGetValue("xfn." + key, out var xfnValue) ? xfnValue.ToString() : null;
        var description = form.TryGetValue("desc." + key, out var descriptionValue) ? descriptionValue.ToString() : null;
        bool? blank = form.ContainsKey("adv." + key) ? form["blank." + key].ToString() is { Length: > 0 } flag && flag != "0" : null;
        if (existing.TryGetValue(key, out var item))
        {
            return new MenuItemDraft(item.Kind)
            {
                Id = item.Id,
                Label = label ?? item.Label,
                TargetId = item.TargetId,
                Url = item.Kind == MenuItemKinds.Url ? url ?? item.Url : item.Url,
                TitleAttribute = attr ?? item.TitleAttribute,
                OpenInNewTab = blank ?? item.OpenInNewTab,
                CssClasses = classes ?? item.CssClasses,
                Rel = xfn ?? item.Rel,
                Description = description ?? item.Description,
                Fields = item.Fields,
            };
        }

        var kind = form["kind." + key].ToString();
        MenuItemDraft? added = kind switch
        {
            MenuItemKinds.Content or MenuItemKinds.Term when Number(form["target." + key].ToString()) is { } target =>
                new MenuItemDraft(kind) { TargetId = target, Label = label ?? "" },
            MenuItemKinds.Url or MenuItemKinds.Custom => string.IsNullOrEmpty(url)
                ? new MenuItemDraft(MenuItemKinds.Custom) { Label = label ?? "" }
                : new MenuItemDraft(MenuItemKinds.Url) { Label = label ?? "", Url = url },
            _ => null,
        };
        return added is null ? null : added with
        {
            TitleAttribute = attr,
            OpenInNewTab = blank ?? false,
            CssClasses = classes,
            Rel = xfn,
            Description = description,
        };
    }

    private static bool IsPending(string key) =>
        key.Length > 1 && key[0] == 'n' && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out _);

    /// <summary>没有脚本时的「添加至菜单」：直接加到顶层末尾并保存。</summary>
    private static MenuTreeEdit Append(Menu menu, IFormCollection form, string action, IStringLocalizer translator)
    {
        switch (action)
        {
            case "add-content":
                return MenuEditorService.Append(translator, menu, [.. Targets(form["target"]).Select(static id => new MenuItemDraft(MenuItemKinds.Content) { TargetId = id })]);
            case "add-term":
                return MenuEditorService.Append(translator, menu, [.. Targets(form["target"]).Select(static id => new MenuItemDraft(MenuItemKinds.Term) { TargetId = id })]);
            case "add-url":
                var label = form["label"].ToString().Trim();
                if (label.Length == 0)
                {
                    return new MenuTreeEdit(null, translator["MenuAction.TheNavigationLabelCannotBeEmpty"].Value);
                }

                var url = form["url"].ToString().Trim();
                return MenuEditorService.Append(translator,
                    menu,
                    [url.Length == 0
                        ? new MenuItemDraft(MenuItemKinds.Custom) { Label = label }
                        : new MenuItemDraft(MenuItemKinds.Url) { Label = label, Url = url }]);
            default:
                return new MenuTreeEdit(null, translator["AccountAction.UnrecognizedAction"].Value);
        }
    }

    private static (string Verb, string Id) Split(string action) =>
        action.IndexOf(':', StringComparison.Ordinal) is var i && i > 0 ? (action[..i], action[(i + 1)..]) : (action, "");

    private static IEnumerable<long> Targets(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Select(static t => Number(t ?? "")).Where(static id => id is not null).Select(static id => id!.Value);

    private static long? Number(string raw) =>
        long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static string Failed(string returnUrl, IReadOnlyList<string> errors) =>
        ListQuery.Parse(returnUrl).With("error", MenuEditorService.Pack(errors), resetPage: false);
}
