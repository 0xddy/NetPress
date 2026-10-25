using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 后台静态页的表单动作（35 G2 / P04）：列表页的行操作与批量操作提交到 <c>POST /admin/_actions/content</c>，
/// 做完写闪存 cookie、302 回列表。字段：<c>type</c>、<c>action</c>（<c>trash</c> / <c>restore</c> / <c>delete</c> / <c>publish</c> / <c>bulk:{id}</c>，
/// 行操作把 ID 带在动作里 <c>trash:42</c>）、<c>ids</c>（多个）、<c>returnUrl</c>、防伪令牌。对象级授权逐条判定，没权限的算失败、不中断。
/// </summary>
public static class AdminActionEndpoints
{
    /// <summary>内容动作的地址。</summary>
    public const string ContentPath = "/admin/_actions/content";

    /// <summary>仪表盘「快速草稿」的地址（照 WordPress index.php 的 quick-press）：字段 <c>type</c>、<c>title</c>、<c>content</c>、防伪令牌，存成当前用户的草稿后回仪表盘。</summary>
    public const string QuickDraftPath = "/admin/_actions/quick-draft";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(ContentPath, ContentAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(QuickDraftPath, QuickDraftAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task ContentAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        IContentAuthorizer authorizer,
        ICapabilityChecker checker,
        IAdminListRegistry lists,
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
            AdminFlash.Error(http.Response, "表单已过期，请重试。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (types.Find(typeName) is not { } type)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var action = form["action"].ToString();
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
            AdminFlash.Error(http.Response, "没有选中任何项。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action.StartsWith("bulk:", StringComparison.Ordinal))
        {
            await RunPluginBulkAsync(http, type, action["bulk:".Length..], ids, lists, checker, cancellationToken);
        }
        else
        {
            await RunCoreAsync(http, type, action, ids, contents, authorizer, cancellationToken);
        }

        http.Response.Redirect(returnUrl);
    }

    private static async Task QuickDraftAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        ICapabilityChecker checker,
        DashboardService dashboard,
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
        var (ok, message, type) = await SaveQuickDraftAsync(http, form, antiforgery, types, contents, checker, cancellationToken);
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
        CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return (false, "无法提交此表单，请刷新并重试。", null);
        }

        if (types.Find(form["type"].ToString()) is not { ShowInAdmin: true } type
            || !await checker.HasAsync(http.User, Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Create), cancellationToken))
        {
            return (false, "没有权限新建草稿。", null);
        }

        var title = form["title"].ToString().Trim();
        var text = form["content"].ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        if (title.Length == 0 && string.IsNullOrWhiteSpace(text))
        {
            return (false, "无法创建标题和内容为空的草稿文章。", type);
        }

        try
        {
            var result = await contents.SaveAsync(
                new ContentDraft(type.Name) { Title = title, Body = NetPress.Blocks.BlockTree.FromText(text), Status = ContentStatus.Draft, AuthorId = http.User.GetUserId() },
                cancellationToken);
            return result.Vetoed
                ? (false, result.Messages.Count > 0 ? string.Join("；", result.Messages) : "草稿没有保存。", type)
                : (true, "草稿创建成功。", type);
        }
        catch (ContentException exception)
        {
            return (false, exception.Message, type);
        }
    }

    private static async Task RunCoreAsync(HttpContext http, ContentTypeDefinition type, string action, List<long> ids, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        var (operation, status, verb) = action switch
        {
            ContentListService.Actions.Trash => (ContentOperation.Delete, ContentStatus.Trashed, "移到回收站"),
            ContentListService.Actions.Restore => (ContentOperation.Edit, ContentStatus.Draft, "恢复"),
            ContentListService.Actions.Publish => (ContentOperation.Publish, ContentStatus.Published, "发布"),
            ContentListService.Actions.Delete => (ContentOperation.Delete, (string?)null, "彻底删除"),
            _ => (ContentOperation.Edit, (string?)"?", "?"),
        };
        if (verb == "?")
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            return;
        }

        var succeeded = 0;
        var failed = 0;
        foreach (var id in ids)
        {
            var content = await contents.GetAsync(id, cancellationToken);
            if (content is null || content.Type != type.Name || !await authorizer.CanAsync(http.User, operation, content, cancellationToken))
            {
                failed++;
                continue;
            }

            try
            {
                if (status is null)
                {
                    if (await contents.DeleteAsync(id, cancellationToken))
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
                }
            }
            catch (ContentException)
            {
                failed++;
            }
        }

        Report(http, verb, succeeded, failed);
    }

    private static async Task RunPluginBulkAsync(HttpContext http, ContentTypeDefinition type, string actionId, List<long> ids, IAdminListRegistry lists, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        var action = lists.Find(type.Name)?.BulkActions.FirstOrDefault(a => a.Id == actionId);
        if (action is null)
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            return;
        }

        if (action.Capability is { } capability && !await checker.HasAsync(http.User, capability, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限执行这个操作。");
            return;
        }

        var result = await action.Handler(new AdminBulkContext(type.Name, ids, http.User, http.RequestServices, cancellationToken));
        if (result.Message is { Length: > 0 } message)
        {
            AdminFlash.Set(http.Response, result.Failed > 0 ? "warning" : "success", message);
        }
        else
        {
            Report(http, action.Label, result.Succeeded, result.Failed);
        }
    }

    private static void Report(HttpContext http, string verb, int succeeded, int failed)
    {
        if (succeeded == 0)
        {
            AdminFlash.Error(http.Response, failed == 1 ? $"没有权限{verb}这一项。" : $"{failed} 项都没有{verb}（没有权限或已不存在）。");
        }
        else if (failed == 0)
        {
            AdminFlash.Success(http.Response, succeeded == 1 ? $"已{verb}。" : $"已{verb} {succeeded} 项。");
        }
        else
        {
            AdminFlash.Set(http.Response, "warning", $"已{verb} {succeeded} 项，{failed} 项没有权限或失败。");
        }
    }
}
