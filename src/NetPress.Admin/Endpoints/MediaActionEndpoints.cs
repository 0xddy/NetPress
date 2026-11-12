using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 媒体库页（35 P10）的表单动作：<c>POST /admin/_actions/media</c>，做完写闪存 cookie、302 回 <c>returnUrl</c>。
/// 字段：<c>action</c>（<c>upload</c> / <c>update</c> / <c>delete:{id}</c> / <c>delete</c> / <c>attach</c> / <c>detach:{id}</c> / <c>detach</c>）、
/// <c>returnUrl</c>、防伪令牌；
/// <c>delete</c> 是批量永久删除（网格的「批量选择」与列表的批量操作），带若干 <c>ids</c>；
/// <c>upload</c> 是 <c>multipart/form-data</c>（<c>file</c> 可多选，逐个处理，另带 <c>title</c> / <c>alt</c> / <c>caption</c>），
/// <c>update</c> 带 <c>id</c> 与 <c>title</c> / <c>alt</c> / <c>caption</c>；详情表单带 <c>commentsPresent</c> 时，未勾选 <c>commentsOpen</c> 表示关闭评论；
/// <c>attach</c> 带 <c>ids</c>（可逗号分隔）与查找浮层选中的 <c>found_post_id</c>，没给 <c>found_post_id</c> 就 302 回列表把浮层打开（<c>attach=</c>），
/// <c>detach</c> 解开（批量带 <c>ids</c>，行内用 <c>detach:{id}</c>）。
/// 另有 <c>GET /admin/_actions/media/find-posts?ps=</c>：查找浮层的候选内容（公开类型、不含媒体），回 JSON。
/// 上传要 <c>media:upload</c>；改、删、附加 / 分离都按这一条媒体的资源授权（作者只能管自己上传的）。
/// </summary>
public static class MediaActionEndpoints
{
    /// <summary>媒体动作的地址。</summary>
    public const string MediaPath = "/admin/_actions/media";

    /// <summary>查找浮层候选内容的地址。</summary>
    public const string FindPostsPath = "/admin/_actions/media/find-posts";

    /// <summary>媒体库的地址（动作做完回这里）。</summary>
    public const string ListPath = AdminPaths.Media;

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(MediaPath, MediaAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapGet(FindPostsPath, FindPostsAsync).ExcludeFromDescription();
    }

