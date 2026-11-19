using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Modules.Comments;
using NetPress.Modules.Feeds;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 密码保护与置顶、REST 字段与常规设置，以及主查询和留言的访问权限。
/// </summary>
public sealed partial class ContentVisibilityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 密码去空白置顶只对文章前台先出密码表单输对了记在cookie里()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(FeedsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var clock = factory.Fixture.Clock;

        // —— 步骤：密码去空白，置顶只对文章，置顶排最前 ——
        var first = await SaveAsync(store, new ContentDraft("post") { Title = "最早", Status = ContentStatus.Published, Sticky = true });
        clock.Advance(TimeSpan.FromMinutes(1));
        var secret = await SaveAsync(store, new ContentDraft("post") { Title = "有密码", Status = ContentStatus.Published, Password = "  秘密  " });
        clock.Advance(TimeSpan.FromMinutes(1));
        var latest = await SaveAsync(store, new ContentDraft("post") { Title = "最新", Status = ContentStatus.Published });
        var page = await SaveAsync(store, new ContentDraft("page") { Title = "页面", Slug = "about", Status = ContentStatus.Published, Sticky = true, Password = " " });

        Assert.True(first.Sticky);
        Assert.False(page.Sticky);          // 页面没声明可置顶
        Assert.Null(page.Password);         // 空白当没设
        Assert.Equal("秘密", secret.Password);
        Assert.True(secret.IsProtected);
        Assert.False(latest.IsProtected);

        // 首页：置顶的排最前，其余仍按时间倒序；档案页不受影响
        var front = await store.QueryAsync(ContentQuery.FromRoute(new NetPress.Routing.RouteValues { Kind = NetPress.Routing.RouteKind.FrontPage, Path = "/", Types = ["post"], Page = 1 }), Ct);
        Assert.Equal(["最早", "最新", "有密码"], front.Items.Select(static c => c.Title));
        var archive = await store.QueryAsync(new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published] }, Ct);
        Assert.Equal(["最新", "有密码", "最早"], archive.Items.Select(static c => c.Title));
        var sticky = await store.QueryAsync(new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], Sticky = true }, Ct);
        Assert.Equal(["最早"], sticky.Items.Select(static c => c.Title));
        var plain = await store.QueryAsync(new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], Sticky = false }, Ct);
        Assert.Equal(2, plain.Total);

        // 取消置顶、去掉密码
        var updated = await SaveAsync(store, first.ToDraft() with { Sticky = false, Version = first.Version });
        Assert.False(updated.Sticky);
        var opened = await SaveAsync(store, secret.ToDraft() with { Password = "", Version = secret.Version });
        Assert.Null(opened.Password);

        // —— 步骤：前台密码保护的内容先出密码表单 ——
        var protectedPost = await SaveAsync(store, new ContentDraft("post") { Title = "机密", Slug = "secret", Status = ContentStatus.Published, Password = "open-sesame", Excerpt = "真正的摘要", Body = BlockTree.FromText("机密正文") });
        await SaveAsync(store, new ContentDraft("page") { Title = "机密页面", Slug = "protected-page", Status = ContentStatus.Published, Password = "open-sesame", Body = BlockTree.FromText("机密页面正文") });

        var locked = await site.SendAsync("/secret", Ct);
        Assert.Equal(200, locked.StatusCode);
        Assert.Contains("class=\"post-password-form\"", locked.Body, StringComparison.Ordinal);
        Assert.Contains("action=\"" + ContentPassword.FormAction + "\"", locked.Body, StringComparison.Ordinal);
        Assert.Contains(ContentPassword.ProtectedExcerpt, locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("机密正文", locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("真正的摘要", locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("post-password-form-invalid-password", locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"comments\"", locked.Body, StringComparison.Ordinal);
        using (var passwordForm = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(locked.Body))
        {
            Assert.True(passwordForm.QuerySelector(".post-password-form input[name=password]")!.HasAttribute("required"));
        }

        // 首页列表里摘要也换成那句
        var frontPage = await site.SendAsync("/", Ct);
        Assert.Contains(ContentPassword.ProtectedExcerpt, frontPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("真正的摘要", frontPage.Body, StringComparison.Ordinal);

        var token = TokenPattern().Match(locked.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var csrf = ApiClient.Cookie(locked, "np_csrf");

        // 即使绕过浏览器必填校验直接提交空值，服务端仍不能解锁正文。
        var empty = await PostPasswordAsync(site, token, csrf, "", "/secret");
        Assert.Equal(StatusCodes.Status302Found, empty.StatusCode);
        Assert.DoesNotContain(empty.Headers["Set-Cookie"], value => value is not null && value.StartsWith(ContentPassword.CookieName + "=", StringComparison.Ordinal));
        var emptyLocked = await site.SendAsync("/secret", Ct);
        Assert.DoesNotContain("机密正文", emptyLocked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("真正的摘要", emptyLocked.Body, StringComparison.Ordinal);

        // —— 步骤：输错还是锁着，输对了记在 cookie 里 ——
        // 输错：cookie 里是错密码，还是锁着
        var wrong = await PostPasswordAsync(site, token, csrf, "nope", "/secret");
        Assert.Equal(StatusCodes.Status302Found, wrong.StatusCode);
        Assert.Equal("/secret", wrong.Headers.Location.ToString());
        var wrongCookie = ApiClient.Cookie(wrong, ContentPassword.CookieName);
        var stillLocked = await site.SendAsync(new TestRequest("/secret")
        {
            Headers = ApiClient.Headers(("Cookie", wrongCookie), ("Referer", "http://localhost/secret")),
        }, Ct);
        Assert.Contains("post-password-form", stillLocked.Body, StringComparison.Ordinal);
        Assert.Contains("post-password-form-invalid-password", stillLocked.Body, StringComparison.Ordinal);
        using (var retry = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(stillLocked.Body))
        {
            Assert.NotNull(retry.QuerySelector("form.post-password-form.password-form-error"));
            var describedBy = retry.QuerySelector(".post-password-form input[name=password]")!.GetAttribute("aria-describedby");
            Assert.NotNull(describedBy);
            Assert.Equal("密码无效。", retry.GetElementById(describedBy)!.TextContent);
        }

        var unrelated = await site.SendAsync(new TestRequest("/secret")
        {
            Headers = ApiClient.Headers(("Cookie", wrongCookie), ("Referer", "http://localhost/about")),
        }, Ct);
        Assert.DoesNotContain("post-password-form-invalid-password", unrelated.Body, StringComparison.Ordinal);

        // 输对：带着 cookie 再来就看得到正文，摘要也是真的
        var right = await PostPasswordAsync(site, token, csrf, "open-sesame", "/secret");
        Assert.Equal(StatusCodes.Status302Found, right.StatusCode);
        var postpass = ApiClient.Cookie(right, ContentPassword.CookieName);
        Assert.NotEmpty(postpass);
        var unlocked = await site.SendAsync(new TestRequest("/secret") { Headers = ApiClient.Headers(("Cookie", postpass)) }, Ct);
        Assert.Contains("<p>机密正文</p>", unlocked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("post-password-form", unlocked.Body, StringComparison.Ordinal);
        var frontUnlocked = await site.SendAsync(new TestRequest("/") { Headers = ApiClient.Headers(("Cookie", postpass)) }, Ct);
        Assert.Contains("真正的摘要", frontUnlocked.Body, StringComparison.Ordinal);

        // 同密码的无评论页面也能解锁，后续没有 Cookie 的访客仍只能看到表单。
        var passwordCookie = ApiClient.Headers(("Cookie", postpass));
        var unlockedPage = await ApiClient.GetAsync(site, "/protected-page", headers: passwordCookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, unlockedPage.StatusCode);
        Assert.Contains("<p>机密页面正文</p>", unlockedPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"comments\"", unlockedPage.Body, StringComparison.Ordinal);
        Assert.Contains("private", unlockedPage.Headers.GetCommaSeparatedValues("Cache-Control"));
        Assert.Contains("no-store", unlockedPage.Headers.GetCommaSeparatedValues("Cache-Control"));
        Assert.Contains("Cookie", unlockedPage.Headers.Vary.ToString(), StringComparison.OrdinalIgnoreCase);
        var lockedPage = await site.SendAsync("/protected-page", Ct);
        Assert.Contains("post-password-form", lockedPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("机密页面正文", lockedPage.Body, StringComparison.Ordinal);

        var apiPath = $"/api/v1/content/post/{protectedPost.Id}";
        var cookieResponse = await ApiClient.GetAsync(site, apiPath, headers: passwordCookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, cookieResponse.StatusCode);
        Assert.Equal("真正的摘要", ApiClient.Json(cookieResponse).GetProperty("excerpt").GetString());
        var wrongWithCookie = await ApiClient.GetAsync(site, apiPath + "?password=nope", headers: passwordCookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, wrongWithCookie.StatusCode);

        // 共享订阅按请求处理密码，匿名请求不会收到已解锁的摘要或全文。
        var settings = scope.ServiceProvider.GetRequiredService<ISettingStore>();
        foreach (var fullText in new[] { false, true })
        {
            await settings.SaveAsync(FeedSettings.Key, JsonSerializer.SerializeToElement(new { fullText }), cancellationToken: Ct);
            foreach (var path in new[] { "/feed", "/feed/atom" })
            {
                var readable = await site.SendAsync(new TestRequest(path) { Headers = ApiClient.Headers(("Cookie", postpass)) }, Ct);
                Assert.Equal(200, readable.StatusCode);
                Assert.Contains("真正的摘要", readable.Body, StringComparison.Ordinal);
                Assert.Equal(fullText, readable.Body.Contains("机密正文", StringComparison.Ordinal));
                Assert.Contains("private", readable.Headers.CacheControl.ToString(), StringComparison.Ordinal);
                Assert.Contains("no-store", readable.Headers.CacheControl.ToString(), StringComparison.Ordinal);
                Assert.Contains("Cookie", readable.Headers.Vary.ToString(), StringComparison.OrdinalIgnoreCase);

                var redacted = await site.SendAsync(path, Ct);
                Assert.Equal(200, redacted.StatusCode);
                Assert.Contains("机密", redacted.Body, StringComparison.Ordinal);
                Assert.DoesNotContain("真正的摘要", redacted.Body, StringComparison.Ordinal);
                Assert.DoesNotContain("机密正文", redacted.Body, StringComparison.Ordinal);
            }
        }

        // 没有防伪令牌不收
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, ContentPassword.FormAction, new Dictionary<string, string>(StringComparer.Ordinal) { ["password"] = "open-sesame" }, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task REST的密码与置顶字段与常规设置读写()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        long id;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            id = (await SaveAsync(store, new ContentDraft("post") { Title = "公开的", Status = ContentStatus.Published, Excerpt = "受保护的摘要", Body = BlockTree.FromText("protected body") })).Id;
        }

        // —— 步骤：REST 的密码与置顶字段 ——
        // 编辑设密码并置顶
        const string password = "rest-open-sesame";
        var path = $"/api/v1/content/post/{id}";
        var customFields = new Dictionary<string, string[]>(StringComparer.Ordinal) { ["  来源  "] = ["", "中文😀", "<script>文本()</script>", "中文😀"] };
        var put = await ApiClient.SendAsync(site, "PUT", path, new { password, sticky = true, customFields }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, put.StatusCode);
        var edited = ApiClient.Json(put);
        Assert.True(edited.GetProperty("protected").GetBoolean());
        Assert.True(edited.GetProperty("sticky").GetBoolean());
        Assert.Equal(password, edited.GetProperty("password").GetString());
        Assert.Equal(customFields["  来源  "], edited.GetProperty("customFields").GetProperty("来源").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(JsonValueKind.Object, edited.GetProperty("fields").ValueKind);
        Assert.False(edited.GetProperty("fields").TryGetProperty("来源", out _));

        // 同一版本的条件请求仍按本次密码返回对应的正文，显式输错返回 403。
        var passwordPath = path + "?password=" + password;
        var unlockedResponse = await ApiClient.GetAsync(site, passwordPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, unlockedResponse.StatusCode);
        Assert.Contains("private", unlockedResponse.Headers.GetCommaSeparatedValues("Cache-Control"));
        Assert.Contains("no-store", unlockedResponse.Headers.GetCommaSeparatedValues("Cache-Control"));
        var withPassword = ApiClient.Json(unlockedResponse);
        Assert.Equal("protected body", withPassword.GetProperty("body").GetProperty("blocks")[0].GetProperty("attrs").GetProperty("text").GetString());
        Assert.Equal("受保护的摘要", withPassword.GetProperty("excerpt").GetString());
        Assert.False(withPassword.TryGetProperty("password", out _));
        Assert.False(withPassword.TryGetProperty("customFields", out _));
        Assert.DoesNotContain(password, unlockedResponse.Body, StringComparison.Ordinal);

        var etag = unlockedResponse.Headers.ETag.ToString();
        Assert.NotEmpty(etag);
        var conditional = ApiClient.Headers(("If-None-Match", etag));
        var anonymousResponse = await ApiClient.GetAsync(site, path, headers: conditional, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, anonymousResponse.StatusCode);
        Assert.Equal(etag, anonymousResponse.Headers.ETag.ToString());
        var anonymous = ApiClient.Json(anonymousResponse);
        Assert.True(anonymous.GetProperty("protected").GetBoolean());
        Assert.Equal(0, anonymous.GetProperty("body").GetProperty("blocks").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, anonymous.GetProperty("excerpt").ValueKind);
        Assert.False(anonymous.TryGetProperty("password", out _));
        Assert.False(anonymous.TryGetProperty("customFields", out _));
        var conditionalUnlocked = await ApiClient.GetAsync(site, passwordPath, headers: conditional, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, conditionalUnlocked.StatusCode);
        Assert.Equal(unlockedResponse.Body, conditionalUnlocked.Body);
        var wrongPassword = await ApiClient.GetAsync(site, path + "?password=nope", headers: conditional, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, wrongPassword.StatusCode);
        var reader = ApiClient.Json(await ApiClient.GetAsync(site, path, users.Subscriber, cancellationToken: Ct));
        Assert.False(reader.TryGetProperty("customFields", out _));

        // 列表筛选置顶
        var stickyResponse = await ApiClient.GetAsync(site, "/api/v1/content/post?sticky=true", cancellationToken: Ct);
        Assert.Contains("private", stickyResponse.Headers.GetCommaSeparatedValues("Cache-Control"));
        Assert.Contains("no-store", stickyResponse.Headers.GetCommaSeparatedValues("Cache-Control"));
        var stickyList = ApiClient.Json(stickyResponse);
        Assert.Equal(1, stickyList.GetProperty("total").GetInt32());
        Assert.False(stickyList.GetProperty("items")[0].TryGetProperty("customFields", out _));
        var plainList = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?sticky=false", cancellationToken: Ct));
        Assert.Equal(0, plainList.GetProperty("total").GetInt32());

        // 读取返回的版本标签仍可用来匹配写入，空串去掉密码。
        var clearedResponse = await ApiClient.SendAsync(site, "PUT", path, new { password = "" }, users.Editor, ApiClient.Headers(("If-Match", etag)), Ct);
        Assert.Equal(StatusCodes.Status200OK, clearedResponse.StatusCode);
        var cleared = ApiClient.Json(clearedResponse);
        Assert.False(cleared.GetProperty("protected").GetBoolean());
        Assert.True(cleared.GetProperty("sticky").GetBoolean());
        // PUT 省略元数据保留快照，显式空对象清空；拒绝写入不能偷改版本。
        Assert.Equal(customFields["  来源  "], cleared.GetProperty("customFields").GetProperty("来源").EnumerateArray().Select(value => value.GetString()));
        var version = cleared.GetProperty("version").GetInt32();
        var denied = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", new { version, customFields = new { 来源 = new[] { "越权" } } }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        var invalid = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", new { version, customFields = new { _private = new[] { "受保护" } } }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, invalid.StatusCode);
        var customClearedResponse = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", new { version, customFields = new Dictionary<string, string[]>(StringComparer.Ordinal) }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, customClearedResponse.StatusCode);
        var customCleared = ApiClient.Json(customClearedResponse);
        Assert.Empty(customCleared.GetProperty("customFields").EnumerateObject());
        Assert.Equal(version + 1, customCleared.GetProperty("version").GetInt32());
        var conflict = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", new { version, customFields = new { 来源 = new[] { "旧版本" } } }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);

        // 新稿仅用公开自定义字段建立内容 ID，正常保存与自动保存遵循同一授权。
        var createdResponse = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { status = "draft", customFields = new { 来源 = new[] { "新稿", "" } } }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, createdResponse.StatusCode);
        var createdCustom = ApiClient.Json(createdResponse);
        var newId = createdCustom.GetProperty("id").GetInt64();
        Assert.True(newId > 0);
        Assert.Equal(["新稿", ""], createdCustom.GetProperty("customFields").GetProperty("来源").EnumerateArray().Select(value => value.GetString()));
        var autoResponse = await ApiClient.SendAsync(site, "POST", $"/api/v1/content/post/{newId}/autosave", new { customFields = new { 来源 = new[] { "自动快照" } } }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, autoResponse.StatusCode);
        var autoCustom = ApiClient.Json(autoResponse);
        Assert.Equal(["自动快照"], autoCustom.GetProperty("customFields").GetProperty("来源").EnumerateArray().Select(value => value.GetString()));
        var afterAutosave = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{newId}", users.Author, cancellationToken: Ct));
        Assert.Equal(["新稿", ""], afterAutosave.GetProperty("customFields").GetProperty("来源").EnumerateArray().Select(value => value.GetString()));

        // —— 步骤：常规设置读写只改自己的属性 ——
        await using (var scope = site.CreateScope())
        {
            var general = scope.ServiceProvider.GetRequiredService<IGeneralSettings>();
            var raw = scope.ServiceProvider.GetRequiredService<ISettingStore>();

            var defaults = await general.GetAsync(Ct);
            Assert.Null(defaults.AdminEmail);
            Assert.False(defaults.Membership);
            Assert.Equal("subscriber", defaults.DefaultRole);
            Assert.Equal("yyyy年M月d日", defaults.DateFormat);
            Assert.Equal(DayOfWeek.Monday, defaults.WeekStart);

            using (var seeded = JsonDocument.Parse("""{"adminEmail":"a@example.com","foo":1}"""))
            {
                await raw.SaveAsync(GeneralSettings.Key, seeded.RootElement.Clone(), null, Ct);
            }

            var read = await general.GetAsync(Ct);
            Assert.Equal("a@example.com", read.AdminEmail);
            await general.SaveAsync(read with { Membership = true, DefaultRole = "author", TimeFormat = "h:mm tt", WeekStart = DayOfWeek.Sunday }, Ct);
            var after = await general.GetAsync(Ct);
            Assert.True(after.Membership);
            Assert.Equal("author", after.DefaultRole);
            Assert.Equal("h:mm tt", after.TimeFormat);
            Assert.Equal(DayOfWeek.Sunday, after.WeekStart);
            Assert.Equal("a@example.com", after.AdminEmail);
            var stored = (await raw.GetAsync(GeneralSettings.Key, Ct))!.Value;
            Assert.Equal(1, stored.GetProperty("foo").GetInt32());   // 别人的属性原样保留

            await general.SaveAsync(after with { AdminEmail = null }, Ct);
            Assert.Null((await general.GetAsync(Ct)).AdminEmail);
        }
    }

    [Fact]
    public async Task 主查询与留言按本人类型权限和真实密码凭据限制可见内容()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var roles = services.GetRequiredService<IRoleDirectory>();
        var store = services.GetRequiredService<IContentStore>();
        var comments = services.GetRequiredService<ICommentStore>();
        var options = services.GetRequiredService<ISiteOptions>();
        await options.SaveReadingAsync(new ReadingSettings { PostsPerPage = 1 }, Ct);
        await options.SaveDiscussionAsync(new DiscussionSettings { ModerateAll = true }, Ct);
        var postReader = await CreateReader("post");
        var pageReader = await CreateReader("page");
        var open = await Seed("post", "w14-open", "W14 Open");
        var locked = await Seed("post", "w14-locked", "Lockedtitle", password: "w14-password");
        var own = await Seed("post", "w14-own", "W14 Own Article", ContentStatus.Private);
        var other = await Seed("post", "w14-other", "W14 Other Article", ContentStatus.Private, users.Editor);
        var privatePage = await Seed("page", "w14-private-page", "W14 Private Page", ContentStatus.Private, users.Editor);

        // 每页一篇：隐藏的较新文章不能占用页额，也不能计入页数。
        await CheckHome(null, locked, open);
        await CheckHome(users.Subscriber, locked, open);
        await CheckHome(users.Author, own, locked, open);
        await CheckHome(postReader, other, own, locked, open);
        await CheckHome(pageReader, locked, open);

        // 混合类型搜索按内容类型授权，撤权后同一身份立即失去私密结果。
        var mixed = await ApiClient.GetAsync(site, "/search?q=w14", pageReader, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, mixed.StatusCode);
        Assert.Equal(privatePage.Slug, Assert.Single(ResultSlugs(mixed)));
        var mixedNext = await ApiClient.GetAsync(site, "/search/page/2?q=w14", pageReader, cancellationToken: Ct);
        Assert.Equal(open.Slug, Assert.Single(ResultSlugs(mixedNext)));
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/search/page/3?q=w14", pageReader, Ct)).StatusCode);
        await roles.RevokeAsync("w14-page-reader", [Capabilities.Content("page", Capabilities.ReadPrivate)], Ct);
        Assert.Equal(open.Slug, Assert.Single(ResultSlugs(await site.SendAsync("/search?q=w14", pageReader, Ct))));

        // 同一登录会话：锁定时只按标题匹配，提交密码后才按正文和摘要匹配。
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "w14-post-reader", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var auth = ApiClient.Cookie(login, "np_auth");
        var title = await Search("lockedtitle", auth);
        Assert.Equal(locked.Slug, Assert.Single(ResultSlugs(title)));
        Assert.Contains(ContentPassword.ProtectedExcerpt, title.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("lockedexcerpt", title.Body, StringComparison.Ordinal);
        Assert.Empty(ResultSlugs(await Search("lockedtitle")));
        foreach (var needle in new[] { "lockedbody", "lockedexcerpt" })
            Assert.Empty(ResultSlugs(await Search(needle, auth)));

        // 用普通文章的有效表单令牌改投，密码和私密权限仍按实际目标检查。
        var openForm = await ApiClient.GetAsync(site, "/w14-open", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
        var openToken = Token(openForm);
        var formCookies = auth + "; " + ApiClient.Cookie(openForm, "np_csrf");
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await SubmitForm(locked, openToken, formCookies, "locked-form-rejected")).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await SubmitJson(locked, postReader, "locked-json-rejected")).StatusCode);
        var guestForm = await site.SendAsync("/w14-open", Ct);
        Assert.Equal(StatusCodes.Status404NotFound, (await SubmitForm(own, Token(guestForm), ApiClient.Cookie(guestForm, "np_csrf"), "private-guest-rejected")).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await SubmitJson(own, users.Subscriber, "private-subscriber-rejected")).StatusCode);

        var privateForm = await ApiClient.GetAsync(site, "/w14-own", headers: ApiClient.Headers(("Cookie", formCookies)), cancellationToken: Ct);
        var readerWrite = await SubmitForm(own, Token(privateForm), formCookies, "private-reader-pending");
        Assert.Equal(StatusCodes.Status302Found, readerWrite.StatusCode);
        var redirect = readerWrite.Headers.Location.ToString();
        Assert.StartsWith("/w14-own?unapproved=", redirect, StringComparison.Ordinal);
        var readerComment = Assert.Single((await comments.QueryAsync(new CommentQuery { ContentId = own.Id }, Ct)).Items);
        Assert.Equal(CommentStatus.Pending, readerComment.Status);
        Assert.EndsWith($"#comment-{readerComment.Id}", redirect, StringComparison.Ordinal);
        var authorWrite = await SubmitJson(own, users.Author, "private-author-approved");
        Assert.Equal(StatusCodes.Status201Created, authorWrite.StatusCode);
        Assert.Equal(CommentStatus.Approved, ApiClient.Json(authorWrite).GetProperty("status").GetString());
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await SubmitJson(own, users.Author, "pending-json-rejected", readerComment.Id)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await SubmitForm(own, Token(privateForm), formCookies, "pending-form-rejected", readerComment.Id)).StatusCode);
        await comments.SetStatusAsync(readerComment.Id, CommentStatus.Approved, Ct);
        Assert.Equal(StatusCodes.Status201Created, (await SubmitJson(own, postReader, "approved-parent-reply", readerComment.Id)).StatusCode);

        var lockedPage = await ApiClient.GetAsync(site, "/w14-locked", headers: ApiClient.Headers(("Cookie", formCookies)), cancellationToken: Ct);
        var unlock = await PostPasswordAsync(site, Token(lockedPage), formCookies, "w14-password", "/w14-locked");
        Assert.Equal(StatusCodes.Status302Found, unlock.StatusCode);
        var unlockedCookies = formCookies + "; " + ApiClient.Cookie(unlock, ContentPassword.CookieName);
        foreach (var needle in new[] { "lockedbody", "lockedexcerpt" })
            Assert.Equal(locked.Slug, Assert.Single(ResultSlugs(await Search(needle, unlockedCookies))));
        Assert.Empty(ResultSlugs(await Search("lockedbody", auth)));
        var unlocked = await ApiClient.GetAsync(site, "/w14-locked", headers: ApiClient.Headers(("Cookie", unlockedCookies)), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, (await SubmitForm(locked, Token(unlocked), unlockedCookies, "unlocked-form-pending")).StatusCode);

        // 包含待审的后台存储计数证明被拒绝的请求未写入。
        var ownComments = await comments.QueryAsync(new CommentQuery { ContentId = own.Id }, Ct);
        Assert.Equal(3, ownComments.Total);
        Assert.Contains(ownComments.Items, item => item.Body == "approved-parent-reply" && item.ParentId == readerComment.Id);
        var accepted = Assert.Single((await comments.QueryAsync(new CommentQuery { ContentId = locked.Id }, Ct)).Items);
        Assert.Equal("unlocked-form-pending", accepted.Body);

        async Task<ClaimsPrincipal> CreateReader(string type)
        {
            var name = $"w14-{type}-reader";
            await roles.CreateAsync(name, name, [Capabilities.Content(type, Capabilities.ReadPrivate)], Ct);
            var saved = await services.GetRequiredService<IUserDirectory>().SaveAsync(new UserDraft
            {
                UserName = name,
                Email = $"{name}@example.com",
                Roles = [name]
            }, TestUsers.Password, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return NetPressClaims.ForUser(saved.User!.Id, name);
        }

        Task<Content> Seed(string type, string slug, string title, string status = ContentStatus.Published, ClaimsPrincipal? author = null, string? password = null)
        {
            factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            return SaveAsync(store, new ContentDraft(type)
            {
                Slug = slug,
                Title = title,
                Status = status,
                AuthorId = (author ?? users.Author).GetUserId(),
                Password = password,
                CommentsOpen = true,
                Body = password is null ? BlockTree.FromText(title) : BlockTree.FromText("lockedbody"),
                Excerpt = password is null ? null : "lockedexcerpt"
            });
        }

        async Task CheckHome(ClaimsPrincipal? user, params Content[] expected)
        {
            for (var i = 0; i < expected.Length; i++)
            {
                var page = await site.SendAsync(i == 0 ? "/" : $"/page/{i + 1}", user, Ct);
                Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
                Assert.Equal(expected[i].Slug, Assert.Single(ResultSlugs(page)));
                Assert.Contains($"第 {i + 1} / {expected.Length} 页", page.Body, StringComparison.Ordinal);
                Assert.Equal(i + 1 < expected.Length, page.Body.Contains($"rel=\"next\" href=\"/page/{i + 2}\"", StringComparison.Ordinal));
            }
            Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync($"/page/{expected.Length + 1}", user, Ct)).StatusCode);
        }

        Task<TestResponse> Search(string needle, string? cookies = null) => ApiClient.GetAsync(site, "/search?q=" + needle,
            headers: cookies is null ? null : ApiClient.Headers(("Cookie", cookies)), cancellationToken: Ct);

        Task<TestResponse> SubmitJson(Content target, ClaimsPrincipal user, string body, long? parentId = null) =>
            ApiClient.SendAsync(site, "POST", "/api/v1/comments", new { contentId = target.Id, body, parentId }, user, cancellationToken: Ct);

        Task<TestResponse> SubmitForm(Content target, string token, string cookies, string body, long? parentId = null) =>
            ApiClient.FormAsync(site, "/api/v1/comments/form", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["__RequestVerificationToken"] = token,
                ["contentId"] = target.Id.ToString(CultureInfo.InvariantCulture),
                ["returnUrl"] = "/" + target.Slug,
                ["authorName"] = "Guest",
                ["authorEmail"] = "w14-guest@example.com",
                ["body"] = body,
                ["parentId"] = parentId?.ToString(CultureInfo.InvariantCulture) ?? ""
            }, ApiClient.Headers(("Cookie", cookies)), Ct);

        static string Token(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var token = TokenPattern().Match(response.Body).Groups[1].Value;
            Assert.NotEmpty(token);
            return token;
        }

        static string[] ResultSlugs(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var document = new HtmlParser().ParseDocument(response.Body);
            return document.QuerySelectorAll("a[href^='/w14-']").Select(static link => link.GetAttribute("href")!.Trim('/')).Distinct(StringComparer.Ordinal).ToArray();
        }
    }

    private static async Task<Content> SaveAsync(IContentStore store, ContentDraft draft)
    {
        var result = await store.SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!;
    }

    private static Task<TestResponse> PostPasswordAsync(TestSite site, string token, string csrfCookie, string password, string returnUrl) =>
        ApiClient.FormAsync(site, ContentPassword.FormAction, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["__RequestVerificationToken"] = token,
            ["password"] = password,
            ["returnUrl"] = returnUrl,
        }, ApiClient.Headers(("Cookie", csrfCookie)), Ct);

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
