using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Jobs;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 任务队列页（35 P24）的表单动作：<c>POST /admin/_actions/jobs</c>，做完写闪存 cookie、302 回来。整页要 <c>site:diagnostics</c>。
/// 字段：<c>action</c>（<c>run</c> 手动跑一轮 / <c>enqueue</c> 入队 / <c>retry:{id}</c> / <c>delete:{id}</c>；批量操作是 <c>retry</c> / <c>delete</c> + 多个 <c>ids</c>）、
/// 入队还要 <c>type</c>（下拉，选「其它…」时为空）、<c>customType</c>（自定义类型名）、<c>payload</c>（JSON 文本）、
/// <c>runAt</c>（<c>datetime-local</c>，站点时区，留空立即执行）、<c>uniqueKey</c>；<c>returnUrl</c>、防伪令牌。
/// 入队没通过（类型没登记、JSON 不合法、负载类型不匹配）把原因与填过的值拼回 <c>?enqueue=1</c> 的地址，页面原样回填。
/// </summary>
public static class JobActionEndpoints
{
    /// <summary>任务动作的地址。</summary>
    public const string JobsPath = "/admin/_actions/jobs";

    /// <summary>任务队列页的地址（动作做完回这里）。</summary>
    public const string ListPath = AdminPaths.Jobs;

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(JobsPath, JobsAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task JobsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IJobQueue queue,
        IJobRunner runner,
        ICapabilityChecker checker,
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
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? ListPath;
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

        if (!await checker.HasAsync(http.User, Capabilities.SiteDiagnostics, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["JobAction.YouDoNotHavePermissionToManageTheJobQueue"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        // 行操作按钮与「批量操作」下拉都叫 action（都挂在同一张隐藏表单上）：按钮带着 ID，优先认它；其次是下拉里选的
        var actions = form["action"].Where(static v => !string.IsNullOrEmpty(v)).Select(static v => v!).ToList();
        var action = actions.FirstOrDefault(static v => v.Contains(':', StringComparison.Ordinal)) ?? actions.FirstOrDefault() ?? "";
        if (action is "retry" or "delete")
        {
            await BulkAsync(http, queue, action, form["ids"], translator, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action == "run")
        {
            await RunAsync(http, queue, runner, translator, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action == "enqueue")
        {
            http.Response.Redirect(await EnqueueAsync(http, queue, clock, form, returnUrl, translator, cancellationToken));
            return;
        }

        if (action.StartsWith("retry:", StringComparison.Ordinal) && long.TryParse(action["retry:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var retryId))
        {
            await RetryAsync(http, queue, retryId, translator, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action.StartsWith("delete:", StringComparison.Ordinal) && long.TryParse(action["delete:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var deleteId))
        {
            await DeleteAsync(http, queue, deleteId, translator, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
        http.Response.Redirect(returnUrl);
    }

    private static async Task RunAsync(HttpContext http, IJobQueue queue, IJobRunner runner, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var scheduled = await runner.ScheduleDueAsync(cancellationToken);
        var executed = await runner.RunPendingAsync(cancellationToken: cancellationToken);
        var counts = await queue.CountsAsync(cancellationToken);
        var pending = counts.GetValueOrDefault(JobStatus.Pending);
        var running = counts.GetValueOrDefault(JobStatus.Running);
        var succeeded = counts.GetValueOrDefault(JobStatus.Succeeded);
        var failed = counts.GetValueOrDefault(JobStatus.Failed);
        var dead = counts.GetValueOrDefault(JobStatus.Dead);
        var text = translator["JobAction.EnqueuedRanPendingRunningSucceededFailed", scheduled, executed, pending, running, succeeded, failed].Value
            + (dead > 0 ? translator["JobAction.DeadLetters", dead].Value : "");
        AdminFlash.Success(http.Response, text);
    }

    private static async Task<string> EnqueueAsync(HttpContext http, IJobQueue queue, AdminClock clock, IFormCollection form, string returnUrl, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var selectedType = form["type"].ToString().Trim();
        var customType = form["customType"].ToString().Trim();
        var type = selectedType.Length > 0 ? selectedType : customType;
        var payloadRaw = form["payload"].ToString();
        if (string.IsNullOrWhiteSpace(payloadRaw))
        {
            payloadRaw = "{}";
        }

        var runAtRaw = form["runAt"].ToString().Trim();
        var uniqueKeyRaw = form["uniqueKey"].ToString().Trim();

        var errors = new List<string>();
        if (type.Length == 0)
        {
            errors.Add(translator["JobAction.PleaseSelectOrEnterAJobType"].Value);
        }

        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(payloadRaw);
        }
        catch (JsonException ex)
        {
            errors.Add(translator["JobAction.ThePayloadIsNotValidJSON", ex.Message].Value);
        }

        DateTimeOffset? runAt = null;
        if (runAtRaw.Length > 0)
        {
            if (DateTime.TryParseExact(runAtRaw, AdminClock.LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                runAt = new DateTimeOffset(parsed, clock.Zone.GetUtcOffset(parsed));
            }
            else
            {
                errors.Add(translator["JobAction.TheScheduledTimeFormatIsInvalid"].Value);
            }
        }

        if (errors.Count > 0)
        {
            document?.Dispose();
            return Failed(returnUrl, selectedType, customType, payloadRaw, runAtRaw, uniqueKeyRaw, errors);
        }

        using (document)
        {
            try
            {
                var job = await queue.EnqueueJsonAsync(type, document!.RootElement, new JobEnqueueOptions { RunAt = runAt, UniqueKey = uniqueKeyRaw.Length > 0 ? uniqueKeyRaw : null }, cancellationToken);
                AdminFlash.Success(http.Response, translator["JobAction.Enqueued", type, job.Id].Value);
                return returnUrl;
            }
            catch (ArgumentException ex)
            {
                return Failed(returnUrl, selectedType, customType, payloadRaw, runAtRaw, uniqueKeyRaw, [ex.Message]);
            }
        }
    }

    private static async Task RetryAsync(HttpContext http, IJobQueue queue, long id, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var job = await queue.RetryAsync(id, cancellationToken);
        if (job is null)
        {
            AdminFlash.Error(http.Response, translator["JobAction.ThisJobNoLongerExists"].Value);
            return;
        }

        AdminFlash.Success(http.Response, translator["JobAction.ReQueued", id].Value);
    }

    /// <summary>批量重试 / 删除（edit.php 的批量操作）：逐个做，能做的算成功，不能做的（不是失败或死信、正在执行、已不存在）算跳过。</summary>
    private static async Task BulkAsync(HttpContext http, IJobQueue queue, string action, Microsoft.Extensions.Primitives.StringValues raw, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var ids = raw.Select(static v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(static id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            return;
        }

        var done = 0;
        foreach (var id in ids)
        {
            var ok = action == "retry"
                ? await queue.GetAsync(id, cancellationToken) is { Status: JobStatus.Failed or JobStatus.Dead } && await queue.RetryAsync(id, cancellationToken) is not null
                : await queue.DeleteAsync(id, cancellationToken);
            if (ok)
            {
                done++;
            }
        }

        var retry = action == "retry";
        if (done == 0)
        {
            AdminFlash.Error(http.Response, retry ? translator["JobAction.NoneOfTheSelectedJobsCanBeRetriedOnlyFailed"].Value : translator["JobAction.NoneOfTheSelectedJobsWereDeletedTheyAreRunning"].Value);
        }
        else if (done == ids.Count)
        {
            AdminFlash.Success(http.Response, retry ? translator["JobAction.ReQueuedJobs", done].Value : translator["JobAction.DeletedJobs", done].Value);
        }
        else
        {
            AdminFlash.Set(http.Response, "warning", retry
                ? translator["JobAction.ReQueuedJobsSkipped", done, ids.Count - done].Value
                : translator["JobAction.DeletedJobsSkipped", done, ids.Count - done].Value);
        }
    }

    private static async Task DeleteAsync(HttpContext http, IJobQueue queue, long id, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await queue.DeleteAsync(id, cancellationToken))
        {
            AdminFlash.Success(http.Response, translator["JobAction.Deleted", id].Value);
        }
        else
        {
            AdminFlash.Error(http.Response, translator["JobAction.ThisJobDoesNotExistOrItIsRunningAnd"].Value);
        }
    }

    /// <summary>入队没通过：回 <c>?enqueue=1</c> 并把填过的值与原因都带回去，页面原样回填。</summary>
    private static string Failed(string returnUrl, string selectedType, string customType, string payload, string runAtRaw, string uniqueKeyRaw, IReadOnlyList<string> errors)
    {
        var url = With(returnUrl, "enqueue", "1");
        url = With(url, "type", selectedType.Length > 0 ? selectedType : null);
        url = With(url, "customType", customType.Length > 0 ? customType : null);
        url = With(url, "payload", payload);
        url = With(url, "runAt", runAtRaw.Length > 0 ? runAtRaw : null);
        url = With(url, "uniqueKey", uniqueKeyRaw.Length > 0 ? uniqueKeyRaw : null);
        url = With(url, "error", JobListService.Pack(errors));
        return url;
    }

    private static string With(string url, string key, string? value) => ListQuery.Parse(url).With(key, value, resetPage: false);
}
