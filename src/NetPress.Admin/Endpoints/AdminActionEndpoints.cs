using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 后台静态页的表单动作（35 G2 / P04）：列表页的行操作与批量操作提交到 <c>POST /admin/_actions/content</c>，
/// 做完 302 回列表，地址带上结果（照 WordPress edit.php：<c>trashed=N&amp;ids=…</c> / <c>untrashed</c> / <c>deleted</c> / <c>updated</c>，页面在标题下出提示，
/// 移到回收站的带「撤销」），有失败的另写闪存 cookie。字段：<c>type</c>、<c>action</c>（<c>trash</c> / <c>restore</c> / <c>delete</c> / <c>publish</c> /
/// <c>edit</c>（批量编辑）/ <c>empty-trash</c> / <c>bulk:{id}</c>，行操作把 ID 带在动作里 <c>trash:42</c>）、<c>ids</c>（多个）、<c>returnUrl</c>、防伪令牌。
/// 对象级授权逐条判定，没权限的算失败、不中断。
/// </summary>
public static class AdminActionEndpoints
{
    /// <summary>内容动作的地址。</summary>
    public const string ContentPath = "/admin/_actions/content";

    /// <summary>仪表盘「快速草稿」的地址（照 WordPress index.php 的 quick-press）：字段 <c>type</c>、<c>title</c>、<c>content</c>、防伪令牌，存成当前用户的草稿后回仪表盘。</summary>
    public const string QuickDraftPath = "/admin/_actions/quick-draft";

    /// <summary>常规设置中自定义日期与时间格式的只读预览。</summary>
    public const string FormatPreviewPath = "/admin/settings/format-preview";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(ContentPath, ContentAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(QuickDraftPath, QuickDraftAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapGet(FormatPreviewPath, FormatPreviewAsync).ExcludeFromDescription();
    }

    private static async Task<IResult> FormatPreviewAsync(HttpContext http, ICapabilityChecker checker, AdminClock clock, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return Results.Unauthorized();
        }

        if (!await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        http.Response.Headers.CacheControl = "no-store";
        var format = http.Request.Query["format"].ToString().Trim();
        return format.Length <= 100 && AdminClock.IsValidFormat(format)
            ? Results.Text(clock.Write(clock.Now, format), "text/plain")
            : Results.BadRequest();
    }

    private static async Task ContentAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        IContentAuthorizer authorizer,
        ICapabilityChecker checker,
        IAdminListRegistry lists,
        ContentEditService edit,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var typeName = form["type"].ToString();
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? (ContentTypeNames.IsValid(typeName) ? AdminPaths.ContentList(typeName) : AdminPaths.Root);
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

        if (types.Find(typeName) is not { } type)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // 行操作按钮（trash:42）与顶上的批量下拉同名：两个都会提交，行操作优先，其次最后一个非空的
        var actions = form["action"].Where(static v => !string.IsNullOrEmpty(v)).Select(static v => v!).ToList();
        var action = actions.LastOrDefault(static v => v.Contains(':', StringComparison.Ordinal) && !v.StartsWith("bulk:", StringComparison.Ordinal)) ?? actions.LastOrDefault() ?? "";
        if (action == ContentListService.Actions.EmptyTrash)
        {
            await EmptyTrashAsync(http, type, returnUrl, contents, authorizer, translator, cancellationToken);
            return;
        }

        var ids = new List<long>();
        var colon = action.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && !action.StartsWith("bulk:", StringComparison.Ordinal))
        {
            // 行操作：trash:42
            if (long.TryParse(action[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var single))
            {
                ids.Add(single);
            }

            action = action[..colon];
        }
        else
        {
            foreach (var raw in form["ids"])
            {
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action.StartsWith("bulk:", StringComparison.Ordinal))
        {
            returnUrl = await RunPluginBulkAsync(http, type, action["bulk:".Length..], ids, lists, checker, translator, cancellationToken) ?? returnUrl;
        }
        else if (action == ContentListService.Actions.Edit)
        {
            // 批量编辑（WordPress bulk_edit_posts）：做完回列表，标题下「N 篇文章已更新。」
            var (succeeded, failed) = await edit.BulkEditAsync(type, ids, form, http.User, cancellationToken);
            if (failed > 0)
            {
                AdminFlash.Set(http.Response, succeeded == 0 ? "error" : "warning", succeeded == 0 ? translator["AdminAction.NothingWasUpdatedNoPermissionOrItNoLongerExists"].Value : translator["AdminAction.ItemsWereNotUpdatedNoPermissionOrTheyNoLonger", failed].Value);
            }

            returnUrl = WithNotice(returnUrl, ("updated", succeeded), null);
        }
        else
        {
            returnUrl = await RunCoreAsync(http, type, action, ids, returnUrl, contents, authorizer, translator, cancellationToken);
        }

        http.Response.Redirect(returnUrl);
    }

    /// <summary>做完之后回列表的地址：带上结果参数（同 WordPress 的 trashed / untrashed / deleted / updated，移到回收站的再带 ids 给「撤销」）。数为 0 不带。</summary>
    private static string WithNotice(string returnUrl, (string Key, int Count) notice, IReadOnlyList<long>? ids)
    {
        if (notice.Count <= 0)
        {
            return returnUrl;
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal) { [notice.Key] = notice.Count.ToString(CultureInfo.InvariantCulture) };
        if (ids is { Count: > 0 })
        {
            values["ids"] = string.Join(',', ids.Select(static id => id.ToString(CultureInfo.InvariantCulture)));
        }

        return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(returnUrl, values);
    }

    /// <summary>清空回收站（WordPress 的 delete_all）：本类型回收站里当前用户能删的全部永久删除，回来带 deleted=N。</summary>
    private static async Task EmptyTrashAsync(HttpContext http, ContentTypeDefinition type, string returnUrl, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var deleted = 0;
        var failed = 0;
        for (var round = 0; round < 50; round++)
        {
            var page = await contents.QueryAsync(new ContentQuery { Types = [type.Name], Statuses = [ContentStatus.Trashed], PageSize = 100, NoCache = true }, cancellationToken);
            var removable = new List<Content>();
            foreach (var content in page.Items)
            {
                if (await authorizer.CanAsync(http.User, ContentOperation.Delete, content, cancellationToken))
                {
                    removable.Add(content);
                }
            }

            if (removable.Count == 0)
            {
                failed = page.Items.Count;
                break;
            }

            foreach (var content in removable)
            {
                if (await contents.DeleteAsync(content.Id, cancellationToken))
                {
                    deleted++;
                }
                else
                {
                    failed++;
                }
            }
        }

        if (deleted == 0)
        {
            AdminFlash.Error(http.Response, failed > 0 ? translator["AdminAction.YouDoNotHavePermissionToDeleteAnyOfThe"].Value : translator["AdminAction.TheTrashIsAlreadyEmpty"].Value);
        }

        http.Response.Redirect(WithNotice(ListQuery.Parse(returnUrl).Without(["page"]), ("deleted", deleted), null));
    }

    private static async Task QuickDraftAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        ICapabilityChecker checker,
        DashboardService dashboard,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        // 脚本提交（WordPress dashboard.js 的 quickPressLoad）：不整页回来，回 JSON 让小工具就地换掉提示与「您最近的草稿」
        var ajax = form["ajax"].ToString() == "1";
        var (ok, message, type) = await SaveQuickDraftAsync(http, form, antiforgery, types, contents, checker, translator, cancellationToken);
        if (ajax)
        {
            IReadOnlyList<DashboardDraft> drafts = type is null ? [] : await dashboard.DraftsAsync(type.Name, cancellationToken);
            http.Response.Headers.CacheControl = "no-store";
            await http.Response.WriteAsJsonAsync(
                new QuickDraftResponse { Ok = ok, Message = message, Drafts = [.. drafts.Select(static d => new QuickDraftItem(d.Title, d.EditUrl, d.Date, d.At.ToString("O", CultureInfo.InvariantCulture), d.Excerpt))] },
                DashboardJsonContext.Default.QuickDraftResponse,
                cancellationToken: cancellationToken);
            return;
        }

        AdminFlash.Set(http.Response, ok ? "success" : "error", message);
        http.Response.Redirect(AdminPaths.Root);
    }

