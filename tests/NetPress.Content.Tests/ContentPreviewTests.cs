using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 一个站点验证未公开文章的固定链接与显式预览：普通地址读取已保存的内容，预览须能编辑，且可叠加自己的自动保存。
/// </summary>
public sealed class ContentPreviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 固定链接和显式预览按状态与能力放行()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string draftPath = "/hidden-draft";
        const string draftTitle = "Hidden Draft";
        const string draftText = "草稿里的正文";
        var draftId = await CreateAsync(site, users.Author, draftTitle, draftText, "draft");
        var previewPath = ContentPreview.Path(draftId);

        // 同一普通地址先由匿名访问，再由作者和编辑访问。
        var anonymous = await site.SendAsync(draftPath, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, anonymous.StatusCode);
        Assert.Contains("no-store", anonymous.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(draftPath, users.Subscriber, Ct)).StatusCode);
        foreach (var editor in new[] { users.Author, users.Editor })
            AssertProtectedPage(await site.SendAsync(draftPath, editor, Ct), draftTitle, draftText);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.SendAsync(previewPath, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(previewPath, users.Subscriber, Ct)).StatusCode);
        AssertProtectedPage(await site.SendAsync(previewPath, users.Author, Ct), draftTitle, draftText);

        // 作者有编辑自己草稿的能力，仍不能读取别人的草稿。
        var others = await CreateAsync(site, users.Editor, "Editors Draft", "正文", "draft");
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/editors-draft", users.Author, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(ContentPreview.Path(others), users.Author, Ct)).StatusCode);

        // 只有显式预览的开关会叠加自动保存；没有自动保存时回退到已保存的稿件。
        var autosavePath = ContentPreview.Path(draftId, autosave: true);
        AssertProtectedPage(await site.SendAsync(autosavePath, users.Author, Ct), draftTitle, draftText);
        const string autosaveTitle = "自动保存的标题";
        const string autosaveText = "自动保存的正文";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/content/post/{draftId}/autosave", new { title = autosaveTitle, text = autosaveText }, users.Author, cancellationToken: Ct)).StatusCode);
        AssertProtectedPage(await site.SendAsync(autosavePath, users.Author, Ct), autosaveTitle, autosaveText);
        foreach (var path in new[] { previewPath, draftPath + "?autosave=1" })
        {
            var stored = await site.SendAsync(path, users.Author, Ct);
            AssertProtectedPage(stored, draftTitle, draftText);
            Assert.DoesNotContain(autosaveTitle, stored.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(autosaveText, stored.Body, StringComparison.Ordinal);
        }

        // 投稿者可读自己的待审稿；批准排期后，需要已发布内容的编辑能力。
        const string submissionPath = "/submission";
        var submission = await CreateAsync(site, users.Contributor, "Submission", "待审正文", "pending");
        foreach (var editor in new[] { users.Contributor, users.Editor })
        {
            AssertProtectedPage(await site.SendAsync(submissionPath, editor, Ct), "Submission", "待审正文");
            AssertProtectedPage(await site.SendAsync(ContentPreview.Path(submission), editor, Ct), "Submission", "待审正文");
        }
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(submissionPath, Ct)).StatusCode);
        await UpdateAsync(submission, new { status = "scheduled", publishedAt = DateTimeOffset.UnixEpoch.AddYears(100) }, users.Editor);
        AssertProtectedPage(await site.SendAsync(submissionPath, users.Editor, Ct), "Submission", "待审正文");
        AssertProtectedPage(await site.SendAsync(ContentPreview.Path(submission), users.Editor, Ct), "Submission", "待审正文");
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(submissionPath, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(submissionPath, users.Contributor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(ContentPreview.Path(submission), users.Contributor, Ct)).StatusCode);

        // 公开文章改名时旧地址可跳转；转私密后，当前地址和旧地址都不再向匿名公开。
        var privateId = await CreateAsync(site, users.Author, "Private Article", "私密正文", "published");
        const string oldPath = "/private-article";
        const string privatePath = "/private-renamed";
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(oldPath, Ct)).StatusCode);
        AssertProtectedPage(await site.SendAsync(ContentPreview.Path(privateId), users.Author, Ct), "Private Article", "私密正文");
        await UpdateAsync(privateId, new { slug = "private-renamed" }, users.Author);
        var moved = await site.SendAsync(oldPath, Ct);
        Assert.Equal(StatusCodes.Status301MovedPermanently, moved.StatusCode);
        Assert.Equal(privatePath, moved.Headers.Location.ToString());
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(privatePath, Ct)).StatusCode);
        await UpdateAsync(privateId, new { status = "private" }, users.Author);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(privatePath, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(privatePath, users.Subscriber, Ct)).StatusCode);

        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        const string readerRole = "private-post-reader";
        await services.GetRequiredService<IRoleDirectory>().CreateAsync(readerRole, "仅读取私密文章", [Capabilities.Content("post", Capabilities.ReadPrivate)], Ct);
        var reader = await services.GetRequiredService<IUserDirectory>().SaveAsync(
            new UserDraft { UserName = "private-reader", Email = "private-reader@example.com", Roles = [readerRole] }, TestUsers.Password, Ct);
        Assert.False(reader.Vetoed);
        var privateReader = NetPressClaims.ForUser(reader.User!.Id, reader.User.UserName);

        foreach (var viewer in new[] { users.Author, privateReader })
        {
            AssertProtectedPage(await site.SendAsync(privatePath, viewer, Ct), "Private Article", "私密正文");
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(ContentPreview.Path(privateId), viewer, Ct)).StatusCode);
        }
        AssertProtectedPage(await site.SendAsync(ContentPreview.Path(privateId), users.Editor, Ct), "Private Article", "私密正文");
        foreach (var viewer in new[] { null, users.Editor })
        {
            var oldPrivate = await site.SendAsync(oldPath, viewer, Ct);
            Assert.Equal(StatusCodes.Status404NotFound, oldPrivate.StatusCode);
            Assert.Empty(oldPrivate.Headers.Location.ToString());
        }

        // 回收站和不存在的内容在预览中返回 404，编辑也不能通过普通地址读回收站。
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(ContentPreview.Path(999999), users.Editor, Ct)).StatusCode);
        await UpdateAsync(draftId, new { status = "trashed" }, users.Editor);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(previewPath, users.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(draftPath, users.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/_np/preview/abc", users.Editor, Ct)).StatusCode);

        // 路由能匹配不同年份，但私密文章只在准确的固定链接上读取。
        await SetStructureAsync("/%year%/%postname%/");
        var detail = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{privateId}", users.Editor, cancellationToken: Ct));
        AssertProtectedPage(await site.SendAsync(detail.GetProperty("url").GetString()!, privateReader, Ct), "Private Article", "私密正文");
        var wrongDate = await site.SendAsync("/1901/private-renamed/", users.Editor, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, wrongDate.StatusCode);
        Assert.Empty(wrongDate.Headers.Location.ToString());

        await SetStructureAsync("");
        var plainPath = $"/?p={privateId}";
        AssertProtectedPage(await site.SendAsync(plainPath, privateReader, Ct), "Private Article", "私密正文");
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(plainPath, Ct)).StatusCode);

        async Task UpdateAsync(long id, object change, ClaimsPrincipal user)
        {
            var response = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", change, user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        }

        async Task SetStructureAsync(string structure)
        {
            await site.Settings.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(new PermalinkSettings(structure, null, null)), null, Ct);
            services.GetRequiredService<PermalinkSettingsProvider>().Refresh();
        }
    }

    [Fact]
    public async Task 站点画布只向能编辑的用户展示口令页面正文()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string title = "Canvas Protected Page";
        const string text = "站点画布里的口令页面正文";
        const string nextPageText = "站点画布里的第二页正文";
        var body = new BlockTree { Blocks = [BlockTree.Paragraph(text), new Block { Type = "core/nextpage" }, BlockTree.Paragraph(nextPageText)] };
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/page",
            new { title, body, status = "published", password = "canvas-fixture" }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var page = ApiClient.Json(created);
        var id = page.GetProperty("id").GetInt64();
        var preview = ContentPreview.Path(id);
        var canvas = preview + "?editorCanvas=1";
        var contentCanvas = canvas + "&contentOnly=1";
        var permalink = page.GetProperty("url").GetString()!;
        var publicCanvas = QueryHelpers.AddQueryString(QueryHelpers.AddQueryString(permalink, "editorCanvas", "1"), "contentOnly", "1");

        foreach (var path in new[] { publicCanvas, preview, preview + "?contentOnly=1" })
        {
            var locked = await site.SendAsync(path, users.Editor, Ct);
            Assert.Equal(StatusCodes.Status200OK, locked.StatusCode);
            Assert.DoesNotContain(text, locked.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(nextPageText, locked.Body, StringComparison.Ordinal);
            Assert.Contains("class=\"site-header\"", locked.Body, StringComparison.Ordinal);
        }
        foreach (var path in new[] { canvas, contentCanvas })
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, (await site.SendAsync(path, Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(path, users.Subscriber, Ct)).StatusCode);
        }

        var template = await site.SendAsync(canvas, users.Editor, Ct);
        AssertProtectedPage(template, title, text);
        Assert.Contains("class=\"site-header\"", template.Body, StringComparison.Ordinal);
        Assert.Contains("class=\"site-footer\"", template.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(nextPageText, template.Body, StringComparison.Ordinal);

        var document = await site.SendAsync(contentCanvas, users.Editor, Ct);
        AssertProtectedPage(document, title, text);
        Assert.Contains($"<p>{nextPageText}</p>", document.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/_np/editor/styles.css\"", document.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"site-header\"", document.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"site-footer\"", document.Body, StringComparison.Ordinal);

        var trashed = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/page/{id}",
            new { status = "trashed" }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, trashed.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(canvas, users.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(contentCanvas, users.Editor, Ct)).StatusCode);
    }

    private static void AssertProtectedPage(TestResponse response, string title, string text)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.StartsWith("text/html", response.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains($"<h1>{title}</h1>", response.Body, StringComparison.Ordinal);
        Assert.Contains($"<p>{text}</p>", response.Body, StringComparison.Ordinal);
        Assert.Contains("no-store", response.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Equal("noindex", response.Headers["X-Robots-Tag"].ToString());
    }

    private static async Task<long> CreateAsync(TestSite site, ClaimsPrincipal user, string title, string text, string status)
    {
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title, text, status }, user, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        return ApiClient.Json(created).GetProperty("id").GetInt64();
    }
}
