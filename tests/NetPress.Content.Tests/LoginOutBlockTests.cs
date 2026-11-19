using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站贯通登录区块、真实账号提交、作者候选权限与公开迁移。</summary>
public sealed class LoginOutBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 登录区块按访客切换且账号防伪作者选择和迁移保持契约()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var directory = services.GetRequiredService<IUserDirectory>();
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:loginout {"anchor":"login-link","className":"login-extra","redirectToCurrent":true,"metadata":{"name":"账号入口","bindings":{"future":{"source":"future/source","args":{"key":"scene"}}}},"future":{"keep":7},"style":{"spacing":{"padding":{"top":"12px"}},"typography":{"fontSize":"21px"},"elements":{"link":{"color":{"text":"#123456"},":hover":{"color":{"text":"#654321"}}}}}} /-->
            <!-- wp:loginout {"redirectToCurrent":false} /-->
            <!-- wp:loginout {"displayLoginAsForm":true,"redirectToCurrent":true} /-->
            <!-- wp:loginout {"displayLoginAsForm":true,"redirectToCurrent":false} /-->
            """);
        Assert.Equal(4, tree.Blocks.Count);
        Assert.All(tree.Blocks, static block => Assert.Equal("core/loginout", block.Type));
        Assert.True(tree.Blocks[0].Attrs!.Value.TryGetProperty("wpBindingDeclarations", out _), tree.Blocks[0].Attrs!.Value.GetRawText());
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "Login scene", Slug = "login-scene", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId()!.Value, Body = tree }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));

        const string current = "/login-scene?scene=1&next=2";
        var anonymous = await site.SendAsync(current, Ct);
        Assert.Equal(200, anonymous.StatusCode);
        Assert.Contains("no-store", anonymous.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        using var page = Parse(anonymous.Body);
        var blocks = page.QuerySelectorAll(".np-block-loginout");
        Assert.Equal(4, blocks.Length);
        Assert.All(blocks, static block => Assert.Contains("logged-out", block.ClassList));
        Assert.Equal("login-link", blocks[0].Id);
        Assert.Contains("login-extra", blocks[0].ClassList);
        Assert.Contains("padding-top:12px", blocks[0].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("font-size:21px", blocks[0].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("--np-loginout-link-color:#123456", blocks[0].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("--np-loginout-link-hover:#654321", blocks[0].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal("/account/login?returnUrl=" + Uri.EscapeDataString(current), blocks[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("/account/login", blocks[1].QuerySelector("a")!.GetAttribute("href"));
        var forms = page.QuerySelectorAll(".np-block-loginout form");
        Assert.Equal(2, forms.Length);
        var ids = forms.SelectMany(static form => form.QuerySelectorAll("[id]")).Select(static field => field.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        foreach (var form in forms)
        {
            Assert.Equal("/account/login", form.GetAttribute("action"));
            Assert.Equal("post", form.GetAttribute("method"), ignoreCase: true);
            Assert.Equal(current, form.QuerySelector("[name=returnUrl]")!.GetAttribute("value"));
            Assert.NotEmpty(form.QuerySelector("[name=__RequestVerificationToken]")!.GetAttribute("value")!);
            foreach (var field in form.QuerySelectorAll("[name=userName], [name=password]"))
            {
                Assert.True(field.HasAttribute("required"));
                Assert.NotNull(form.QuerySelector("label[for='" + field.Id + "']"));
            }
            Assert.Equal("checkbox", form.QuerySelector("[name=remember]")!.GetAttribute("type"));
        }
        var fields = Fields(forms[0]);
        fields["userName"] = "author";
        fields["password"] = TestUsers.Password;
        var csrf = ApiClient.Cookie(anonymous, "np_csrf");
        var headers = ApiClient.Headers(("Cookie", csrf));
        foreach (var token in new[] { "", "invalid-token" })
        {
            var rejected = new Dictionary<string, string>(fields);
            if (token.Length == 0)
                rejected.Remove("__RequestVerificationToken");
            else
                rejected["__RequestVerificationToken"] = token;
            Assert.Equal(400, (await ApiClient.FormAsync(site, "/account/login", rejected, headers, Ct)).StatusCode);
        }
        var wrong = await ApiClient.FormAsync(site, "/account/login", new Dictionary<string, string>(fields) { ["password"] = "wrong-password" }, headers, Ct);
        Assert.Equal(200, wrong.StatusCode);
        Assert.DoesNotContain(wrong.Headers.SetCookie, static cookie => cookie!.StartsWith("np_auth=", StringComparison.Ordinal));
        var login = await ApiClient.FormAsync(site, "/account/login", fields, headers, Ct);
        Assert.Equal(302, login.StatusCode);
        Assert.Equal(current, login.Headers.Location.ToString());
        Assert.DoesNotContain("expires=", Assert.Single(login.Headers.SetCookie, static cookie => cookie!.StartsWith("np_auth=", StringComparison.Ordinal))!, StringComparison.OrdinalIgnoreCase);
        var remembered = await ApiClient.FormAsync(site, "/account/login", new Dictionary<string, string>(fields) { ["remember"] = "1", ["returnUrl"] = "https://example.invalid/stolen" }, headers, Ct);
        Assert.Equal(302, remembered.StatusCode);
        Assert.Equal("/", remembered.Headers.Location.ToString());
        Assert.Contains("expires=", Assert.Single(remembered.Headers.SetCookie, static cookie => cookie!.StartsWith("np_auth=", StringComparison.Ordinal))!, StringComparison.OrdinalIgnoreCase);
        var auth = ApiClient.Cookie(login, "np_auth");
        var authenticated = await ApiClient.GetAsync(site, current, headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
        Assert.Contains("no-store", authenticated.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        using (var loggedIn = Parse(authenticated.Body))
        {
            var owners = loggedIn.QuerySelectorAll(".np-block-loginout");
            Assert.Equal(4, owners.Length);
            for (var i = 0; i < owners.Length; i++)
            {
                Assert.Contains("logged-in", owners[i].ClassList);
                Assert.Null(owners[i].QuerySelector("a, [name=userName], [name=password]"));
                var logout = owners[i].QuerySelector("form")!;
                Assert.Equal("/account/logout", logout.GetAttribute("action"));
                Assert.Equal("post", logout.GetAttribute("method"), ignoreCase: true);
                Assert.Contains("np-loginout-link", logout.QuerySelector("button")!.ClassList);
                Assert.Equal(i % 2 == 0 ? current : "/", Fields(logout)["returnUrl"]);
            }
            var logoutFields = Fields(owners[0].QuerySelector("form")!);
            var logoutHeaders = ApiClient.Headers(("Cookie", auth + "; " + ApiClient.Cookie(authenticated, "np_csrf")));
            foreach (var token in new[] { "", "invalid-token" })
            {
                var rejected = new Dictionary<string, string>(logoutFields);
                if (token.Length == 0)
                    rejected.Remove("__RequestVerificationToken");
                else
                    rejected["__RequestVerificationToken"] = token;
                Assert.Equal(400, (await ApiClient.FormAsync(site, "/account/logout", rejected, logoutHeaders, Ct)).StatusCode);
            }
            var logoutResult = await ApiClient.FormAsync(site, "/account/logout", logoutFields, logoutHeaders, Ct);
            Assert.Equal(302, logoutResult.StatusCode);
            Assert.Equal(current, logoutResult.Headers.Location.ToString());
            Assert.Equal("np_auth=", ApiClient.Cookie(logoutResult, "np_auth"));
            logoutFields["returnUrl"] = "//example.invalid/stolen";
            Assert.Equal("/", (await ApiClient.FormAsync(site, "/account/logout", logoutFields, logoutHeaders, Ct)).Headers.Location.ToString());
        }

        // 预览始终是只读已登录示意，不生成真实表单或令牌。
        var renderer = services.GetRequiredService<IBlockRenderer>();
        foreach (var block in tree.Blocks)
        {
            using var preview = Parse((await renderer.RenderBlockAsync(block, new BlockRenderOptions { Preview = true }, Ct)).Html.Value);
            Assert.NotNull(preview.QuerySelector(".logged-in a[href='#login-pseudo-link']"));
            Assert.Null(preview.QuerySelector("form, input"));
            var apiPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = new { contentType = "post", draft = new { title = "新文章" } } }, users.Admin, cancellationToken: Ct);
            Assert.Equal(200, apiPreview.StatusCode);
            using var parsed = Parse(ApiClient.Json(apiPreview).GetProperty("html").GetString()!);
            Assert.NotNull(parsed.QuerySelector(".logged-in a[href='#login-pseudo-link']"));
            Assert.Null(parsed.QuerySelector("form, input"));
        }

        // 作者选项只暴露公开名称；角色和搜索均须先于分页生效。
        var roles = services.GetRequiredService<IRoleDirectory>();
        await roles.CreateAsync("scene-writer", "场景作者", [Capabilities.Content("post", Capabilities.Edit)], Ct);
        var custom = await SeedAsync("private-login-probe", "PublicWriter%_", "scene-writer");
        var second = await SeedAsync("another-private-login", "PublicWriterTwo", "scene-writer");
        await SeedAsync("private-no-author", "PublicWriterHidden", CoreRoles.Subscriber);
        Assert.Equal(401, (await ApiClient.GetAsync(site, "/api/v1/users/authors", cancellationToken: Ct)).StatusCode);
        Assert.Equal(403, (await ApiClient.GetAsync(site, "/api/v1/users/authors", users.Subscriber, cancellationToken: Ct)).StatusCode);
        foreach (var principal in new[] { users.Admin, users.Editor, users.Author, users.Contributor, NetPressClaims.ForUser(custom.Id, custom.UserName) })
        {
            var response = await ApiClient.GetAsync(site, "/api/v1/users/authors?search=publicwriter&page=1&pageSize=1", principal, cancellationToken: Ct);
            Assert.Equal(200, response.StatusCode);
            var options = ApiClient.Json(response);
            Assert.Equal(2, options.GetProperty("total").GetInt32());
            Assert.Equal(1, options.GetProperty("page").GetInt32());
            Assert.Equal(1, options.GetProperty("pageSize").GetInt32());
            var option = Assert.Single(options.GetProperty("items").EnumerateArray());
            Assert.Equal(new[] { "id", "name" }, option.EnumerateObject().Select(static property => property.Name));
        }
        var next = await AuthorOptionsAsync("publicwriter", 2);
        Assert.Equal(second.Id, Assert.Single(next.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        foreach (var query in new[] { "private-login-probe", "private-login-probe@example.com" })
            Assert.Equal(0, (await AuthorOptionsAsync(query)).GetProperty("total").GetInt32());
        foreach (var query in new[] { "%", "_", "PUBLICWRITER%_" })
            Assert.Equal(custom.Id, Assert.Single((await AuthorOptionsAsync(query)).GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        var allAuthors = await AuthorOptionsAsync("");
        Assert.DoesNotContain(allAuthors.GetProperty("items").EnumerateArray(), option => option.GetProperty("id").GetInt64() == users.Subscriber.GetUserId());
        Assert.Contains(allAuthors.GetProperty("items").EnumerateArray(), option => option.GetProperty("id").GetInt64() == users.Admin.GetUserId());
        var oldSearch = await directory.QueryAsync(new UserQuery { Search = "private-login-probe@example.com", Role = "scene-writer" }, Ct);
        Assert.Equal(custom.Id, Assert.Single(oldSearch.Items).Id);
        var combined = new UserQuery { Search = "private", DisplayNameSearch = "publicwriter", Role = "scene-writer", Roles = ["scene-writer", CoreRoles.Author], Ids = [custom.Id, second.Id], ExcludeIds = [custom.Id], PageSize = 1 };
        var filtered = await directory.QueryAsync(combined, Ct);
        Assert.Equal(1, filtered.Total);
        Assert.Equal(second.Id, Assert.Single(filtered.Items).Id);
        Assert.Empty((await directory.QueryAsync(combined with { Role = CoreRoles.Author }, Ct)).Items);

        // 公开 WXR 不带运行时状态，移除私有树后仍完整恢复未知属性和绑定声明。
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == "login-scene");
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(4, markup.Split("<!-- wp:loginout", StringSplitOptions.None).Length - 1);
        Assert.Equal(4, markup.Split("/-->", StringSplitOptions.None).Length - 1);
        foreach (var runtime in new[] { "<form", "<input", "__RequestVerificationToken", "np_auth", "login-pseudo-link", "wpBindingDeclarations" })
            Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "login-restored";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "login-restored", Ct))!;
        Assert.Equal(4, restored.Body.Blocks.Count);
        for (var i = 0; i < tree.Blocks.Count; i++)
        {
            Assert.Equal("core/loginout", restored.Body.Blocks[i].Type);
            foreach (var attr in tree.Blocks[i].Attrs!.Value.EnumerateObject())
                Assert.True(JsonElement.DeepEquals(attr.Value, restored.Body.Blocks[i].Attrs!.Value.GetProperty(attr.Name)), attr.Name);
        }

        var overrides = services.GetRequiredService<ITemplateOverrideStore>();
        Assert.False((await overrides.SaveAsync("aurora", "parts/loginout.liquid", "<span class=\"loginout-override\">{{ loginout.return_url }}</span>", Ct)).Vetoed);
        using var overridden = Parse((await site.SendAsync(current, Ct)).Body);
        Assert.Equal(4, overridden.QuerySelectorAll(".np-block-loginout .loginout-override").Length);

        async Task<User> SeedAsync(string name, string displayName, string role)
        {
            var result = await directory.SaveAsync(new UserDraft { UserName = name, Email = name + "@example.com", DisplayName = displayName, Slug = name, Roles = [role] }, TestUsers.Password, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.User!;
        }

        async Task<JsonElement> AuthorOptionsAsync(string search, int pageNumber = 1)
        {
            var result = await ApiClient.GetAsync(site, "/api/v1/users/authors?search=" + Uri.EscapeDataString(search) + "&page=" + pageNumber + "&pageSize=" + (search.Length == 0 ? "100" : "1"), users.Author, cancellationToken: Ct);
            Assert.Equal(200, result.StatusCode);
            return ApiClient.Json(result);
        }
    }

    private static Dictionary<string, string> Fields(IElement form) => form.QuerySelectorAll("input[type=hidden]").ToDictionary(static input => input.GetAttribute("name")!, static input => input.GetAttribute("value")!);
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}
