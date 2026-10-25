using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>分类目录 / 标签页（照 WordPress edit-tags.php / term.php）：左栏表单、分层列表与数量列、保存 / 删除 / 批量删除动作端点、编辑态、能力与 404。</summary>
public sealed partial class TermsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员打开分类页看到表单与空态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/terms/category?type=post", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;

        // 页头就是分类法名（同 WordPress「分类目录」）
        Assert.Contains("<h1 class=\"np-h1\">分类</h1>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/content/post\"", html, StringComparison.Ordinal);

        // 左栏表单：提交到动作端点、带防伪、名称必填、别名有归档前缀、父分类下拉、描述
        Assert.Contains("action=\"/admin/_actions/terms\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"taxonomy\" value=\"category\"", html, StringComparison.Ordinal);
        Assert.Contains("添加分类", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-term-name\"", html, StringComparison.Ordinal);
        Assert.Contains("/category/", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-term-parent\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-term-description\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"save\"", html, StringComparison.Ordinal);

        // 一条都没有：同 WordPress 只有表头与「未找到分类。」，不出搜索框与 tablenav
        Assert.Contains("未找到分类。", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"topLevel\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-term-q\"", html, StringComparison.Ordinal);

        // 扁平分类法没有「父标签」与「只看顶层」
        var tags = await site.GetAsync("/admin/terms/tag", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, tags.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">标签</h1>", tags.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-term-parent\"", tags.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"topLevel\"", tags.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 列表按层级缩进并把数量链到内容列表()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        long gear;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            gear = (await terms.SaveAsync(new TermDraft("category") { Name = "装备", Slug = "gear" }, Ct)).Term!.Id;
            await terms.SaveAsync(new TermDraft("category") { Name = "帐篷", Slug = "tent", ParentId = gear }, Ct);
            await terms.SaveAsync(new TermDraft("category") { Name = "随笔", Slug = "notes" }, Ct);
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = await contents.SaveAsync(
                new ContentDraft("post")
                {
                    Title = "一顶双人帐",
                    Status = ContentStatus.Published,
                    Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [gear] },
                },
                Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        var response = await site.GetAsync("/admin/terms/category?type=post", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;

        // 子术语排在父术语后面，并有缩进
        var parent = html.IndexOf("装备", StringComparison.Ordinal);
        var child = html.IndexOf("帐篷", StringComparison.Ordinal);
        Assert.True(parent > 0 && child > parent, "子术语应排在父术语之后");
        Assert.Contains("pg-terms__indent", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"pg-terms__col-slug\">gear</td>", html, StringComparison.Ordinal);

        // 有术语时：搜索框、两个筛选、按总数排序的表头、批量删除
        Assert.Contains("id=\"np-term-q\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"topLevel\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"hideEmpty\"", html, StringComparison.Ordinal);
        Assert.Contains("order=count", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\"", html, StringComparison.Ordinal);

        // 数量列链到内容列表并按这个术语筛选；0 条不给链接
        Assert.Contains("href=\"/admin/content/post?term.category=gear\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/admin/content/post?term.category=notes\"", html, StringComparison.Ordinal);

        // 行操作：编辑切到左栏、删除提交到隐藏表单
        Assert.Contains($"?edit={gear}", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{gear}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-confirm=\"挂着的内容不会被删，只是不再带这个术语。\"", html, StringComparison.Ordinal);

        // 「只看顶层」只留父术语
        var topLevel = await site.GetAsync("/admin/terms/category?topLevel=1", site.Admin, Ct);
        Assert.DoesNotContain(">帐篷</a>", topLevel.Body, StringComparison.Ordinal);

        // 「隐藏空分类」只留挂着内容的
        var hideEmpty = await site.GetAsync("/admin/terms/category?hideEmpty=1", site.Admin, Ct);
        Assert.DoesNotContain(">随笔</a>", hideEmpty.Body, StringComparison.Ordinal);
        Assert.Contains(">装备</a>", hideEmpty.Body, StringComparison.Ordinal);

        // 编辑态（照 term.php）：整页表单回填并带版本号，「更新」与删除
        var editing = await site.GetAsync($"/admin/terms/category?edit={gear}", site.Admin, Ct);
        Assert.Contains("<h1 class=\"np-h1\">编辑分类</h1>", editing.Body, StringComparison.Ordinal);
        Assert.Contains(">更新<", editing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("添加分类", editing.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"id\" value=\"{gear}\"", editing.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"装备\"", editing.Body, StringComparison.Ordinal);
        // 自己不在父分类候选里
        Assert.DoesNotContain($"<option value=\"{gear}\"", editing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 新建术语后出现在列表里()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (token, cookie) = await TokenAsync(site, "/admin/terms/category?type=post");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["taxonomy"] = "category",
            ["action"] = "save",
            ["name"] = "炉具与餐具",
            ["slug"] = "stoves",
            ["description"] = "炉头、气罐与锅具。",
            ["returnUrl"] = "/admin/terms/category?type=post",
            ["__RequestVerificationToken"] = token,
        };
        var saved = await site.FormAsync("/admin/_actions/terms", fields, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("/admin/terms/category?type=post", saved.Headers.Location.ToString());
        Assert.Contains(saved.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));

        var list = await site.GetAsync("/admin/terms/category?type=post", site.Admin, Ct);
        Assert.Contains("炉具与餐具", list.Body, StringComparison.Ordinal);
        Assert.Contains(">stoves</td>", list.Body, StringComparison.Ordinal);

        // 别名重复：存储层加后缀，不算出错
        fields["name"] = "另一个炉具";
        var again = await site.FormAsync("/admin/_actions/terms", fields, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, again.StatusCode);
        Assert.DoesNotContain("error=", again.Headers.Location.ToString(), StringComparison.Ordinal);
        var second = await site.GetAsync("/admin/terms/category", site.Admin, Ct);
        Assert.Contains(">stoves-2</td>", second.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 保存没通过时回到页面并列出原因()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (token, cookie) = await TokenAsync(site, "/admin/terms/category");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["taxonomy"] = "category",
            ["action"] = "save",
            ["name"] = "",
            ["returnUrl"] = "/admin/terms/category",
            ["__RequestVerificationToken"] = token,
        };

        // 名称空：端点自己拦下
        var empty = await site.FormAsync("/admin/_actions/terms", fields, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, empty.StatusCode);
        var emptyUrl = empty.Headers.Location.ToString();
        Assert.Contains("error=", emptyUrl, StringComparison.Ordinal);
        var emptyPage = await site.GetAsync(emptyUrl, site.Admin, Ct);
        Assert.Contains("np-errsum", emptyPage.Body, StringComparison.Ordinal);
        Assert.Contains("名称不能为空。", emptyPage.Body, StringComparison.Ordinal);

        // 别名不合法：存储层抛异常，原因照样带回页面
        fields["name"] = "装备";
        fields["slug"] = "a/b";
        var bad = await site.FormAsync("/admin/_actions/terms", fields, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, bad.StatusCode);
        var badPage = await site.GetAsync(bad.Headers.Location.ToString(), site.Admin, Ct);
        Assert.Contains("np-errsum", badPage.Body, StringComparison.Ordinal);
        Assert.Contains("不合法", badPage.Body, StringComparison.Ordinal);

        // 父术语不存在：被否决，原因来自 TermSaveResult
        fields["slug"] = "gear";
        fields["parentId"] = "9999";
        var vetoed = await site.FormAsync("/admin/_actions/terms", fields, site.Admin, Headers(cookie), Ct);
        var vetoedPage = await site.GetAsync(vetoed.Headers.Location.ToString(), site.Admin, Ct);
        Assert.Contains("np-errsum", vetoedPage.Body, StringComparison.Ordinal);
        Assert.Contains("父术语 9999 不存在", vetoedPage.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 删除术语后列表里不再有()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        long id;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            id = (await terms.SaveAsync(new TermDraft("category") { Name = "摄影", Slug = "photo" }, Ct)).Term!.Id;
        }

        var (token, cookie) = await TokenAsync(site, "/admin/terms/category");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["taxonomy"] = "category",
            ["action"] = "delete:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["returnUrl"] = $"/admin/terms/category?edit={id}",
            ["__RequestVerificationToken"] = token,
        };
        var deleted = await site.FormAsync("/admin/_actions/terms", fields, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, deleted.StatusCode);
        // 回列表时退出编辑态
        Assert.Equal("/admin/terms/category", deleted.Headers.Location.ToString());

        var list = await site.GetAsync("/admin/terms/category", site.Admin, Ct);
        Assert.DoesNotContain(">photo</td>", list.Body, StringComparison.Ordinal);
        Assert.Contains("未找到分类。", list.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 批量删除勾选的术语()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        long a, b;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            a = (await terms.SaveAsync(new TermDraft("tag") { Name = "露营", Slug = "camp" }, Ct)).Term!.Id;
            b = (await terms.SaveAsync(new TermDraft("tag") { Name = "徒步", Slug = "hike" }, Ct)).Term!.Id;
            await terms.SaveAsync(new TermDraft("tag") { Name = "摄影", Slug = "photo" }, Ct);
        }

        var (token, cookie) = await TokenAsync(site, "/admin/terms/tag");
        var body = string.Join('&', new[]
        {
            "taxonomy=tag",
            "action=delete",
            "ids=" + a.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "ids=" + b.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "returnUrl=" + Uri.EscapeDataString("/admin/terms/tag"),
            "__RequestVerificationToken=" + Uri.EscapeDataString(token),
        });
        var deleted = await site.Site.SendAsync(new NetPress.Testing.TestRequest("/admin/_actions/terms")
        {
            Method = "POST",
            User = site.Admin,
            Body = body,
            ContentType = "application/x-www-form-urlencoded",
            Headers = Headers(cookie),
        }, Ct);
        Assert.Equal(StatusCodes.Status302Found, deleted.StatusCode);
        Assert.Equal("/admin/terms/tag", deleted.Headers.Location.ToString());
        Assert.Contains(deleted.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));

        var list = await site.GetAsync("/admin/terms/tag", site.Admin, Ct);
        Assert.DoesNotContain(">camp</td>", list.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">hike</td>", list.Body, StringComparison.Ordinal);
        Assert.Contains(">photo</td>", list.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 作者打不开术语页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/terms/category", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Contains("没有权限打开这一页", response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("添加分类", response.Body, StringComparison.Ordinal);

        // 动作端点也不让：回列表并写出错闪存
        var (token, cookie) = await TokenAsync(site, "/admin", site.Author);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["taxonomy"] = "category",
            ["action"] = "save",
            ["name"] = "偷加的分类",
            ["returnUrl"] = "/admin/terms/category",
            ["__RequestVerificationToken"] = token,
        };
        var posted = await site.FormAsync("/admin/_actions/terms", fields, site.Author, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        Assert.Contains(posted.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal));

        var list = await site.GetAsync("/admin/terms/category", site.Admin, Ct);
        Assert.DoesNotContain("偷加的分类", list.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 不存在的分类法是404()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/terms/nope", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, response.StatusCode);
    }

    private static Dictionary<string, string> Headers(string cookie) =>
        new(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

    private static async Task<(string Token, string Cookie)> TokenAsync(AdminSite site, string path, System.Security.Claims.ClaimsPrincipal? user = null)
    {
        var page = await site.GetAsync(path, user ?? site.Admin, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
