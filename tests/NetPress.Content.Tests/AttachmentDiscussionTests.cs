using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Media;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证附件讨论继承父内容权限、全站评论分页和关闭讨论或附件页后的行为。</summary>
public sealed class AttachmentDiscussionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 附件讨论继承父内容权限并在全站查询分页前排除受限评论()
    {
        const string CommentsPath = "/api/v1/comments";
        const string MediaSettingsPath = "/api/v1/settings/media";
        const string CommentFormAction = "action=\"/api/v1/comments/form\"";
        const string PublicBody = "A guest comment on a published attachment";
        const string DraftBody = "Imported history on a draft attachment";

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], null,
            "twentytwentyfive", SiteFactory.BundledThemesPath, Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var mediaType = site.Shell.Services.GetRequiredService<IContentTypeRegistry>().Find(MediaContentType.Name);
        Assert.NotNull(mediaType);
        Assert.False(mediaType.IsPublic);
        Assert.True(mediaType.Supports.HasFlag(ContentFeature.Comments));
        await SetAttachmentPagesAsync(true);

        var published = await SavePostAsync("discussion-public", ContentStatus.Published);
        var privatePost = await SavePostAsync("discussion-private", ContentStatus.Private);
        var draft = await SavePostAsync("discussion-draft", ContentStatus.Draft);
        var publicFile = await UploadAsync("discussion-public-file", published.Id);
        var standalone = await UploadAsync("discussion-standalone");
        var privateFile = await UploadAsync("discussion-private-file", privatePost.Id);
        var draftFile = await UploadAsync("discussion-draft-file", draft.Id);

        var postComment = await ImportAsync(published.Id, "Existing post comment");
        var openPage = await site.SendAsync(AttachmentPath(publicFile), Ct);
        Assert.Equal(StatusCodes.Status200OK, openPage.StatusCode);
        Assert.Contains(CommentFormAction, openPage.Body, StringComparison.Ordinal);

        var posted = ApiClient.Json(await SubmitAsync(publicFile, PublicBody, StatusCodes.Status201Created));
        var postedId = posted.GetProperty("id").GetInt64();
        Assert.Equal(CommentStatus.Pending, posted.GetProperty("status").GetString());
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"{CommentsPath}/{postedId}", cancellationToken: Ct)).StatusCode);
        var approved = await ApiClient.SendAsync(site, "PATCH", $"{CommentsPath}/{postedId}/status", new { status = CommentStatus.Approved }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, approved.StatusCode);
        await AssertCommentAccessAsync(publicFile, postedId, StatusCodes.Status200OK);

        var unattachedComment = await SubmitAsync(standalone, "A comment on an unattached file", StatusCodes.Status201Created, users.Subscriber);
        var unattachedId = ApiClient.Json(unattachedComment).GetProperty("id").GetInt64();
        var approvedUnattached = await ApiClient.SendAsync(site, "PATCH", $"{CommentsPath}/{unattachedId}/status", new { status = CommentStatus.Approved }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, approvedUnattached.StatusCode);
        await AssertCommentAccessAsync(standalone, unattachedId, StatusCodes.Status200OK);

        // 父内容作者可以在私有附件留言并查看私有附件，但全站查询仍隐藏该附件。
        factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var privateComment = await SubmitAsync(privateFile, "Author comment on a private attachment", StatusCodes.Status201Created, users.Author);
        var privateId = ApiClient.Json(privateComment).GetProperty("id").GetInt64();
        await AssertCommentAccessAsync(privateFile, privateId, StatusCodes.Status200OK, users.Author);
        await AssertCommentAccessAsync(privateFile, privateId, StatusCodes.Status404NotFound);
        await AssertCommentAccessAsync(privateFile, privateId, StatusCodes.Status404NotFound, users.Subscriber);
        _ = await SubmitAsync(privateFile, "Denied guest write", StatusCodes.Status404NotFound);
        _ = await SubmitAsync(privateFile, "Denied subscriber write", StatusCodes.Status404NotFound, users.Subscriber);

        // 草稿附件的既有评论可由授权作者查看，公开入口拒绝草稿上的新评论。
        var draftComment = await ImportAsync(draftFile.Id, DraftBody);
        await AssertCommentAccessAsync(draftFile, draftComment.Id, StatusCodes.Status200OK, users.Author);
        await AssertCommentAccessAsync(draftFile, draftComment.Id, StatusCodes.Status404NotFound);
        _ = await SubmitAsync(draftFile, "Denied draft write", StatusCodes.Status422UnprocessableEntity, users.Author);
        var draftPage = await site.SendAsync(AttachmentPath(draftFile), users.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, draftPage.StatusCode);
        Assert.Contains(DraftBody, draftPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(CommentFormAction, draftPage.Body, StringComparison.Ordinal);

        var loop = new Block
        {
            Type = "core/query",
            Attrs = JsonSerializer.SerializeToElement(new { postType = MediaContentType.Name }),
            Children = [new Block
            {
                Type = "core/post-template",
                Children = [
                    new Block { Type = "core/post-comments-count" },
                    new Block { Type = "core/post-comments-form" },
                    new Block { Type = "core/comments", Children = [new Block
                    {
                        Type = "core/comment-template",
                        Children = [new Block { Type = "core/comment-content" }],
                    }] },
                ],
            }],
        };
        var listing = await site.Content.SaveAsync(published.ToDraft() with { Body = new BlockTree { Blocks = [loop] } }, Ct);
        Assert.False(listing.Vetoed, string.Join("；", listing.Messages));
        var publicListing = await site.SendAsync("/" + published.Slug, Ct);
        Assert.Contains("np-post-template__item", publicListing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-post-comments-count", publicListing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(DraftBody, publicListing.Body, StringComparison.Ordinal);

        // 两条受限评论比公开留言更新。全站列表应先排除它们，再计算总数和每页条目。
        foreach (var visitor in new ClaimsPrincipal?[] { null, users.Author })
        {
            await AssertGlobalPageAsync("?order=newest&pageSize=2", 3, [unattachedId, postedId], visitor);
            await AssertGlobalPageAsync("?order=newest&pageSize=2&page=2", 3, [postComment.Id], visitor);
        }
        await AssertGlobalPageAsync("?order=newest&pageSize=2", 5, [draftComment.Id, privateId], users.Admin);

        await SetDiscussionAsync(publicFile, false);
        _ = await SubmitAsync(publicFile, "Denied closed discussion write", StatusCodes.Status422UnprocessableEntity);
        var closedPage = await site.SendAsync(AttachmentPath(publicFile), Ct);
        Assert.Equal(StatusCodes.Status200OK, closedPage.StatusCode);
        Assert.Contains(PublicBody, closedPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(CommentFormAction, closedPage.Body, StringComparison.Ordinal);
        await AssertCommentAccessAsync(publicFile, postedId, StatusCodes.Status200OK);
        await AssertGlobalPageAsync("?order=newest&pageSize=2", 3, [unattachedId, postedId]);

        await SetDiscussionAsync(publicFile, true);
        await SetAttachmentPagesAsync(false);
        var redirect = await site.SendAsync(AttachmentPath(publicFile), Ct);
        Assert.Equal(StatusCodes.Status301MovedPermanently, redirect.StatusCode);
        Assert.Equal(publicFile.Url, redirect.Headers.Location.ToString());
        await AssertCommentAccessAsync(publicFile, postedId, StatusCodes.Status404NotFound);
        _ = await SubmitAsync(publicFile, "Denied disabled attachment page write", StatusCodes.Status404NotFound);
        await AssertGlobalPageAsync("", 1, [postComment.Id]);

        // 关闭附件页后，系统仍能导入留言，审核者仍能读取保存的评论。
        var imported = await ImportAsync(publicFile.Id, "Imported with attachment pages disabled");
        var moderated = await ApiClient.GetAsync(site, $"{CommentsPath}/{imported.Id}", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, moderated.StatusCode);
        Assert.Equal(imported.Id, ApiClient.Json(moderated).GetProperty("id").GetInt64());
        await AssertGlobalPageAsync($"?contentId={publicFile.Id}", 2, [postedId, imported.Id], users.Admin);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, TreePath(publicFile), users.Admin, cancellationToken: Ct)).StatusCode);
        await AssertGlobalPageAsync("?order=newest&pageSize=1", 6, [imported.Id], users.Admin);
        await AssertGlobalPageAsync("", 1, [postComment.Id]);

        async Task<Content> SavePostAsync(string slug, string status)
        {
            var result = await site.Content.SaveAsync(new ContentDraft("post")
            {
                Title = slug,
                Slug = slug,
                Status = status,
                AuthorId = users.Author.GetUserId(),
            }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!;
        }

        async Task<MediaItem> UploadAsync(string name, long? parentId = null)
        {
            using var stream = new MemoryStream(ApiClient.Pixel);
            var result = await site.Media.UploadAsync(new MediaUpload
            {
                FileName = name + ".png",
                Content = stream,
                AttachedTo = parentId,
                AuthorId = users.Author.GetUserId(),
            }, Ct);
            Assert.NotNull(result.Item);
            return result.Item;
        }

        async Task<Comment> ImportAsync(long contentId, string body)
        {
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var result = await store.SaveAsync(new CommentDraft(contentId)
            {
                Imported = true,
                Status = CommentStatus.Approved,
                Body = body,
            }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Comment!;
        }

        static string AttachmentPath(MediaItem file) => $"/attachment/{file.Slug}";

        static string TreePath(MediaItem file) => $"/api/v1/content/media/{file.Id}/comments";

        async Task<TestResponse> SubmitAsync(MediaItem file, string body, int status, ClaimsPrincipal? user = null)
        {
            var response = await ApiClient.SendAsync(site, "POST", CommentsPath,
                new { contentId = file.Id, body, authorName = "Visitor", authorEmail = "visitor@example.com" }, user, cancellationToken: Ct);
            Assert.Equal(status, response.StatusCode);
            return response;
        }

        async Task AssertCommentAccessAsync(MediaItem file, long commentId, int status, ClaimsPrincipal? user = null)
        {
            foreach (var path in new[] { $"{CommentsPath}/{commentId}", $"{CommentsPath}?contentId={file.Id}", TreePath(file) })
            {
                var response = await ApiClient.GetAsync(site, path, user, cancellationToken: Ct);
                Assert.True(response.StatusCode == status, $"{path} 应返回 {status}，实际返回 {response.StatusCode}");
            }
        }

        async Task AssertGlobalPageAsync(string query, int total, long[] ids, ClaimsPrincipal? user = null)
        {
            var response = await ApiClient.GetAsync(site, CommentsPath + query, user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var data = ApiClient.Json(response);
            Assert.Equal(total, data.GetProperty("total").GetInt32());
            Assert.Equal(ids, data.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64()));
        }

        async Task SetAttachmentPagesAsync(bool enabled)
        {
            var response = await ApiClient.SendAsync(site, "PUT", MediaSettingsPath, new { attachmentPagesEnabled = enabled }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Equal(enabled, ApiClient.Json(response).GetProperty("attachmentPagesEnabled").GetBoolean());
        }

        async Task SetDiscussionAsync(MediaItem file, bool open)
        {
            var response = await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{file.Id}", new { commentsOpen = open }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Equal(open, ApiClient.Json(response).GetProperty("commentsOpen").GetBoolean());
        }
    }
}
