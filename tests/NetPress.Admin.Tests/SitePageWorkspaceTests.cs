using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>设计的页面目录、快速编辑与普通内容请求共用资源权限和版本。</summary>
public sealed class SitePageWorkspaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 页面目录查询与版本化快速编辑使用相同页面()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        Content front;
        Content child;
        Content future;
        Content protectedPage;
        DateTimeOffset scheduled;
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var settings = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            scheduled = now.AddDays(30);
            front = await SaveAsync(new ContentDraft("page")
            {
                Title = "W09 Front",
                Slug = "w09-a-front",
                Status = ContentStatus.Published,
                AuthorId = site.Admin.GetUserId(),
                PublishedAt = new DateTimeOffset(2025, 6, 11, 12, 0, 0, TimeSpan.Zero),
            });
            child = await SaveAsync(new ContentDraft("page")
            {
                Title = "W09 Child",
                Slug = "w09-z-child",
                Status = ContentStatus.Published,
                AuthorId = site.Editor.GetUserId(),
                ParentId = front.Id,
                CommentsOpen = false,
                PublishedAt = new DateTimeOffset(2025, 6, 11, 10, 0, 0, TimeSpan.Zero),
            });
            future = await SaveAsync(new ContentDraft("page")
            {
                Title = "W09 Future",
                Status = ContentStatus.Scheduled,
                AuthorId = site.Admin.GetUserId(),
                PublishedAt = scheduled,
            });
            protectedPage = await SaveAsync(new ContentDraft("page")
            {
                Title = "W09 Protected",
                Status = ContentStatus.Published,
                AuthorId = site.Admin.GetUserId(),
                Password = "only-fixture-secret",
            });
            await settings.SaveReadingAsync(new ReadingSettings { FrontPage = FrontPageMode.Page, FrontPageId = front.Id }, Ct);

            async Task<Content> SaveAsync(ContentDraft draft)
            {
                var result = await store.SaveAsync(draft, Ct);
                return Assert.IsType<Content>(result.Content);
            }
        }

        var pages = "/admin/site-editor/pages?q=W09&view=table";
        var defaults = await site.GetAsync(pages, site.Admin, Ct);
        var defaultChild = defaults.Body.IndexOf(Row(child), StringComparison.Ordinal);
        Assert.True(defaultChild >= 0 && defaults.Body.IndexOf(Row(front), StringComparison.Ordinal) > defaultChild);
        var sorted = await site.GetAsync(pages + "&dateFrom=2025-06-11&dateTo=2025-06-11&sortBy=slug&direction=desc&property=custom&property=parent", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, sorted.StatusCode);
        var frontRow = sorted.Body.IndexOf(Row(front), StringComparison.Ordinal);
        var childRow = sorted.Body.IndexOf(Row(child), StringComparison.Ordinal);
        Assert.True(childRow >= 0 && frontRow > childRow);
        Assert.DoesNotContain(Row(future), sorted.Body, StringComparison.Ordinal);
        var filtered = await site.GetAsync(pages + $"&author={site.Admin.GetUserId()}&authorOperator=exclude&pageStatus=published&sortBy=discussion&direction=asc", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, filtered.StatusCode);
        Assert.Contains(Row(child), filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(Row(front), filtered.Body, StringComparison.Ordinal);

        var ordinary = await site.GetAsync(Quick(child), site.Admin, Ct);
        Assert.True(Json(ordinary).GetProperty("canEditTemplate").GetBoolean());
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(Quick(front), site.Subscriber, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await UpdateAsync(front, site.Subscriber, new { commentsOpen = false })).StatusCode);
        Assert.False(Json(await site.GetAsync(Quick(front), site.Admin, Ct)).GetProperty("canEditTemplate").GetBoolean());
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await UpdateAsync(front, site.Admin, new { template = "other-page" })).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await UpdateAsync(front, site.Admin, new { parentId = child.Id })).StatusCode);
        var candidates = Json(await site.GetAsync(Quick(front) + "&parentSearch=Child", site.Admin, Ct));
        Assert.Empty(candidates.EnumerateArray());

        var protectedRead = await site.GetAsync(Quick(protectedPage), site.Admin, Ct);
        Assert.Equal("private, no-store", protectedRead.Headers.CacheControl.ToString());
        Assert.True(Json(protectedRead).GetProperty("hasPassword").GetBoolean());
        Assert.DoesNotContain("only-fixture-secret", protectedRead.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status200OK, (await UpdateAsync(protectedPage, site.Admin, new { status = ContentStatus.Private })).StatusCode);
        Assert.False(Json(await site.GetAsync(Quick(protectedPage), site.Admin, Ct)).GetProperty("hasPassword").GetBoolean());

        var saved = await UpdateAsync(future, site.Admin, new { status = ContentStatus.Draft });
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        Assert.True(Json(saved).GetProperty("publishedAt").GetDateTimeOffset() < scheduled);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, (await UpdateAsync(future, site.Admin, new { commentsOpen = false })).StatusCode);

        Task<TestResponse> UpdateAsync(Content content, ClaimsPrincipal user, object patch) =>
            site.Site.SendAsync(new TestRequest(Quick(content))
            {
                Method = "PUT",
                User = user,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(patch, patch.GetType(), JsonSerializerOptions.Web),
                Headers = new Dictionary<string, string> { ["If-Match"] = $"W/\"{content.Version}\"" },
            }, Ct);
    }

    private static string Quick(Content page) => $"/api/v1/content/page/{page.Id.ToString(CultureInfo.InvariantCulture)}?context=site-quick-edit";

    private static string Row(Content page) => $"data-page-id=\"{page.Id.ToString(CultureInfo.InvariantCulture)}\"";

    private static JsonElement Json(TestResponse response)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }
}
