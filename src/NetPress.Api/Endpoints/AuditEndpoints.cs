using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Primitives;
using NetPress.Api.Models;
using NetPress.Audit;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/admin/audit</c>（<c>site:diagnostics</c>）：审计日志的查询与 CSV 导出（35 P26）。
/// 日志只读——写入由内置模块订阅各子系统的 Action 钩子完成，没有写接口。
/// </summary>
public static class AuditEndpoints
{
    /// <summary>导出文件名。</summary>
    public const string ExportFileName = "audit.csv";

    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var audit = api.MapGroup("/admin/audit").WithTags("管理 · 审计").RequireCapability(Capabilities.SiteDiagnostics);  // i18n: ignore
        audit.MapGet("/", ListAsync).WithName("ListAuditLog").WithSummary("审计日志：from、to、user（0 = 系统）、objectType（写前缀含子类型）、action、q、page、pageSize");  // i18n: ignore

        var export = api.MapGroup("/admin/audit.csv").WithTags("管理 · 审计").RequireCapability(Capabilities.SiteDiagnostics);  // i18n: ignore
        export.MapGet("/", ExportAsync).WithName("ExportAuditLog").WithSummary($"同样的筛选，导出 CSV（UTF-8 带 BOM，最多 {AuditQuery.ExportLimit} 行）").MarkLongOperation();  // i18n: ignore
    }

    /// <summary>从查询串读筛选条件（不含分页）。</summary>
    /// <param name="http">请求。</param>
    /// <returns>查询。</returns>
    public static AuditQuery ReadFilters(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var q = http.Request.Query;
        return new AuditQuery
        {
            From = ReadTime(q["from"], endOfDay: false),
            To = ReadTime(q["to"], endOfDay: true),
            UserId = long.TryParse(Value(q["user"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId) ? userId : null,
            ObjectType = Value(q["objectType"]),
            Action = Value(q["action"]),
            Search = Value(q["q"]),
        };
    }

    /// <summary>把一页记录写成 CSV（UTF-8 带 BOM，表头中文）。</summary>
    /// <param name="entries">记录。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>文件内容。</returns>
    public static byte[] ToCsv(IReadOnlyList<AuditEntry> entries, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var text = new StringBuilder();
        text.Append(translator["Audit.TimeUserIDUserActionObjectTypeObjectIDObject"]);
        foreach (var entry in entries)
        {
            Cell(text, entry.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',');
            Cell(text, entry.UserId?.ToString(CultureInfo.InvariantCulture)).Append(',');
            Cell(text, entry.UserName).Append(',');
            Cell(text, entry.Action).Append(',');
            Cell(text, entry.ObjectType).Append(',');
            Cell(text, entry.ObjectId).Append(',');
            Cell(text, entry.ObjectTitle).Append(',');
            Cell(text, entry.Summary).Append(',');
            Cell(text, entry.Ip).Append(',');
            Cell(text, entry.Details?.GetRawText()).Append('\n');
        }

        // Excel 要 BOM 才认 UTF-8
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static async Task<IResult> ListAsync(HttpContext http, IAuditLog audit, ApiOptions options, CancellationToken cancellationToken)
    {
        var (page, size) = Paging.Read(http, AuditQuery.DefaultPageSize, options.MaxPageSize);
        var result = await audit.QueryAsync(ReadFilters(http).Paged(page, size), cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<AuditEntryResponse>([.. result.Items.Select(ToResponse)], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> ExportAsync(HttpContext http, IAuditLog audit, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var result = await audit.QueryAsync(ReadFilters(http) with { Page = 1, PageSize = AuditQuery.ExportLimit }, cancellationToken);
        return Results.File(ToCsv(result.Items, translator), "text/csv; charset=utf-8", ExportFileName);
    }

    private static AuditEntryResponse ToResponse(AuditEntry entry) =>
        new(entry.Id, entry.At, entry.UserId, entry.UserName, entry.Action, entry.ObjectType, entry.ObjectId, entry.ObjectTitle, entry.Summary, entry.Details, entry.Ip);

    private static string? Value(StringValues values) => values.Count > 0 && !string.IsNullOrWhiteSpace(values[^1]) ? values[^1]!.Trim() : null;

    /// <summary>读时间参数：带时区的时刻原样用；只写日期（<c>2026-10-17</c>）按 UTC 当天算，<paramref name="endOfDay"/> 时取当天末尾。</summary>
    private static DateTimeOffset? ReadTime(StringValues values, bool endOfDay)
    {
        if (Value(values) is not { } text)
        {
            return null;
        }

        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return endOfDay ? start.AddDays(1).AddTicks(-1) : start;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) ? parsed : null;
    }

    private static StringBuilder Cell(StringBuilder text, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return text;
        }

        // CSV：一律加引号，内部引号翻倍；换行与制表符压成空格，免得一行记录断成两行
        text.Append('"');
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text.Append('\'');
        }
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    text.Append("\"\"");
                    break;
                case '\r' or '\n' or '\t':
                    text.Append(' ');
                    break;
                default:
                    text.Append(c);
                    break;
            }
        }

        return text.Append('"');
    }
}