    /// <summary>存快速草稿；提示文字照 WordPress post.php 的 post-quickdraft-save。</summary>
    private static async Task<(bool Ok, string Message, ContentTypeDefinition? Type)> SaveQuickDraftAsync(
        HttpContext http,
        IFormCollection form,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        ICapabilityChecker checker,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return (false, translator["Dashboard.ThisFormCannotBeSubmittedPleaseReloadThePageAnd"].Value, null);
        }

        if (types.Find(form["type"].ToString()) is not { ShowInAdmin: true } type
            || !await checker.HasAsync(http.User, Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Create), cancellationToken))
        {
            return (false, translator["AdminAction.YouDoNotHavePermissionToCreateDrafts"].Value, null);
        }

        var title = form["title"].ToString().Trim();
        var text = form["content"].ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        if (title.Length == 0 && string.IsNullOrWhiteSpace(text))
        {
            return (false, translator["AdminAction.ADraftPostCannotBeCreatedWithAnEmptyTitle"].Value, type);
        }

        try
        {
            var result = await contents.SaveAsync(
                new ContentDraft(type.Name) { Title = title, Body = NetPress.Blocks.BlockTree.FromText(text), Status = ContentStatus.Draft, AuthorId = http.User.GetUserId() },
                cancellationToken);
            return result.Vetoed
                ? (false, result.Messages.Count > 0 ? string.Join(translator["Punctuation.Semicolon"].Value, result.Messages) : translator["AdminAction.TheDraftWasNotSaved"].Value, type)
                : (true, translator["AdminAction.DraftCreated"].Value, type);
        }
        catch (ContentException exception)
        {
            return (false, exception.Message, type);
        }
    }

    /// <summary>核心动作；成功的条数写进回列表的地址（标题下出提示），有失败的另用闪存说。</summary>
    private static async Task<string> RunCoreAsync(HttpContext http, ContentTypeDefinition type, string action, List<long> ids, string returnUrl, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var (operation, status, verb, notice) = action switch
        {
            ContentListService.Actions.Trash => (ContentOperation.Delete, ContentStatus.Trashed, translator["AdminAction.MoveToTrash"].Value, "trashed"),
            ContentListService.Actions.Restore => (ContentOperation.Edit, ContentStatus.Draft, translator["DiagnosticsPage.Restore"].Value, "untrashed"),
            ContentListService.Actions.Publish => (ContentOperation.Publish, ContentStatus.Published, translator["Content.Publish"].Value, "updated"),
            ContentListService.Actions.Delete => (ContentOperation.Delete, (string?)null, translator["AdminAction.DeletePermanently"].Value, "deleted"),
            _ => (ContentOperation.Edit, (string?)"?", "?", ""),
        };
        if (verb == "?")
        {
            AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
            return returnUrl;
        }

        var succeeded = 0;
        var failed = 0;
        var done = new List<long>();
        var sitePageDirectory = type.Name == "page" && returnUrl.Split('?', 2)[0] == AdminPaths.SiteEditorPages;
        foreach (var id in ids)
        {
            var content = await contents.GetAsync(id, cancellationToken);
            if (content is null || content.Type != type.Name || !await authorizer.CanAsync(http.User, operation, content, cancellationToken))
            {
                failed++;
                continue;
            }

            // 目录中的恢复和永久删除仅处理当前回收站项目。
            if (sitePageDirectory && (action is ContentListService.Actions.Restore or ContentListService.Actions.Delete) != (content.Status == ContentStatus.Trashed))
            {
                failed++;
                continue;
            }

            try
            {
                if (status is null)
                {
                    var removed = sitePageDirectory && contents is IVersionedContentDeletion versioned
                        ? await versioned.DeleteVersionAsync(id, content.Version, cancellationToken)
                        : await contents.DeleteAsync(id, cancellationToken);
                    if (removed)
                    {
                        succeeded++;
                    }
                    else
                    {
                        failed++;
                    }

                    continue;
                }

                if (content.Status == status)
                {
                    succeeded++;
                    done.Add(id);
                    continue;
                }

                var result = await contents.SaveAsync(content.ToDraft() with { Status = status, Version = content.Version }, cancellationToken);
                if (result.Vetoed)
                {
                    failed++;
                }
                else
                {
                    succeeded++;
                    done.Add(id);
                }
            }
            catch (ContentException)
            {
                failed++;
            }
        }

        if (failed > 0)
        {
            Report(http, verb, succeeded, failed, translator);
        }

        return WithNotice(returnUrl, (notice, succeeded), status == ContentStatus.Trashed ? done : null);
    }

    private static async Task<string?> RunPluginBulkAsync(HttpContext http, ContentTypeDefinition type, string actionId, List<long> ids, IAdminListRegistry lists, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var action = lists.Find(type.Name)?.BulkActions.FirstOrDefault(a => a.Id == actionId);
        if (action is null)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
            return null;
        }

        if (action.Capability is { } capability && !await checker.HasAsync(http.User, capability, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["AdminAction.YouDoNotHavePermissionToPerformThisAction"].Value);
            return null;
        }

        var result = await action.Handler(new AdminBulkContext(type.Name, ids, http.User, http.RequestServices, cancellationToken));
        if (result.Message is { Length: > 0 } message)
        {
            AdminFlash.Set(http.Response, result.Failed > 0 ? "warning" : "success", message);
        }
        else
        {
            Report(http, http.RequestServices.GetRequiredService<AdminContext>().Localize(action.PluginId, action.Label), result.Succeeded, result.Failed, translator);
        }

        var destination = AdminPaths.Local(result.RedirectPath);
        return result.Succeeded > 0 && destination is not null && destination.StartsWith(AdminPaths.Root + "/", StringComparison.Ordinal)
            && !destination.Contains('\\') && !destination.Any(char.IsControl) ? destination : null;
    }

    private static void Report(HttpContext http, string verb, int succeeded, int failed, IStringLocalizer translator)
    {
        if (succeeded == 0)
        {
            AdminFlash.Error(http.Response, failed == 1 ? translator["AdminAction.YouDoNotHavePermissionToThisItem", verb].Value : translator["AdminAction.NoneOfTheItemsWereNoPermissionOrTheyNo", failed, verb].Value);
        }
        else if (failed == 0)
        {
            AdminFlash.Success(http.Response, succeeded == 1 ? translator["AdminAction.Label", verb].Value : translator["AdminAction.Items", verb, succeeded].Value);
        }
        else
        {
            AdminFlash.Set(http.Response, "warning", translator["AdminAction.ItemsItemsFailedOrWereNotPermitted", verb, succeeded, failed].Value);
        }
    }
}
