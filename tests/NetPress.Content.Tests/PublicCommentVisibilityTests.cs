using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证公开评论的内容权限、密码、分页及敏感字段搜索边界。</summary>
public sealed class PublicCommentVisibilityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 公开评论在计数分页前限制所属内容并遵守当前身份与搜索权限()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(PublicCommentVisibilityPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var contents = new List<Content>();
        var approved = new List<Comment>();
        var pending = new List<Comment>();
        var publicComments = new List<Comment>();
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            foreach (var (title, status, type, password) in new (string, string, string, string?)[]
            {
                ("public", ContentStatus.Published, "post", null),
                ("draft", ContentStatus.Draft, "post", null),
                ("private", ContentStatus.Private, "post", null),
                ("trashed", ContentStatus.Trashed, "post", null),
                ("internal", ContentStatus.Published, "visibility-internal", null),
                ("protected", ContentStatus.Published, "post", "visibility-password"),
                ("visibility-hook-hidden", ContentStatus.Published, "post", null)
            })
            {
                var saved = await store.SaveAsync(new ContentDraft(type)
                {
                    Title = title,
                    Slug = "visibility-" + title,
                    Status = status,
                    Password = password,
                    AuthorId = users.Author.GetUserId()
                }, Ct);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                contents.Add(saved.Content!);
                approved.Add(await SaveComment(saved.Content!.Id, CommentStatus.Approved, title));
                pending.Add(await SaveComment(saved.Content.Id, CommentStatus.Pending, "pending-" + title));
            }
            publicComments.Add(approved[0]);
            for (var i = 0; i < 5; i++)
                publicComments.Add(await SaveComment(contents[0].Id, CommentStatus.Approved, "public-extra-" + i));
            // 较新的隐藏评论超过页额，必须在数据库计数与取页之前排除。
            for (var i = 0; i < 60; i++)
                await SaveComment(contents[1 + i % 6].Id, CommentStatus.Approved, "hidden-newer-" + i);

            async Task<Comment> SaveComment(long contentId, string status, string body)
            {
                var result = await comments.SaveAsync(new CommentDraft(contentId)
                {
                    Imported = true,
                    Status = status,
                    Body = body + " bodyneedle",
                    AuthorName = "namepublicneedle",
                    AuthorEmail = "emailprivateneedle@example.com",
                    AuthorUrl = "https://example.com/urlpublicneedle",
                    IpAddress = "198.51.100.231"
                }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
                return result.Comment!;
            }
        }

        foreach (var user in new ClaimsPrincipal?[] { null, users.Author, users.Subscriber })
        {
            var page = await List("?order=newest&pageSize=3", user);
            CheckPage(page, publicComments.Count, publicComments.AsEnumerable().Reverse().Take(3));
            CheckPage(await List("?order=newest&pageSize=3&page=2", user), publicComments.Count, publicComments.AsEnumerable().Reverse().Skip(3).Take(3));
            var explicitPage = await List($"?contentId={contents[0].Id}", user);
            CheckPage(explicitPage, publicComments.Count, publicComments);
            Assert.All(explicitPage.GetProperty("items").EnumerateArray(), item =>
            {
                Assert.False(item.TryGetProperty("authorEmail", out _));
                Assert.False(item.TryGetProperty("authorIp", out _));
            });
            for (var i = 0; i < contents.Count; i++)
            {
                var readable = i == 0 || contents[i].Status == ContentStatus.Private && ReferenceEquals(user, users.Author);
                var expected = readable ? StatusCodes.Status200OK : StatusCodes.Status404NotFound;
                await Status($"/api/v1/comments/{approved[i].Id}", expected, user);
                await Status($"/api/v1/comments?contentId={contents[i].Id}", expected, user);
                await Status($"/api/v1/content/{contents[i].Type}/{contents[i].Id}/comments", expected, user);
                await Status($"/api/v1/comments/{pending[i].Id}", StatusCodes.Status404NotFound, user);
            }
            foreach (var needle in new[] { "emailprivateneedle", "198.51.100.231" })
                CheckPage(await List("?search=" + needle, user), 0, []);
            foreach (var needle in new[] { "namepublicneedle", "urlpublicneedle", "bodyneedle" })
                CheckPage(await List("?search=" + needle, user), publicComments.Count, publicComments);
            await Status("/api/v1/comments?status=pending", user is null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden, user);
        }

        // 审核者列表、单读保留所有内容状态；树只含已发布或可读的私密内容。
        var moderatorPage = await List("?pageSize=500", users.Admin);
        Assert.Equal(72, moderatorPage.GetProperty("total").GetInt32());
        Assert.Equal(72, moderatorPage.GetProperty("items").GetArrayLength());
        for (var i = 0; i < contents.Count; i++)
        {
            await Status($"/api/v1/comments/{approved[i].Id}", StatusCodes.Status200OK, users.Admin);
            await Status($"/api/v1/comments/{pending[i].Id}", StatusCodes.Status200OK, users.Admin);
            await Status($"/api/v1/comments?contentId={contents[i].Id}", StatusCodes.Status200OK, users.Admin);
            await Status($"/api/v1/content/{contents[i].Type}/{contents[i].Id}/comments",
                contents[i].Status is ContentStatus.Published or ContentStatus.Private ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, users.Admin);
        }
        Assert.Equal(7, (await List("?status=pending", users.Admin)).GetProperty("total").GetInt32());
        foreach (var needle in new[] { "emailprivateneedle", "198.51.100.231" })
            Assert.Equal(72, (await List("?search=" + needle, users.Admin)).GetProperty("total").GetInt32());
        Assert.Equal("emailprivateneedle@example.com", moderatorPage.GetProperty("items")[0].GetProperty("authorEmail").GetString());
        Assert.Equal("198.51.100.231", moderatorPage.GetProperty("items")[0].GetProperty("authorIp").GetString());

        // 解锁只放开显式所属内容，跨内容列表继续排除带密码的内容。
        var locked = await ApiClient.GetAsync(site, "/visibility-protected", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, locked.StatusCode);
        var token = Regex.Match(locked.Body, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        var unlock = await ApiClient.FormAsync(site, ContentPassword.FormAction, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["password"] = "visibility-password",
            ["returnUrl"] = "/visibility-protected",
            ["__RequestVerificationToken"] = token
        }, ApiClient.Headers(("Cookie", ApiClient.Cookie(locked, "np_csrf"))), Ct);
        Assert.Equal(StatusCodes.Status302Found, unlock.StatusCode);
        var headers = ApiClient.Headers(("Cookie", ApiClient.Cookie(unlock, ContentPassword.CookieName)));
        foreach (var path in new[] { $"/api/v1/comments/{approved[5].Id}", $"/api/v1/comments?contentId={contents[5].Id}", $"/api/v1/content/post/{contents[5].Id}/comments" })
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, path, headers: headers, cancellationToken: Ct)).StatusCode);
        var unlockedGlobal = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/comments?pageSize=500", headers: headers, cancellationToken: Ct));
        CheckPage(unlockedGlobal, publicComments.Count, publicComments);

        // 替换表达式钩子故意丢弃已有过滤，最终状态、类型和密码条件仍不可被绕过。
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        try
        {
            accessor.HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("visibility-replace", "yes")], "visibility-test"))
            };
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var query = new CommentQuery
            {
                Statuses = [CommentStatus.Approved],
                ContentStatuses = [ContentStatus.Published],
                ContentTypes = ["post"],
                ExcludeProtectedContents = true,
                PublicSearchOnly = true,
                PageSize = 500
            };
            var allowed = await store.QueryAsync(query, Ct);
            Assert.Equal(17, allowed.Total);
            Assert.All(allowed.Items, comment => Assert.Contains(comment.ContentId, new[] { contents[0].Id, contents[6].Id }));
            foreach (var size in new[] { 2, 500, int.MaxValue })
            {
                var extreme = await store.QueryAsync(query with { Page = int.MaxValue, PageSize = size }, Ct);
                Assert.Empty(extreme.Items);
                Assert.Equal(allowed.Total, extreme.Total);
                Assert.Equal(int.MaxValue, extreme.Page);
            }
        }
        finally { accessor.HttpContext = null; }
        CheckPage(await List("?page=2147483647&pageSize=500"), publicComments.Count, []);
        await CheckEditorNotesAsync(site, users, contents, publicComments);

        // 审核列表继续按审核能力读取。访客树必须有文章权限或已经解锁密码。
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Subscriber, [Capabilities.CommentsModerate], Ct);
        }
        var privateTree = $"/api/v1/content/post/{contents[2].Id}/comments";
        var protectedTree = $"/api/v1/content/post/{contents[5].Id}/comments";
        await Status(privateTree, StatusCodes.Status404NotFound, users.Subscriber);
        await Status(protectedTree, StatusCodes.Status404NotFound, users.Subscriber);
        await Status(protectedTree, StatusCodes.Status200OK, users.Editor);
        var unlockedTree = await ApiClient.GetAsync(site, protectedTree, users.Subscriber, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, unlockedTree.StatusCode);
        Assert.Equal("private, no-store", unlockedTree.Headers.CacheControl.ToString());
        Assert.Contains("protected bodyneedle", unlockedTree.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pending-protected", unlockedTree.Body, StringComparison.Ordinal);
        await Status($"/api/v1/comments/{pending[5].Id}", StatusCodes.Status200OK, users.Subscriber);

        async Task<JsonElement> List(string query, ClaimsPrincipal? user = null)
        {
            var response = await ApiClient.GetAsync(site, "/api/v1/comments" + query, user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return ApiClient.Json(response);
        }

        async Task Status(string path, int status, ClaimsPrincipal? user)
        {
            var response = await ApiClient.GetAsync(site, path, user, cancellationToken: Ct);
            Assert.Equal(status, response.StatusCode);
        }
    }

    private static async Task CheckEditorNotesAsync(TestSite site, TestUsers users, List<Content> contents, List<Comment> publicComments)
    {
        var failures = new List<string>();
        var content = contents[0];
        var path = $"/api/v1/content/post/{content.Id}/notes";
        var otherPath = $"/api/v1/content/post/{contents[1].Id}/notes";
        var beforeBody = content.Body.ToJson();
        var created = await Note("POST", path, new { body = "<strong>私有批注</strong><script>alert(1)</script><img src=x onerror=alert(2)>" }, users.Author, 201);
        var root = ApiClient.Json(created);
        var rootId = root.GetProperty("id").GetInt64();
        var rootPath = path + "/" + rootId;
        var originalVersion = root.GetProperty("version").GetInt32();
        var originalBody = root.GetProperty("body").GetString();
        var originalAuthor = root.GetProperty("authorName").GetString();
        Check("创建及清洗", () =>
        {
            Assert.Equal("pending", root.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("statusChange").ValueKind);
            Assert.Equal(users.Author.GetUserId(), root.GetProperty("userId").GetInt64());
            Assert.Equal(content.Id, root.GetProperty("contentId").GetInt64());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("parentId").ValueKind);
            Assert.Contains("<strong>私有批注</strong>", originalBody, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", originalBody!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("onerror", originalBody!, StringComparison.OrdinalIgnoreCase);
            Assert.False(root.TryGetProperty("authorEmail", out _));
            Assert.False(root.TryGetProperty("authorIp", out _));
        });
        var reply = ApiClient.Json(await Note("POST", path, new { body = "编辑者回复", parentId = rootId }, users.Editor, 201));
        var replyId = reply.GetProperty("id").GetInt64();
        var replyVersion = reply.GetProperty("version").GetInt32();
        Check("回复身份", () =>
        {
            Assert.Equal(rootId, reply.GetProperty("parentId").GetInt64());
            Assert.Equal(users.Editor.GetUserId(), reply.GetProperty("userId").GetInt64());
        });
        await Note("GET", rootPath, null, users.Author, 200);

        // 按资源编辑权限授权；能读文章、能写自己的其他文章都不足以读取批注。
        foreach (var user in new ClaimsPrincipal?[] { null, users.Subscriber, users.Contributor })
        {
            var denied = user is null ? 401 : 403;
            await Note("GET", path, null, user, denied);
            await Note("GET", rootPath, null, user, denied);
            await Note("POST", path, new { body = "越权" }, user, denied);
            await Note("PUT", rootPath, new { body = "越权", version = originalVersion }, user, denied);
            await Note("DELETE", rootPath + "?version=" + originalVersion, null, user, denied);
        }
        Content foreign;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
            {
                Title = "批注他人文章",
                Slug = "editor-note-foreign",
                AuthorId = users.Editor.GetUserId(),
                Status = ContentStatus.Published
            }, Ct);
            Assert.False(saved.Vetoed);
            foreign = saved.Content!;
        }
        var foreignPath = $"/api/v1/content/post/{foreign.Id}/notes";
        var foreignRoot = ApiClient.Json(await Note("POST", foreignPath, new { body = "他人文章批注" }, users.Editor, 201));
        var foreignId = foreignRoot.GetProperty("id").GetInt64();
        await Note("GET", foreignPath, null, users.Author, 403);
        await Note("GET", foreignPath + "/" + foreignId, null, users.Author, 403);
        await Note("POST", foreignPath, new { body = "越权" }, users.Author, 403);
        await Note("PUT", foreignPath + "/" + foreignId, new { body = "越权", version = 1 }, users.Author, 403);
        await Note("DELETE", foreignPath + "/" + foreignId + "?version=1", null, users.Author, 403);

        // ID 共享但所属内容和记录种类必须同时匹配。
        foreach (var invalidPath in new[] { otherPath + "/" + rootId, path + "/" + publicComments[0].Id })
        {
            await Note("GET", invalidPath, null, users.Admin, 404);
            await Note("PUT", invalidPath, new { body = "错误边界", version = 1 }, users.Admin, 404);
            await Note("DELETE", invalidPath + "?version=1", null, users.Admin, 404);
        }
        await Note("POST", otherPath, new { body = "跨文章回复", parentId = rootId }, users.Admin, 400);
        await Note("POST", path, new { body = "普通评论不是批注父级", parentId = publicComments[0].Id }, users.Admin, 400);
        await Note("POST", path, new { body = "回复不能再成为根", parentId = replyId }, users.Admin, 400);
        await Note("PUT", rootPath, new { body = "缺少版本" }, users.Author, 412);
        await Note("DELETE", rootPath, null, users.Author, 412);

        root = ApiClient.Json(await Note("PUT", rootPath, new { status = "approved", version = originalVersion }, users.Editor, 200));
        CheckRoot(root, "approved");
        await CheckIsolationAsync();
        await Note("PUT", rootPath, new { body = "已解决不能编辑原文", version = root.GetProperty("version").GetInt32() }, users.Author, 400);
        await Note("PUT", rootPath, new { body = "旧版本覆盖", version = originalVersion }, users.Author, 409);
        await Note("DELETE", rootPath + "?version=" + originalVersion, null, users.Author, 409);
        await Note("POST", path, new { body = "已解决不能回复", parentId = rootId }, users.Author, 400);
        await Note("PUT", path + "/" + replyId, new { body = "已解决不能编辑回复", version = replyVersion }, users.Editor, 400);
        await Note("DELETE", path + "/" + replyId + "?version=" + replyVersion, null, users.Editor, 400);
        var resolvedPage = ApiClient.Json(await Note("GET", path + "?pageSize=1&page=3", null, users.Editor, 200));
        Check("解决事件与真实分页总数", () =>
        {
            Assert.Equal(3, resolvedPage.GetProperty("total").GetInt32());
            Assert.Single(resolvedPage.GetProperty("items").EnumerateArray());
        });
        var resolved = resolvedPage.GetProperty("items")[0];
        CheckEvent(resolved, "resolved", users.Editor, "");
        var eventPath = path + "/" + resolved.GetProperty("id").GetInt64();
        await Note("PUT", eventPath, new { body = "不能编辑事件", version = resolved.GetProperty("version").GetInt32() }, users.Admin, 400);
        await Note("DELETE", eventPath + "?version=" + resolved.GetProperty("version").GetInt32(), null, users.Admin, 400);

        root = ApiClient.Json(await Note("PUT", rootPath, new { status = "pending", body = "重开原因", version = root.GetProperty("version").GetInt32() }, users.Admin, 200));
        CheckRoot(root, "pending");
        var reopenedPage = ApiClient.Json(await Note("GET", path, null, users.Author, 200));
        Check("重开仅追加一条状态回复", () => Assert.Equal(4, reopenedPage.GetProperty("total").GetInt32()));
        var reopened = reopenedPage.GetProperty("items")[3];
        CheckEvent(reopened, "reopen", users.Admin, "重开原因");
        await Note("DELETE", eventPath + "?version=" + resolved.GetProperty("version").GetInt32(), null, users.Admin, 400);
        await Note("PUT", path + "/" + reopened.GetProperty("id").GetInt64(), new { body = "改写重开事件", version = reopened.GetProperty("version").GetInt32() }, users.Admin, 400);
        await CheckIsolationAsync();

        // Cookie 会话写入必须经过防伪校验，合法会话可编辑自己的批注。
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(200, login.StatusCode);
        var auth = ApiClient.Cookie(login, "np_auth");
        var cookieHeaders = ApiClient.Headers(("Cookie", auth));
        foreach (var (method, url, body) in new (string, string, object?)[]
        {
            ("POST", path, new { body = "无防伪新增" }),
            ("PUT", rootPath, new { body = "无防伪改写", version = root.GetProperty("version").GetInt32() }),
            ("DELETE", rootPath + "?version=" + root.GetProperty("version").GetInt32(), null)
        })
        {
            var denied = await ApiClient.SendAsync(site, method, url, body, headers: cookieHeaders, cancellationToken: Ct);
            Check("防伪 " + method, () => Assert.Equal(403, denied.StatusCode));
        }
        var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: cookieHeaders, cancellationToken: Ct);
        var withCsrf = ApiClient.Headers(("Cookie", auth + "; " + ApiClient.Cookie(csrf, "np_csrf")), ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!));
        var edited = await ApiClient.SendAsync(site, "PUT", path + "/" + replyId, new { body = "合法防伪回复编辑", version = replyVersion }, headers: withCsrf, cancellationToken: Ct);
        Check("合法防伪", () => Assert.Equal(200, edited.StatusCode));

        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var draft = (await store.GetAsync(contents[1].Id, Ct))!;
            var closed = await store.SaveAsync(draft.ToDraft() with { CommentsOpen = false }, Ct);
            Assert.False(closed.Vetoed);
            var note = ApiClient.Json(await Note("POST", otherPath, new { body = "草稿关闭评论仍可批注" }, users.Author, 201));
            await Note("GET", otherPath, null, users.Author, 200);
            await Note("DELETE", otherPath + "/" + note.GetProperty("id").GetInt64() + "?version=" + note.GetProperty("version").GetInt32(), null, users.Author, 204);
            var unchanged = await store.GetAsync(content.Id, Ct);
            Check("批注不伪保存文章正文", () => Assert.Equal(beforeBody, unchanged!.Body.ToJson()));
            var types = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
            foreach (var type in new[] { "post", "page" })
                Check(type + " 声明批注能力", () => Assert.True(types.Find(type)!.Supports.HasFlag(ContentFeature.EditorNotes)));
            var page = await store.SaveAsync(new ContentDraft("page")
            {
                Title = "页面私有批注",
                Slug = "editor-note-page",
                Status = ContentStatus.Draft,
                AuthorId = users.Editor.GetUserId(),
                CommentsOpen = false
            }, Ct);
            Assert.False(page.Vetoed);
            var pagePath = $"/api/v1/content/page/{page.Content!.Id}/notes";
            var pageNote = ApiClient.Json(await Note("POST", pagePath, new { body = "页面也支持批注" }, users.Editor, 201));
            await Note("GET", pagePath, null, users.Editor, 200);
            var noteUser = (await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAsync(users.Editor.GetUserId()!.Value, Ct))!;
            var candidates = ApiClient.Json(await Note("GET", pagePath + "/mentions?search=" + Uri.EscapeDataString(noteUser.DisplayName), null, users.Editor, 200));
            Check("提及候选只公开展示资料并带真实头像", () =>
            {
                var candidate = candidates.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetInt64() == noteUser.Id);
                Assert.Equal(noteUser.DisplayName, candidate.GetProperty("name").GetString());
                Assert.Equal(noteUser.Slug, candidate.GetProperty("slug").GetString());
                Assert.False(candidate.TryGetProperty("email", out _));
                Assert.False(candidate.TryGetProperty("roles", out _));
                Assert.False(candidate.TryGetProperty("userName", out _));
                var avatar = candidate.GetProperty("avatarUrl").GetString()!;
                Assert.StartsWith("https://secure.gravatar.com/avatar/", avatar, StringComparison.Ordinal);
                Assert.DoesNotContain(noteUser.Email, avatar, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(avatar, pageNote.GetProperty("avatarUrl").GetString());
            });
            var bySlug = ApiClient.Json(await Note("GET", pagePath + "/mentions?search=" + Uri.EscapeDataString(noteUser.Slug), null, users.Editor, 200));
            Check("提及支持公开短名", () => Assert.Contains(bySlug.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == noteUser.Id));
            var byEmail = ApiClient.Json(await Note("GET", pagePath + "/mentions?search=" + Uri.EscapeDataString(noteUser.Email), null, users.Editor, 200));
            Check("提及不可按邮箱探查", () => Assert.Equal(0, byEmail.GetProperty("total").GetInt32()));
            await Note("GET", pagePath + "/mentions", null, null, 401);
            await Note("GET", pagePath + "/mentions?search=" + new string('x', 201), null, users.Editor, 400);
            var pageRootPath = pagePath + "/" + pageNote.GetProperty("id").GetInt64();
            pageNote = ApiClient.Json(await Note("PUT", pageRootPath, new { status = "approved", version = pageNote.GetProperty("version").GetInt32() }, users.Editor, 200));
            pageNote = ApiClient.Json(await Note("PUT", pageRootPath, new { status = "pending", version = pageNote.GetProperty("version").GetInt32() }, users.Editor, 200));
            var pageEvents = ApiClient.Json(await Note("GET", pagePath, null, users.Editor, 200));
            Check("按钮重开保留根原文并追加空状态记录", () =>
            {
                Assert.Equal("页面也支持批注", pageNote.GetProperty("body").GetString());
                var reopenedEvent = pageEvents.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("statusChange").GetString() == "reopen");
                Assert.Equal("", reopenedEvent.GetProperty("body").GetString());
            });

            await Note("DELETE", pagePath + "/" + pageNote.GetProperty("id").GetInt64() + "?version=" + pageNote.GetProperty("version").GetInt32(), null, users.Editor, 204);
        }
        await Note("GET", $"/api/v1/content/visibility-internal/{contents[4].Id}/notes", null, users.Admin, 404);
        var deletedIds = reopenedPage.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetInt64()).ToArray();
        await Note("DELETE", rootPath + "?version=" + root.GetProperty("version").GetInt32(), null, users.Author, 204);
        foreach (var id in deletedIds)
            await Note("GET", path + "/" + id, null, users.Admin, 404);
        var empty = ApiClient.Json(await Note("GET", path, null, users.Admin, 200));
        Check("根删除级联", () => Assert.Equal(0, empty.GetProperty("total").GetInt32()));
        await CheckIsolationAsync();
        await Note("DELETE", foreignPath + "/" + foreignId + "?version=" + foreignRoot.GetProperty("version").GetInt32(), null, users.Editor, 204);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        void Check(string label, Action assertion)
        {
            var error = Record.Exception(assertion);
            if (error is not null)
                failures.Add(label + ": " + error.Message);
        }
        async Task<TestResponse> Note(string method, string url, object? body, ClaimsPrincipal? user, int expected)
        {
            var response = method == "GET"
                ? await ApiClient.GetAsync(site, url, user, cancellationToken: Ct)
                : await ApiClient.SendAsync(site, method, url, body, user, cancellationToken: Ct);
            Check(method + " " + url, () => Assert.Equal(expected, response.StatusCode));
            Check("批注禁止缓存 " + method + " " + url, () => Assert.Contains("no-store", response.Headers.CacheControl.ToString(), StringComparison.Ordinal));
            return response;
        }
        void CheckRoot(JsonElement item, string status) => Check("根批注保留原文和原作者 " + status, () =>
        {
            Assert.Equal(status, item.GetProperty("status").GetString());
            Assert.Equal(originalBody, item.GetProperty("body").GetString());
            Assert.Equal(originalAuthor, item.GetProperty("authorName").GetString());
            Assert.Equal(users.Author.GetUserId(), item.GetProperty("userId").GetInt64());
        });
        void CheckEvent(JsonElement item, string action, ClaimsPrincipal actor, string body) => Check("状态事件 " + action, () =>
        {
            Assert.Equal(action, item.GetProperty("statusChange").GetString());
            Assert.Equal(rootId, item.GetProperty("parentId").GetInt64());
            Assert.Equal(actor.GetUserId(), item.GetProperty("userId").GetInt64());
            Assert.Equal(body, item.GetProperty("body").GetString());
        });
        async Task CheckIsolationAsync()
        {
            await using var scope = site.CreateScope();
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var count = await comments.CountsAsync([content.Id], Ct);
            Check("普通评论计数不变", () => Assert.Equal(publicComments.Count, count[content.Id]));
            var thread = await Assert.IsAssignableFrom<ICommentThreadStore>(comments).QueryThreadAsync(new(content.Id), Ct);
            Check("普通评论线程不变", () =>
            {
                Assert.Equal(publicComments.Count, thread.Total);
                Assert.Equal(publicComments.Count, thread.ApprovedCount);
                Assert.Equal(publicComments.Select(item => item.Id), thread.Items.Select(item => item.Comment.Id));
                Assert.All(thread.Items, item => Assert.Empty(item.Replies));
            });
            var locations = await Assert.IsAssignableFrom<ICommentLocationStore>(comments).LocateAsync(new([rootId, replyId, publicComments[0].Id]), Ct);
            Check("普通评论定位隔离", () => Assert.Equal(publicComments[0].Id, Assert.Single(locations).Key));
            var notePage = await scope.ServiceProvider.GetRequiredService<IEditorNoteStore>().QueryAsync(content.Id, cancellationToken: Ct);
            foreach (var id in notePage.Items.Select(item => item.Id).Concat([rootId, replyId]).Distinct())
            {
                var invisible = await comments.GetAsync(id, Ct);
                Check("普通存储不读批注 " + id, () => Assert.Null(invisible));
                foreach (var user in new ClaimsPrincipal?[] { null, users.Admin })
                {
                    var response = await ApiClient.GetAsync(site, "/api/v1/comments/" + id, user, cancellationToken: Ct);
                    Check("公开单读隔离 " + id, () => Assert.Equal(404, response.StatusCode));
                }
                var moderation = await ApiClient.SendAsync(site, "PATCH", $"/api/v1/comments/{id}/status", new { status = "approved" }, users.Admin, cancellationToken: Ct);
                Check("审核路径隔离 " + id, () => Assert.Equal(404, moderation.StatusCode));
                var deletion = await ApiClient.SendAsync(site, "DELETE", $"/api/v1/comments/{id}", user: users.Admin, cancellationToken: Ct);
                Check("普通删除路径隔离 " + id, () => Assert.Equal(404, deletion.StatusCode));
            }
            var visible = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/comments?contentId={content.Id}", cancellationToken: Ct));
            Check("公开列表仍为原评论", () => CheckPage(visible, publicComments.Count, publicComments));
            var moderated = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/comments?pageSize=500", users.Admin, cancellationToken: Ct));
            Check("审核列表仍为原计数", () => Assert.Equal(72, moderated.GetProperty("total").GetInt32()));
            var pending = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/comments?status=pending&pageSize=500", users.Admin, cancellationToken: Ct));
            Check("待审列表仍为原计数", () => Assert.Equal(7, pending.GetProperty("total").GetInt32()));
            foreach (var comment in publicComments)
            {
                var retained = await comments.GetAsync(comment.Id, Ct);
                Check("原评论保留 " + comment.Id, () => Assert.NotNull(retained));
            }
        }
    }

    private static void CheckPage(JsonElement page, int total, IEnumerable<Comment> expected)
    {
        Assert.Equal(total, page.GetProperty("total").GetInt32());
        Assert.Equal(expected.Select(comment => comment.Id), page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetInt64()));
    }
}

/// <summary>公开评论场景专用内容类型与当前身份权限钩子。</summary>
public sealed class PublicCommentVisibilityPlugin : Plugin
{
    /// <summary>注册非公开评论类型及可替换查询的权限过滤器。</summary>
    /// <param name="shell">站点构建器。</param>
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("visibility-internal", type => type.Label("内部评论内容").Supports(ContentFeature.Title | ContentFeature.Author | ContentFeature.Comments));
        shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, context) =>
        {
            if (context.User.HasClaim("visibility-replace", "yes"))
            {
                var root = rows.Expression;
                while (root is MethodCallExpression call)
                    root = call.Arguments[0];
                return rows.Provider.CreateQuery<IContentRow>(root);
            }
            return context.User.Identity?.Name == "admin" || context.User.IsSystem()
                ? rows : rows.Where(static row => row.Title != "visibility-hook-hidden");
        }, id: "public-comment-visibility");
    }
}
