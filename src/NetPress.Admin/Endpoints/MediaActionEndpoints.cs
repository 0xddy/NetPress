using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 媒体库页（35 P10）的表单动作：<c>POST /admin/_actions/media</c>，做完写闪存 cookie、302 回 <c>returnUrl</c>。
/// 字段：<c>action</c>（<c>upload</c> / <c>update</c> / <c>delete:{id}</c> / <c>delete</c>）、<c>returnUrl</c>、防伪令牌；
/// <c>delete</c> 是批量永久删除（网格的「批量选择」与列表的批量操作），带若干 <c>ids</c>；
/// <c>upload</c> 是 <c>multipart/form-data</c>（<c>file</c> 可多选，逐个处理，另带 <c>title</c> / <c>alt</c> / <c>caption</c>），
/// <c>update</c> 带 <c>id</c> 与 <c>title</c> / <c>alt</c> / <c>caption</c>。
/// 上传要 <c>media:upload</c>；改与删按这一条媒体的资源授权（作者只能管自己上传的）。
/// </summary>
public static class MediaActionEndpoints
{
    /// <summary>媒体动作的地址。</summary>
    public const string MediaPath = "/admin/_actions/media";

    /// <summary>媒体库的地址（动作做完回这里）。</summary>
    public const string ListPath = AdminPaths.Media;

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(MediaPath, MediaAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task MediaAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!http.Request.HasFormContentType)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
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
            AdminFlash.Error(http.Response, "表单已过期，请重试。");
            http.Response.Redirect(returnUrl);
            return;
        }

        // 列表页上批量下拉与行内按钮同名（都挂在一张表单上）：取最后一个非空的——行内按钮排在批量下拉之后
        var action = form["action"].LastOrDefault(static value => !string.IsNullOrEmpty(value)) ?? "";
        if (action == "upload")
        {
            await UploadAsync(http, form, media, checker, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action == "update")
        {
            await UpdateAsync(http, form, media, contents, authorizer, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action == "delete")
        {
            await DeleteManyAsync(http, form["ids"], media, contents, authorizer, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action.StartsWith("delete:", StringComparison.Ordinal))
        {
            await DeleteAsync(http, action["delete:".Length..], media, contents, authorizer, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        AdminFlash.Error(http.Response, "不认识的操作。");
        http.Response.Redirect(returnUrl);
    }

    private static async Task UploadAsync(
        HttpContext http,
        IFormCollection form,
        IMediaLibrary media,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (!await checker.HasAsync(http.User, Capabilities.MediaUpload, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限上传文件。");
            return;
        }

        var files = form.Files.GetFiles("file");
        if (files.Count == 0)
        {
            AdminFlash.Error(http.Response, "先选要上传的文件。");
            return;
        }

        var title = Text(form["title"].ToString());
        var alt = Text(form["alt"].ToString());
        var caption = Text(form["caption"].ToString());
        var authorId = http.User.GetUserId();
        var saved = 0;
        var failures = new List<string>();
        foreach (var file in files)
        {
            var name = System.IO.Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (file.Length == 0)
            {
                failures.Add(name + "：文件是空的");
                continue;
            }

            // 大小与类型的上限在 MediaOptions 里（NetPress.Media 的选项，后台不引用它），超限由 UploadAsync 退回原因
            await using var stream = file.OpenReadStream();
            var result = await media.UploadAsync(
                new MediaUpload
                {
                    FileName = file.FileName,
                    Content = stream,
                    ContentType = file.ContentType,
                    // 多选时标题只给第一个（其余取文件名），免得几个文件同名
                    Title = saved == 0 && failures.Count == 0 ? title : null,
                    Alt = alt,
                    Caption = caption,
                    AuthorId = authorId,
                },
                cancellationToken);
            if (result.Vetoed)
            {
                failures.Add(name + "：" + (result.Messages.Count > 0 ? string.Join("；", result.Messages) : "没有上传成功"));
                continue;
            }

            saved++;
        }

        if (failures.Count == 0)
        {
            AdminFlash.Success(http.Response, $"已上传 {Count(saved)} 个文件。");
            return;
        }

        if (saved == 0)
        {
            AdminFlash.Error(http.Response, failures.Count == 1 ? failures[0] + "。" : $"{Count(failures.Count)} 个文件没有上传：" + string.Join("；", failures) + "。");
            return;
        }

        AdminFlash.Error(http.Response, $"已上传 {Count(saved)} 个，{Count(failures.Count)} 个失败：" + string.Join("；", failures) + "。");
    }

    private static async Task UpdateAsync(
        HttpContext http,
        IFormCollection form,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        if (!TryId(form["id"].ToString(), out var id))
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            return;
        }

        if (!await AllowedAsync(http, id, ContentOperation.Edit, contents, authorizer, cancellationToken))
        {
            return;
        }

        var title = Text(form["title"].ToString());
        if (title is null)
        {
            AdminFlash.Error(http.Response, "标题不能为空。");
            return;
        }

        try
        {
            // UpdateAsync 把 null 当「不改」，所以清空替代文本 / 说明要传空串
            await media.UpdateAsync(id, title, Text(form["alt"].ToString()) ?? "", Text(form["caption"].ToString()) ?? "", cancellationToken);
            AdminFlash.Success(http.Response, "已保存。");
        }
        catch (ContentException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
        }
    }

    private static async Task DeleteAsync(
        HttpContext http,
        string raw,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        if (!TryId(raw, out var id))
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            return;
        }

        if (!await AllowedAsync(http, id, ContentOperation.Delete, contents, authorizer, cancellationToken))
        {
            return;
        }

        try
        {
            if (await media.DeleteAsync(id, cancellationToken))
            {
                AdminFlash.Success(http.Response, "已删除。");
            }
            else
            {
                AdminFlash.Error(http.Response, "这个文件已不存在。");
            }
        }
        catch (ContentException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
        }
    }

    private static async Task DeleteManyAsync(
        HttpContext http,
        IEnumerable<string?> raw,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var ids = raw.Select(static value => TryId(value, out var id) ? id : 0).Where(static id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            return;
        }

        var deleted = 0;
        var skipped = 0;
        foreach (var id in ids)
        {
            // 逐条按资源授权（作者只能删自己上传的）；不存在或没权限的跳过，最后一起报
            var content = await contents.GetAsync(id, cancellationToken);
            if (content is null || content.Type != MediaContentType.Name || !await authorizer.CanAsync(http.User, ContentOperation.Delete, content, cancellationToken))
            {
                skipped++;
                continue;
            }

            try
            {
                if (await media.DeleteAsync(id, cancellationToken))
                {
                    deleted++;
                }
                else
                {
                    skipped++;
                }
            }
            catch (ContentException)
            {
                skipped++;
            }
        }

        if (skipped == 0)
        {
            AdminFlash.Success(http.Response, $"已永久删除 {Count(deleted)} 个媒体文件。");
            return;
        }

        AdminFlash.Error(http.Response, deleted == 0 ? "选中的文件都没能删除。" : $"已永久删除 {Count(deleted)} 个媒体文件，{Count(skipped)} 个没能删除。");
    }

    private static async Task<bool> AllowedAsync(
        HttpContext http,
        long id,
        ContentOperation operation,
        IContentStore contents,
        IContentAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != MediaContentType.Name)
        {
            AdminFlash.Error(http.Response, "这个文件已不存在。");
            return false;
        }

        if (!await authorizer.CanAsync(http.User, operation, content, cancellationToken))
        {
            AdminFlash.Error(http.Response, operation == ContentOperation.Delete ? "没有权限删除这个文件。" : "没有权限修改这个文件。");
            return false;
        }

        return true;
    }

    /// <summary>做完了：回列表，顺手关掉抽屉与上传对话框。</summary>
    private static string Closed(string returnUrl)
    {
        var closed = returnUrl;
        foreach (var key in MediaListService.PanelKeys)
        {
            closed = ListQuery.Parse(closed).With(key, null, resetPage: false);
        }

        return closed;
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? Text(string? value) => value?.Trim() is { Length: > 0 } text ? text : null;

    private static bool TryId(string? value, out long id) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0;
}
