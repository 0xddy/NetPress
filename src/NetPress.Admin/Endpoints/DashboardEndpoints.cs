using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 仪表盘（WordPress index.php）的脚本动作，都要防伪令牌：
/// <list type="bullet">
/// <item><c>POST /admin/_actions/dashboard</c>：小工具排布（WordPress 的 <c>meta-box-order</c> 与 <c>closed-postboxes</c>），字段 <c>1</c>–<c>4</c>（各列的键，逗号分隔）、<c>closed</c>；
/// 写 cookie <c>np_dashboard</c> 后回 204（没有脚本时这些按钮不出现）。</item>
/// <item><c>POST /admin/_actions/dashboard/comment</c>：「动态」里近期评论的行操作（WordPress 的 <c>dim-comment</c> / <c>delete-comment</c>），
/// 字段 <c>action</c>（<c>approve</c> / <c>pending</c> / <c>spam</c> / <c>trash</c> / <c>restore</c>）、<c>id</c>、<c>restore</c> 的 <c>status</c>（撤销时回到的状态），
/// 回 JSON：新状态与各视图的条数（页面就地更新计数）。没有脚本时行操作照旧提交到评论动作端点。</item>
/// </list>
/// </summary>
public static class DashboardEndpoints
{
    /// <summary>排布的地址。</summary>
    public const string LayoutPath = "/admin/_actions/dashboard";

    /// <summary>近期评论行操作的地址。</summary>
    public const string CommentPath = "/admin/_actions/dashboard/comment";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(LayoutPath, LayoutAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(CommentPath, CommentAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task LayoutAsync(HttpContext http, IAntiforgery antiforgery, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!await ValidAsync(http, antiforgery, translator))
        {
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var columns = new List<IReadOnlyList<string>>(DashboardLayout.ColumnCount);
        for (var i = 1; i <= DashboardLayout.ColumnCount; i++)
        {
            columns.Add(form[i.ToString(CultureInfo.InvariantCulture)].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        DashboardLayout.Arrange(columns, form["closed"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Write(http.Response);
        http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static async Task CommentAsync(HttpContext http, IAntiforgery antiforgery, ICapabilityChecker checker, IServiceProvider services, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!await ValidAsync(http, antiforgery, translator))
        {
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken) || services.GetService(typeof(ICommentStore)) is not ICommentStore comments)
        {
            await WriteAsync(http, StatusCodes.Status403Forbidden, new DashboardCommentResponse { Error = translator["Dashboard.SorryYouAreNotAllowedToManageComments"].Value }, cancellationToken);
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        if (!long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, new DashboardCommentResponse { Error = translator["Dashboard.InvalidCommentID"].Value }, cancellationToken);
            return;
        }

        var status = form["action"].ToString() switch
        {
            CommentListService.Actions.Approve => CommentStatus.Approved,
            CommentListService.Actions.Pending => CommentStatus.Pending,
            CommentListService.Actions.Spam => CommentStatus.Spam,
            CommentListService.Actions.Trash => CommentStatus.Trashed,
            // 撤销（WordPress 的 untrash / unspam）：回到操作之前的状态，只认待审与已批准
            "restore" when form["status"].ToString() is CommentStatus.Approved or CommentStatus.Pending => form["status"].ToString(),
            _ => null,
        };
        if (status is null)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, new DashboardCommentResponse { Error = translator["AccountAction.UnrecognizedAction"].Value }, cancellationToken);
            return;
        }

        try
        {
            var comment = await comments.SetStatusWithOriginAsync(id, status, CommentChangeOrigin.Manual, cancellationToken);
            await WriteAsync(http, StatusCodes.Status200OK, new DashboardCommentResponse { Status = comment.Status, Counts = await CountsAsync(comments, cancellationToken) }, cancellationToken);
        }
        catch (ContentException)
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, new DashboardCommentResponse { Error = translator["CommentAction.ThisCommentNoLongerExists"].Value }, cancellationToken);
        }
    }

    /// <summary>近期评论下面视图链接的条数（同 <see cref="DashboardService"/>：「全部」不含回收站）。</summary>
    private static async Task<DashboardCommentCounts> CountsAsync(ICommentStore comments, CancellationToken cancellationToken)
    {
        async Task<int> CountAsync(string status) => (await comments.QueryAsync(new CommentQuery { Statuses = [status], PageSize = 1 }, cancellationToken)).Total;
        var pending = await CountAsync(CommentStatus.Pending);
        var approved = await CountAsync(CommentStatus.Approved);
        var spam = await CountAsync(CommentStatus.Spam);
        var trashed = await CountAsync(CommentStatus.Trashed);
        return new DashboardCommentCounts(pending + approved + spam, pending, approved, spam, trashed);
    }

    private static async Task<bool> ValidAsync(HttpContext http, IAntiforgery antiforgery, IStringLocalizer translator)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return false;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, new DashboardCommentResponse { Error = translator["Dashboard.TheFormHasExpiredPleaseRefreshThePageAndTry"].Value }, http.RequestAborted);
            return false;
        }
    }

    private static Task WriteAsync(HttpContext http, int status, DashboardCommentResponse body, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, DashboardJsonContext.Default.DashboardCommentResponse, cancellationToken: cancellationToken);
    }
}

/// <summary>近期评论行操作的响应。</summary>
public sealed record DashboardCommentResponse
{
    /// <summary>改后的状态；出错为 <see langword="null"/>。</summary>
    public string? Status { get; init; }

    /// <summary>各视图的条数；出错为 <see langword="null"/>。</summary>
    public DashboardCommentCounts? Counts { get; init; }

    /// <summary>没做成的原因。</summary>
    public string? Error { get; init; }
}

/// <summary>评论各视图的条数（键同评论列表的 <c>status</c> 参数，「全部」是 <c>all</c>）。</summary>
/// <param name="All">全部（不含回收站）。</param>
/// <param name="Pending">待审。</param>
/// <param name="Approved">已批准。</param>
/// <param name="Spam">垃圾。</param>
/// <param name="Trashed">回收站。</param>
public sealed record DashboardCommentCounts(int All, int Pending, int Approved, int Spam, int Trashed);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DashboardCommentResponse))]
[JsonSerializable(typeof(QuickDraftResponse))]
internal sealed partial class DashboardJsonContext : JsonSerializerContext;

/// <summary>「快速草稿」脚本提交的响应（WordPress 是整块小工具的 HTML；这里给提示与「您最近的草稿」，页面就地换掉）。</summary>
public sealed record QuickDraftResponse
{
    /// <summary>提示：成功「草稿创建成功。」，失败给原因。</summary>
    public required string Message { get; init; }

    /// <summary>成功为 <see langword="true"/>。</summary>
    public bool Ok { get; init; }

    /// <summary>当前用户最近的草稿（新的在前）。</summary>
    public IReadOnlyList<QuickDraftItem> Drafts { get; init; } = [];
}

/// <summary>「您最近的草稿」的一条。</summary>
/// <param name="Title">标题。</param>
/// <param name="EditUrl">编辑地址。</param>
/// <param name="Date">日期文字。</param>
/// <param name="At">更新时间（ISO 8601）。</param>
/// <param name="Excerpt">正文开头；没有为 <see langword="null"/>。</param>
public sealed record QuickDraftItem(string Title, string EditUrl, string Date, string At, string? Excerpt);
