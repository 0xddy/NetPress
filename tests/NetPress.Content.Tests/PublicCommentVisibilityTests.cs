using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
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
                var expected = i == 0 ? StatusCodes.Status200OK : StatusCodes.Status404NotFound;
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

        // 审核者列表、单读保留所有内容状态；树仍要求所属内容已发布。
        var moderatorPage = await List("?pageSize=500", users.Admin);
        Assert.Equal(72, moderatorPage.GetProperty("total").GetInt32());
        Assert.Equal(72, moderatorPage.GetProperty("items").GetArrayLength());
        for (var i = 0; i < contents.Count; i++)
        {
            await Status($"/api/v1/comments/{approved[i].Id}", StatusCodes.Status200OK, users.Admin);
            await Status($"/api/v1/comments/{pending[i].Id}", StatusCodes.Status200OK, users.Admin);
            await Status($"/api/v1/comments?contentId={contents[i].Id}", StatusCodes.Status200OK, users.Admin);
            await Status($"/api/v1/content/{contents[i].Type}/{contents[i].Id}/comments",
                contents[i].IsPublished ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, users.Admin);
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
