using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>密码保护与置顶（41 第 2 周）：存取与查询、前台密码表单与 cookie、REST 字段；常规设置的读写合并。</summary>
public sealed partial class ContentVisibilityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 密码去空白置顶只对文章置顶排最前()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var clock = factory.Fixture.Clock;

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
    }

    [Fact]
    public async Task 前台密码保护的内容先出密码表单输对了记在cookie里()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            await SaveAsync(store, new ContentDraft("post") { Title = "机密", Slug = "secret", Status = ContentStatus.Published, Password = "open-sesame", Excerpt = "真正的摘要", Body = BlockTree.FromText("机密正文") });
        }

        var locked = await site.SendAsync("/secret", Ct);
        Assert.Equal(200, locked.StatusCode);
        Assert.Contains("class=\"post-password-form\"", locked.Body, StringComparison.Ordinal);
        Assert.Contains("action=\"" + ContentPassword.FormAction + "\"", locked.Body, StringComparison.Ordinal);
        Assert.Contains(ContentPassword.ProtectedExcerpt, locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("机密正文", locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"comments\"", locked.Body, StringComparison.Ordinal);

        // 首页列表里摘要也换成那句
        var front = await site.SendAsync("/", Ct);
        Assert.Contains(ContentPassword.ProtectedExcerpt, front.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("真正的摘要", front.Body, StringComparison.Ordinal);

        var token = TokenPattern().Match(locked.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var csrf = ApiClient.Cookie(locked, "np_csrf");

        // 输错：cookie 里是错密码，还是锁着
        var wrong = await PostPasswordAsync(site, token, csrf, "nope", "/secret");
        Assert.Equal(StatusCodes.Status302Found, wrong.StatusCode);
        Assert.Equal("/secret", wrong.Headers.Location.ToString());
        var stillLocked = await site.SendAsync(new TestRequest("/secret") { Headers = ApiClient.Headers(("Cookie", ApiClient.Cookie(wrong, ContentPassword.CookieName))) }, Ct);
        Assert.Contains("post-password-form", stillLocked.Body, StringComparison.Ordinal);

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

        // 没有防伪令牌不收
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, ContentPassword.FormAction, new Dictionary<string, string>(StringComparer.Ordinal) { ["password"] = "open-sesame" }, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task REST的密码与置顶字段()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        long id;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            id = (await SaveAsync(store, new ContentDraft("post") { Title = "公开的", Status = ContentStatus.Published, Body = BlockTree.FromText("正文在这") })).Id;
        }

        // 编辑设密码并置顶
        var put = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", new { password = "pw", sticky = true }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, put.StatusCode);
        var edited = ApiClient.Json(put);
        Assert.True(edited.GetProperty("protected").GetBoolean());
        Assert.True(edited.GetProperty("sticky").GetBoolean());
        Assert.Equal("pw", edited.GetProperty("password").GetString());

        // 匿名：只知道受保护，正文与摘要没有；带 ?password= 对了就有
        var anonymous = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{id}", cancellationToken: Ct));
        Assert.True(anonymous.GetProperty("protected").GetBoolean());
        Assert.Equal(0, anonymous.GetProperty("body").GetProperty("blocks").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, anonymous.GetProperty("excerpt").ValueKind);
        Assert.False(anonymous.TryGetProperty("password", out _));
        var withPassword = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{id}?password=pw", cancellationToken: Ct));
        Assert.Equal(1, withPassword.GetProperty("body").GetProperty("blocks").GetArrayLength());
        Assert.False(withPassword.TryGetProperty("password", out _));

        // 列表筛选置顶
        var stickyList = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?sticky=true", cancellationToken: Ct));
        Assert.Equal(1, stickyList.GetProperty("total").GetInt32());
        var plainList = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?sticky=false", cancellationToken: Ct));
        Assert.Equal(0, plainList.GetProperty("total").GetInt32());

        // 空串去掉密码
        var cleared = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{id}", new { password = "" }, users.Editor, cancellationToken: Ct));
        Assert.False(cleared.GetProperty("protected").GetBoolean());
        Assert.True(cleared.GetProperty("sticky").GetBoolean());
    }

    [Fact]
    public async Task 常规设置读写只改自己的属性()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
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