    private static async Task MediaAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        ICapabilityChecker checker,
        IStringLocalizer translator,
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
            AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        // 列表页上批量下拉与行内按钮同名（都挂在一张表单上）：取最后一个非空的——行内按钮排在批量下拉之后
        var action = form["action"].LastOrDefault(static value => !string.IsNullOrEmpty(value)) ?? "";
        if (action == "upload")
        {
            await UploadAsync(http, form, media, checker, translator, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action == "update")
        {
            await UpdateAsync(http, form, media, contents, authorizer, translator, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action == "delete")
        {
            await DeleteManyAsync(http, form["ids"], media, contents, authorizer, translator, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action.StartsWith("delete:", StringComparison.Ordinal))
        {
            await DeleteAsync(http, action["delete:".Length..], media, contents, authorizer, translator, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action == "attach")
        {
            // 还没选内容（列表的批量「附加」直接点了应用）：回列表把查找浮层打开，选中之后再提交一次
            var ids = Ids(form["ids"]);
            if (!TryId(form["found_post_id"].ToString(), out var target))
            {
                if (ids.Count == 0)
                {
                    AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
                    http.Response.Redirect(Closed(returnUrl));
                    return;
                }

                var picked = string.Join(',', ids.Select(static id => id.ToString(CultureInfo.InvariantCulture)));
                http.Response.Redirect(ListQuery.Parse(Closed(returnUrl)).With("attach", picked, resetPage: false));
                return;
            }

            await AttachAsync(http, ids, target, media, contents, authorizer, translator, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action == "detach")
        {
            await AttachAsync(http, Ids(form["ids"]), null, media, contents, authorizer, translator, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        if (action.StartsWith("detach:", StringComparison.Ordinal))
        {
            await AttachAsync(http, Ids([action["detach:".Length..]]), null, media, contents, authorizer, translator, cancellationToken);
            http.Response.Redirect(Closed(returnUrl));
            return;
        }

        AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
        http.Response.Redirect(returnUrl);
    }

    private static async Task UploadAsync(
        HttpContext http,
        IFormCollection form,
        IMediaLibrary media,
        ICapabilityChecker checker,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (!await checker.HasAsync(http.User, Capabilities.MediaUpload, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["MediaAction.YouDoNotHavePermissionToUploadFiles"].Value);
            return;
        }

        var files = form.Files.GetFiles("file");
        if (files.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["MediaAction.ChooseTheFileToUploadFirst"].Value);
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
                failures.Add(translator["MediaAction.TheFileIsEmpty", name].Value);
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
                    Description = form["description"].ToString(),
                    AuthorId = authorId,
                },
                cancellationToken);
            if (result.Vetoed)
            {
                failures.Add(translator["Announce.Label", name, result.Messages.Count > 0 ? string.Join(translator["Punctuation.Semicolon"].Value, result.Messages) : translator["MediaAction.NothingWasUploaded"].Value].Value);
                continue;
            }

            saved++;
        }

        if (failures.Count == 0)
        {
            AdminFlash.Success(http.Response, translator["MediaAction.UploadedFiles", Count(saved)].Value);
            return;
        }

        if (saved == 0)
        {
            AdminFlash.Error(http.Response, failures.Count == 1 ? translator["MediaAction.Label", failures[0]].Value : translator["MediaAction.FilesWereNotUploaded", Count(failures.Count), string.Join(translator["Punctuation.Semicolon"].Value, failures)].Value);
            return;
        }

        AdminFlash.Error(http.Response, translator["MediaAction.UploadedFailed", Count(saved), Count(failures.Count), string.Join(translator["Punctuation.Semicolon"].Value, failures)].Value);
    }

    private static async Task UpdateAsync(
        HttpContext http,
        IFormCollection form,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (!TryId(form["id"].ToString(), out var id))
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            return;
        }

        var current = await contents.GetAsync(id, cancellationToken);
        if (!await AllowedContentAsync(http, id, current, ContentOperation.Edit, authorizer, translator, cancellationToken))
        {
            return;
        }

        var title = Text(form["title"].ToString());
        if (title is null)
        {
            AdminFlash.Error(http.Response, translator["MediaAction.TheTitleCannotBeEmpty"].Value);
            return;
        }

        try
        {
            var hasAudioTags = form.ContainsKey("artist") || form.ContainsKey("album");
            if (hasAudioTags)
            {
                var audioItem = await media.GetAsync(id, cancellationToken);
                if (audioItem is null || !audioItem.MimeType.StartsWith("audio/", StringComparison.Ordinal))
                {
                    AdminFlash.Error(http.Response, translator["Media.OnlyAudioTags"].Value);
                    return;
                }
            }

            var alt = Text(form["alt"].ToString()) ?? "";
            var caption = Text(form["caption"].ToString()) ?? "";
            // 浏览器以 CRLF 提交 textarea。只改其他字段时保留原描述的换行表示。
            var previous = current!.Fields.GetText(MediaContentType.DescriptionField) ?? "";
            var submitted = form["description"].ToString();
            var description = form.ContainsKey("description") && previous.ReplaceLineEndings("\n") != submitted.ReplaceLineEndings("\n")
                ? submitted : null;
            if (form.ContainsKey("commentsPresent"))
            {
                if (media is not IMediaImageCopies editor)
                {
                    AdminFlash.Error(http.Response, translator["Media.CannotUpdateImageDetails"].Value);
                    return;
                }

                await editor.UpdateDetailsAsync(id, new ImageCopyMetadata(title, alt, caption, description)
                {
                    Artist = form.TryGetValue("artist", out var artist) ? artist.ToString() : null,
                    Album = form.TryGetValue("album", out var album) ? album.ToString() : null,
                    CommentsOpen = form["commentsOpen"] == "open",
                }, cancellationToken);
                AdminFlash.Success(http.Response, translator["Mediapicker.Saved"].Value);
                return;
            }

            // 旧表单可能提交描述或音频标签，继续沿用原有更新路径。
            string? remainingTitle = title;
            if (form.ContainsKey("description") || hasAudioTags)
            {
                var original = current.ToDraft();
                var draft = description is null ? original : MediaContentType.WithDescription(original, description);
                if (title != draft.Title)
                {
                    draft = draft with { Title = title };
                }
                if (hasAudioTags)
                {
                    var fields = draft.Fields.ToDictionary(StringComparer.Ordinal);
                    foreach (var (input, name) in new[] { ("artist", MediaContentType.ArtistField), ("album", MediaContentType.AlbumField) })
                    {
                        if (!form.TryGetValue(input, out var value))
                            continue;
                        var text = value.ToString().Trim();
                        if (text.Length == 0)
                            fields.Remove(name);
                        else
                            fields[name] = JsonSerializer.SerializeToElement(text, BlockTreeJsonContext.Default.String);
                    }
                    draft = draft with { Fields = fields };
                }

                if (!ReferenceEquals(original, draft))
                {
                    var saved = await contents.SaveAsync(draft, cancellationToken);
                    if (saved.Vetoed)
                    {
                        AdminFlash.Error(http.Response, string.Join(Environment.NewLine, saved.Messages));
                        return;
                    }
                }

                remainingTitle = null;
            }

            await media.UpdateAsync(id, remainingTitle, alt, caption, cancellationToken);
            AdminFlash.Success(http.Response, translator["Mediapicker.Saved"].Value);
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
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (!TryId(raw, out var id))
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            return;
        }

        if (!await AllowedAsync(http, id, ContentOperation.Delete, contents, authorizer, translator, cancellationToken))
        {
            return;
        }

        try
        {
            if (await media.DeleteAsync(id, cancellationToken))
            {
                AdminFlash.Success(http.Response, translator["Roles.Deleted"].Value);
            }
            else
            {
                AdminFlash.Error(http.Response, translator["MediaAction.ThisFileNoLongerExists"].Value);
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
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var ids = raw.Select(static value => TryId(value, out var id) ? id : 0).Where(static id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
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
            AdminFlash.Success(http.Response, translator["MediaAction.PermanentlyDeletedMediaFiles", Count(deleted)].Value);
            return;
        }

        AdminFlash.Error(http.Response, deleted == 0 ? translator["MediaAction.NoneOfTheSelectedFilesCouldBeDeleted"].Value : translator["MediaAction.PermanentlyDeletedMediaFilesCouldNotBeDeleted", Count(deleted), Count(skipped)].Value);
    }

    /// <summary>
    /// 附加 / 分离（WordPress upload.php 的 attach / detach）：逐条按资源授权（作者只能管自己上传的），
    /// 完成后闪存 zh_CN 的「已附加媒体文件。」/「已分离媒体文件。」（多个用「已附加 %s 个媒体文件。」）。
    /// </summary>
    private static async Task AttachAsync(
        HttpContext http,
        IReadOnlyList<long> ids,
        long? target,
        IMediaLibrary media,
        IContentStore contents,
        IContentAuthorizer authorizer,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            return;
        }

        if (target is { } targetId && await contents.GetAsync(targetId, cancellationToken) is { } parent
            && !await authorizer.CanAsync(http.User, ContentOperation.Edit, parent, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["MediaAction.YouDoNotHavePermissionToAttachTheseFiles"].Value);
            return;
        }

        var done = 0;
        var skipped = 0;
        string? problem = null;
        foreach (var id in ids)
        {
            var content = await contents.GetAsync(id, cancellationToken);
            if (content is null || content.Type != MediaContentType.Name
                || !await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
            {
                skipped++;
                continue;
            }

            try
            {
                if (target is null && (await media.GetAsync(id, cancellationToken))?.AttachedTo is { } currentId
                    && await contents.GetAsync(currentId, cancellationToken) is { } current
                    && !await authorizer.CanAsync(http.User, ContentOperation.Edit, current, cancellationToken))
                {
                    skipped++;
                    continue;
                }

                await media.AttachAsync(id, target, cancellationToken);
                done++;
            }
            catch (ContentException exception)
            {
                // 选的内容不存在或本身是媒体：把原因报出来
                problem ??= exception.Message;
                skipped++;
            }
        }

        var attaching = target is not null;
        if (skipped == 0)
        {
            AdminFlash.Success(
                http.Response,
                done == 1
                    ? (attaching ? translator["MediaAction.MediaFileAttached"].Value : translator["MediaAction.MediaFileDetached"].Value)
                    : (attaching ? translator["MediaAction.AttachedMediaFiles", Count(done)].Value : translator["MediaAction.DetachedMediaFiles", Count(done)].Value));
            return;
        }

        if (done == 0)
        {
            AdminFlash.Error(http.Response, problem ?? (attaching ? translator["MediaAction.YouDoNotHavePermissionToAttachTheseFiles"].Value : translator["MediaAction.YouDoNotHavePermissionToDetachTheseFiles"].Value));
            return;
        }

        AdminFlash.Error(
            http.Response,
            attaching
                ? translator["MediaAction.AttachedMediaFilesCouldNotBeProcessed", Count(done), Count(skipped)].Value
                : translator["MediaAction.DetachedMediaFilesCouldNotBeProcessed", Count(done), Count(skipped)].Value);
    }

    /// <summary>
    /// 查找浮层的候选内容（照 <c>wp_ajax_find_posts</c>）：要能管媒体才给；回 JSON 数组
    /// （<c>id</c> / <c>title</c> / <c>typeLabel</c> / <c>date</c> / <c>status</c>，最近的在前，最多 50 条）。
    /// </summary>
    private static async Task FindPostsAsync(
        HttpContext http,
        MediaListService lists,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.Content(MediaContentType.Name, Capabilities.Edit), cancellationToken)
            && !await checker.HasAsync(http.User, Capabilities.Content(MediaContentType.Name, Capabilities.EditOthers), cancellationToken))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var ps = http.Request.Query["ps"].ToString().Trim();
        var rows = await lists.FindAsync(ps.Length > 0 ? ps : null, cancellationToken);
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsJsonAsync(rows, MediaFindJsonContext.Default.IReadOnlyListMediaFindRow, cancellationToken: cancellationToken);
    }

    private static async Task<bool> AllowedAsync(
        HttpContext http,
        long id,
        ContentOperation operation,
        IContentStore contents,
        IContentAuthorizer authorizer,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var content = await contents.GetAsync(id, cancellationToken);
        return await AllowedContentAsync(http, id, content, operation, authorizer, translator, cancellationToken);
    }

    private static async Task<bool> AllowedContentAsync(
        HttpContext http, long id, Content? content, ContentOperation operation,
        IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (content is null || content.Type != MediaContentType.Name)
        {
            AdminFlash.Error(http.Response, translator["MediaAction.ThisFileNoLongerExists"].Value);
            return false;
        }

        if (!await authorizer.CanAsync(http.User, operation, content, cancellationToken))
        {
            AdminFlash.Error(http.Response, operation == ContentOperation.Delete ? translator["MediaAction.YouDoNotHavePermissionToDeleteThisFile"].Value : translator["MediaAction.YouDoNotHavePermissionToModifyThisFile"].Value);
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

    /// <summary>表单里的 <c>ids</c>：可以是多个同名字段（批量操作的复选框），也可以是一个逗号分隔的值（查找浮层里只有一个隐藏字段）。</summary>
    private static IReadOnlyList<long> Ids(IEnumerable<string?> raw) =>
        MediaListService.ParseIds(string.Join(',', raw.Where(static value => !string.IsNullOrEmpty(value))));
}

/// <summary>查找浮层候选内容的 JSON 形状。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(IReadOnlyList<MediaFindRow>))]
internal sealed partial class MediaFindJsonContext : JsonSerializerContext;
