using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using Microsoft.Net.Http.Headers;
using NetPress.Api.Models;
using NetPress.Audit;
using NetPress.Contents;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/admin/export</c>（<c>site:export</c>）与 <c>/api/v1/admin/import</c>（<c>site:import</c>）：WXR 导出下载、导入前看一眼、导入。
/// 导出的查询串照 WordPress export.php 表单的字段名（<c>content</c>、<c>cat</c>、<c>post_author</c>、<c>post_start_date</c>……），后台导出页的表单直接提交到这里。
/// 导入是 multipart：<c>file</c> 为 WXR，<c>fetchAttachments</c>，<c>authors</c> 是 JSON（登录名 → 去向）。成功的导入与导出写审计日志。
/// </summary>
public static class TransferEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/admin/export", ExportAsync)
            .WithTags("管理 · 导入导出")  // i18n: ignore
            .WithName("ExportWxr")
            .WithSummary("导出 WXR（WordPress eXtended RSS 1.2）文件：content=all|post|page|media|{类型}；按类型导时 {content}_author、{content}_start_date / {content}_end_date（yyyy-MM）、{content}_status，文章另有 cat（分类目录 slug）；媒体用 attachment_* 字段")  // i18n: ignore
            .RequireCapability(Capabilities.SiteExport);

        var import = api.MapGroup("/admin/import").WithTags("管理 · 导入导出").RequireCapability(Capabilities.SiteImport);  // i18n: ignore
        import.MapPost("/wxr/inspect", InspectAsync)
            .WithName("InspectWxr")
            .WithSummary("只读不写：WXR 文件里的作者与各类条数（multipart/form-data：file）；不是 WXR 时 422")  // i18n: ignore
            .DisableAntiforgery()
            .WithPackageUploadLimit()
            .MarkLongOperation();
        import.MapPost("/wxr", ImportAsync)
            .WithName("ImportWxr")
            .WithSummary("导入 WXR（multipart/form-data：file、fetchAttachments、authors 为 JSON {登录名: {existingUserId | createUserName}}）：作者对不上的归给当前用户；回各类条数与问题清单；不是 WXR 时 422")  // i18n: ignore
            .DisableAntiforgery()
            .WithPackageUploadLimit()
            .MarkLongOperation();
    }

    private static Task<IResult> ExportAsync(HttpContext http, [FromServices] IWxrExporter? exporter, IContentTypeRegistry types, ISiteInfo site, TimeProvider time, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (exporter is null)
        {
            return Task.FromResult(NotInstalled(translator));
        }

        var query = http.Request.Query;
        var content = ContentEndpoints.Value(query["content"]) ?? WxrExportOptions.All;
        if (content == "attachment")
        {
            content = "media";
        }

        // WordPress 的表单按类型给字段前缀（post_author / page_author / attachment_start_date）；通用的 author / start / end / status / category 也认
        var prefix = content == "media" ? "attachment" : content;
        var options = new WxrExportOptions
        {
            Content = content,
            AuthorId = ContentEndpoints.Long(query[prefix + "_author"]) ?? ContentEndpoints.Long(query["author"]),
            From = Month(query[prefix + "_start_date"]) ?? Month(query["start"]),
            To = Month(query[prefix + "_end_date"]) ?? Month(query["end"]),
            Status = ContentEndpoints.Value(query[prefix + "_status"]) ?? ContentEndpoints.Value(query["status"]),
            Category = content == "post" ? ContentEndpoints.Value(query["cat"]) ?? ContentEndpoints.Value(query["category"]) : null,
        };
        if (options.Status is { } status && !ContentStatus.All.Contains(status, StringComparer.Ordinal))
        {
            return Task.FromResult(Problems.BadRequest("Transfer.UnknownStatus", status));
        }

        // 写响应头前完成类型校验，确保未注册内容类型仍回 400 而不是半截 XML。
        if (!options.IsAll && types.Find(options.Content) is null)
        {
            return Task.FromResult(Problems.BadRequest("BlockPreviewContext.ContentTypeIsNotRegistered", options.Content));
        }

        // 文件名照 WordPress：{站点名}.WordPress.{日期}.xml
        var siteName = site.Current.Name;
        var stem = string.Concat(siteName.ToLowerInvariant().Where(static c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        var fileName = $"{(stem.Length == 0 ? "netpress" : stem)}.WordPress.{time.GetUtcNow():yyyy-MM-dd}.xml";
        return Task.FromResult<IResult>(new StreamingWxrResult(exporter, options, content, siteName, fileName, translator, cancellationToken));
    }

    private sealed class StreamingWxrResult(
        IWxrExporter exporter,
        WxrExportOptions options,
        string content,
        string siteName,
        string fileName,
        IStringLocalizer translator,
        CancellationToken cancellationToken) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(fileName);
            http.Response.ContentType = "application/xml; charset=utf-8";
            http.Response.Headers.ContentDisposition = disposition.ToString();
            LongOperationHeaders.Mark(http.Response);

            var count = await exporter.ExportAsync(http.Response.Body, options, cancellationToken).ConfigureAwait(false);
            await PackageAudit.WriteAsync(http, new AuditEntryDraft
            {
                Action = AuditActions.Export,
                ObjectType = AuditObjectTypes.Site,
                ObjectTitle = siteName,
                Summary = translator["Transfer.ExportedWXRContentItemsScope", count, content],
                Details = PackageAudit.Details(("content", content), ("count", count.ToString(CultureInfo.InvariantCulture))),
            }).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> InspectAsync(IFormFile file, [FromServices] IWxrImporter? importer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (importer is null)
        {
            return NotInstalled(translator);
        }

        try
        {
            await using var stream = file.OpenReadStream();
            var inspection = await importer.InspectAsync(stream, cancellationToken);
            return Results.Ok(Describe(inspection));
        }
        catch (WxrFormatException ex)
        {
            return Problems.Rejected([ex.Message]);
        }
    }

    private static async Task<IResult> ImportAsync(HttpContext http, IFormFile file, [FromForm] bool? fetchAttachments, [FromForm] string? authors, [FromServices] IWxrImporter? importer, ISiteInfo site, ICurrentUser currentUser, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (importer is null)
        {
            return NotInstalled(translator);
        }

        var assignments = new Dictionary<string, WxrAuthorAssignment>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            Dictionary<string, WxrAuthorAssignmentRequest>? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize(authors, ApiJsonContext.Default.DictionaryStringWxrAuthorAssignmentRequest);
            }
            catch (JsonException ex)
            {
                return Problems.BadRequest("Transfer.AuthorsIsNotValidJSON", ex.Message);
            }

            foreach (var (login, assignment) in parsed ?? [])
            {
                assignments[login] = new WxrAuthorAssignment { ExistingUserId = assignment.ExistingUserId, CreateUserName = assignment.CreateUserName };
            }
        }

        WxrImportReport report;
        try
        {
            await using var stream = file.OpenReadStream();
            var allowUnfiltered = await checker.HasAsync(http.User, Capabilities.HtmlUnfiltered, cancellationToken);
            var options = new WxrImportOptions
            {
                Authors = assignments,
                FetchAttachments = fetchAttachments ?? false,
                FallbackAuthorId = currentUser.Id,
                AllowCustomCss = allowUnfiltered,
                AllowUnfilteredHtml = allowUnfiltered,
            };
            report = await importer.ImportAsync(stream, options, cancellationToken);
        }
        catch (WxrFormatException ex)
        {
            return Problems.Rejected([ex.Message]);
        }

        await PackageAudit.WriteAsync(http, new AuditEntryDraft
        {
            Action = AuditActions.Import,
            ObjectType = AuditObjectTypes.Site,
            ObjectTitle = site.Current.Name,
            Summary = translator["Transfer.ImportedWXRContentMediaCommentsTermsUsersSkippedIssues", report.Contents, report.Media, report.Comments, report.Terms, report.Users, report.Skipped, report.Problems.Count],
            Details = PackageAudit.Details(("file", file.FileName), ("fetchAttachments", fetchAttachments == true ? "true" : null)),
        });
        return Results.Ok(new WxrImportResponse(report.Contents, report.Media, report.Comments, report.Terms, report.Users, report.Skipped, report.Problems));
    }

    /// <summary>宿主没接导入导出子系统（<c>AddNetPressTransfer</c>）时的回应。</summary>
    private static IResult NotInstalled(IStringLocalizer translator) => Problems.NotFound("Transfer.TheImportExportSubsystemIsNotInstalledOnThisSite");

    /// <summary>概览 → 响应。</summary>
    /// <param name="inspection">概览。</param>
    /// <returns>响应。</returns>
    internal static WxrInspectionResponse Describe(WxrInspection inspection) =>
        new(inspection.SiteTitle, inspection.SiteUrl, inspection.Version, [.. inspection.Authors.Select(static a => new WxrAuthorResponse(a.Login, a.Email, a.DisplayName))], inspection.Posts, inspection.Pages, inspection.Attachments, inspection.Others, inspection.Comments, inspection.Terms);

    /// <summary><c>yyyy-MM</c>（WordPress 的月份下拉与 <c>&lt;input type="month"&gt;</c> 都是这个写法）→ 那个月的第一天；空或不合法为 <see langword="null"/>。</summary>
    private static DateOnly? Month(Microsoft.Extensions.Primitives.StringValues values)
    {
        var text = ContentEndpoints.Value(values);
        if (text is null || text == "0")
        {
            return null;
        }

        return DateOnly.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? month
            : DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? new DateOnly(day.Year, day.Month, 1) : null;
    }
}
