using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>分类目录 / 标签页（照 WordPress edit-tags.php / term.php），三条场景：左栏表单与默认分类 → 不存在的分类法 404 → 作者打不开 → 新建 → 保存校验 → 删除 → 默认分类删不掉与批量删除；
/// 编辑页的分类目录框 → 分层列表、排序、搜索与编辑态 → 撰写设置里换默认文章分类与形式；编辑页的快速添加分类。</summary>
public sealed partial class TermsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 分类页的表单能力与动作端点()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：管理员打开分类页看到表单与默认分类 ——
        var response = await site.GetAsync("/admin/terms/category?type=post", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;

        // 页头与菜单同 WordPress 中文版叫「分类目录」，短语里说「分类」
        Assert.Contains("<h1 class=\"np-h1\">分类目录</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>分类目录 · ", html, StringComparison.Ordinal);
        Assert.Contains(">搜索分类</button>", html, StringComparison.Ordinal);

        // 左栏表单：提交到动作端点、带防伪、名称必填并取得焦点、别名与父级分类的说明照 WordPress、描述
        Assert.Contains("action=\"/admin/_actions/terms\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"taxonomy\" value=\"category\"", html, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"pg-terms__title\">添加分类</h2>", html, StringComparison.Ordinal);
        Assert.Matches("<input[^>]*id=\"np-term-name\"[^>]*autofocus", html);
        Assert.Contains("「别名」是名称的 URL 友好版本。它通常都是小写的，并且只包含字母、数字和连字符。</span>", html, StringComparison.Ordinal);
        Assert.Contains(">父级分类</label>", html, StringComparison.Ordinal);
        Assert.Contains("分类和标签不同，它可以有层级关系。", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-term-description\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"save\"", html, StringComparison.Ordinal);

        // 站点装好就有默认分类「未分类」：没有勾选框、没有「删除」，表格下面一句说明（同 WordPress）
        Assert.DoesNotContain("未找到分类。", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-term-q\"", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"pg-terms__col-slug\">uncategorized</td>", html, StringComparison.Ordinal);
        Assert.Contains("<tr><td class=\"np-col-check\"></td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"delete:", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"查看「未分类」归档\"", html, StringComparison.Ordinal);
        Assert.Contains("删除分类不会删除分类中的文章。然而，仅隶属于已删除分类的文章将会分入默认分类 <strong>未分类</strong> 中。默认分类不能被删除。", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"np-pager__total\">1 项</span>", html, StringComparison.Ordinal);
        // 父级下拉照 wp_dropdown_categories：「无」+ 各分类
        Assert.Contains("<option value=\"\">无</option>", html, StringComparison.Ordinal);
        // NetPress 原来的两个筛选（只看顶层、隐藏空分类）WordPress 没有，去掉了
        Assert.DoesNotContain("name=\"topLevel\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"hideEmpty\"", html, StringComparison.Ordinal);
        // 「显示选项」：描述 / 别名 / 总数三列与每页条数
        Assert.Contains("name=\"list\" value=\"terms.category\"", html, StringComparison.Ordinal);

        // 扁平分类法没有「父级」也没有默认术语；一条都没有：同 WordPress 只有表头与「未找到标签。」，不出搜索框与下面的 tablenav；
        // 上面的 tablenav 照样占位（WordPress 的批量操作带 hidden、「0 项」不显示），表格的位置和有术语时一样
        var tags = await site.GetAsync("/admin/terms/tag", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, tags.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">标签</h1>", tags.Body, StringComparison.Ordinal);
        Assert.Contains("添加标签", tags.Body, StringComparison.Ordinal);
        Assert.Contains("未找到标签。", tags.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-term-q\"", tags.Body, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(tags.Body, "class=\"np-toolbar[\" ]"));
        Assert.DoesNotContain("id=\"np-bulk-action\"", tags.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-pager-top\"", tags.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-term-parent\"", tags.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-terms__notes", tags.Body, StringComparison.Ordinal);

        // —— 步骤：不存在的分类法是 404 ——
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/terms/nope", site.Admin, Ct)).StatusCode);

        // —— 步骤：作者打不开术语页 ——
        var author = await site.GetAsync("/admin/terms/category", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, author.StatusCode);
        Assert.Contains("没有权限打开这一页", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("添加分类", author.Body, StringComparison.Ordinal);

        // 动作端点也不让：回列表并写出错闪存
        var (authorToken, authorCookie) = await TokenAsync(site, "/admin", site.Author);
        var stolen = await site.FormAsync(
            "/admin/_actions/terms",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["taxonomy"] = "category",
                ["action"] = "save",
                ["name"] = "偷加的分类",
                ["returnUrl"] = "/admin/terms/category",
                ["__RequestVerificationToken"] = authorToken,
            },
            site.Author,
            Headers(authorCookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, stolen.StatusCode);
        Assert.Contains(stolen.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal));
        Assert.DoesNotContain("偷加的分类", (await site.GetAsync("/admin/terms/category", site.Admin, Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：新建术语后出现在列表里 ——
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

        // —— 步骤：保存没通过时回到页面并列出原因 ——
        var invalid = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["taxonomy"] = "category",
            ["action"] = "save",
            ["name"] = "",
            ["returnUrl"] = "/admin/terms/category",
            ["__RequestVerificationToken"] = token,
        };

        // 名称空：端点自己拦下
        var empty = await site.FormAsync("/admin/_actions/terms", invalid, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, empty.StatusCode);
        var emptyUrl = empty.Headers.Location.ToString();
        Assert.Contains("error=", emptyUrl, StringComparison.Ordinal);
        var emptyPage = await site.GetAsync(emptyUrl, site.Admin, Ct);
        Assert.Contains("np-errsum", emptyPage.Body, StringComparison.Ordinal);
        Assert.Contains("名称不能为空。", emptyPage.Body, StringComparison.Ordinal);

        // 别名不合法：存储层抛异常，原因照样带回页面
        invalid["name"] = "装备";
        invalid["slug"] = "a/b";
        var bad = await site.FormAsync("/admin/_actions/terms", invalid, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, bad.StatusCode);
        var badPage = await site.GetAsync(bad.Headers.Location.ToString(), site.Admin, Ct);
        Assert.Contains("np-errsum", badPage.Body, StringComparison.Ordinal);
        Assert.Contains("不合法", badPage.Body, StringComparison.Ordinal);

        // 父术语不存在：被否决，原因来自 TermSaveResult
        invalid["slug"] = "gear";
        invalid["parentId"] = "9999";
        var vetoed = await site.FormAsync("/admin/_actions/terms", invalid, site.Admin, Headers(cookie), Ct);
        var vetoedPage = await site.GetAsync(vetoed.Headers.Location.ToString(), site.Admin, Ct);
        Assert.Contains("np-errsum", vetoedPage.Body, StringComparison.Ordinal);
        Assert.Contains("父术语 9999 不存在", vetoedPage.Body, StringComparison.Ordinal);

        // —— 步骤：删除术语后列表里不再有 ——
        long photo;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            photo = (await terms.SaveAsync(new TermDraft("category") { Name = "摄影", Slug = "photo" }, Ct)).Term!.Id;
        }

        var deleted = await site.FormAsync(
            "/admin/_actions/terms",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["taxonomy"] = "category",
                ["action"] = "delete:" + photo.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["returnUrl"] = $"/admin/terms/category?edit={photo}",
                ["__RequestVerificationToken"] = token,
            },
            site.Admin,
            Headers(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, deleted.StatusCode);
        // 回列表时退出编辑态
        Assert.Equal("/admin/terms/category", deleted.Headers.Location.ToString());

        Assert.Contains(deleted.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));

        var afterDelete = await site.GetAsync("/admin/terms/category", site.Admin, Ct);
        Assert.DoesNotContain(">photo</td>", afterDelete.Body, StringComparison.Ordinal);
        Assert.Contains(">uncategorized</td>", afterDelete.Body, StringComparison.Ordinal);

        // —— 步骤：默认分类删不掉，批量删除里跳过它 ——
        long fallback;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            fallback = (await terms.DefaultAsync("category", Ct))!.Id;
            photo = (await terms.SaveAsync(new TermDraft("category") { Name = "摄影", Slug = "photo" }, Ct)).Term!.Id;
        }

        var single = await site.FormAsync(
            "/admin/_actions/terms",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["taxonomy"] = "category",
                ["action"] = "delete:" + fallback.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["returnUrl"] = "/admin/terms/category",
                ["__RequestVerificationToken"] = token,
            },
            site.Admin,
            Headers(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, single.StatusCode);
        Assert.Contains(single.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal) && c.Contains("error", StringComparison.Ordinal));

        var bulk = await BulkDeleteAsync(site, token, cookie, "category", "/admin/terms/category", fallback, photo);
        Assert.Equal(StatusCodes.Status302Found, bulk.StatusCode);
        Assert.Contains(bulk.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));

        var afterBulk = await site.GetAsync("/admin/terms/category", site.Admin, Ct);
        Assert.Contains(">uncategorized</td>", afterBulk.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">photo</td>", afterBulk.Body, StringComparison.Ordinal);

        // 编辑态（term.php）：默认分类没有「删除」
        var editing = await site.GetAsync($"/admin/terms/category?edit={fallback}", site.Admin, Ct);
        Assert.Contains("<h1 class=\"np-h1\">编辑分类</h1>", editing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"delete:", editing.Body, StringComparison.Ordinal);

        // —— 步骤：批量删除勾选的标签 ——
        long camp, hike;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            camp = (await terms.SaveAsync(new TermDraft("tag") { Name = "露营", Slug = "camp" }, Ct)).Term!.Id;
            hike = (await terms.SaveAsync(new TermDraft("tag") { Name = "徒步", Slug = "hike" }, Ct)).Term!.Id;
            await terms.SaveAsync(new TermDraft("tag") { Name = "摄影", Slug = "photo" }, Ct);
        }

        var (tagToken, tagCookie) = await TokenAsync(site, "/admin/terms/tag");
        var tagsDeleted = await BulkDeleteAsync(site, tagToken, tagCookie, "tag", "/admin/terms/tag", camp, hike);
        Assert.Equal(StatusCodes.Status302Found, tagsDeleted.StatusCode);
        Assert.Equal("/admin/terms/tag", tagsDeleted.Headers.Location.ToString());
        Assert.Contains(tagsDeleted.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));

        var tagList = await site.GetAsync("/admin/terms/tag", site.Admin, Ct);
        Assert.DoesNotContain(">camp</td>", tagList.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">hike</td>", tagList.Body, StringComparison.Ordinal);
        Assert.Contains(">photo</td>", tagList.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 层级列表编辑页分类框与默认分类()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct, AdminSite.ThemesPath, "aurora");
        long gear;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            gear = (await terms.SaveAsync(new TermDraft("category") { Name = "装备", Slug = "gear" }, Ct)).Term!.Id;
            await terms.SaveAsync(new TermDraft("category") { Name = "帐篷", Slug = "tent", ParentId = gear }, Ct);
            await terms.SaveAsync(new TermDraft("category") { Name = "随笔", Slug = "notes" }, Ct);
        }

        // —— 步骤：编辑页分类目录框照 WordPress ——
        var fresh = await site.GetAsync("/admin/content/post/new", site.Admin, Ct);
        var box = fresh.Body;
        Assert.Contains("<h2 class=\"np-postbox__title\">分类目录</h2>", box, StringComparison.Ordinal);
        // 两个标签页，「最多使用」没脚本不出
        Assert.Contains("data-np-tax-tab>所有分类</a>", box, StringComparison.Ordinal);
        Assert.Contains("<li class=\"np-hide-if-no-js\" role=\"presentation\"><a href=\"#category-pop\"", box, StringComparison.Ordinal);
        // 子分类嵌在父分类下（ul.children）
        Assert.Matches("(?s)<li data-np-term=\"" + gear + "\"><label class=\"np-check\"><input type=\"checkbox\" name=\"terms.category\" value=\"" + gear + "\"[^>]*> 装备</label><ul class=\"pg-tax__children\"><li data-np-term=\"[0-9]+\"><label class=\"np-check\"><input[^>]*> 帐篷</label></li></ul></li>", box);
        // 「+ 添加分类」：有脚本就地展开（名称框、「— 父级分类 —」、「添加分类」），没脚本是去分类目录页的链接
        Assert.Contains("class=\"pg-tax__add np-hide-if-js\" href=\"/admin/terms/category?type=post\"", box, StringComparison.Ordinal);
        Assert.Matches(@"data-np-tax-toggle>(\+|&#x2B;) 添加分类</a>", box);
        Assert.Matches("<option value(=\"\")?>— 父级分类 —</option>", box);
        Assert.Contains("<option class=\"level-1\" value=\"", box, StringComparison.Ordinal);
        Assert.Contains("data-np-tax-add>添加分类</button>", box, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"newcategory\"", box, StringComparison.Ordinal);

        // 存一篇只勾了「随笔」的：再打开时勾选的排最上面（wp_terms_checklist 的 checked_ontop）
        long notesPost;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var notes = (await terms.FindAsync("category", "notes", Ct))!;
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            notesPost = (await contents.SaveAsync(new ContentDraft("post") { Title = "随手记", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [notes.Id] } }, Ct)).Content!.Id;
        }

        var edit = await site.GetAsync($"/admin/content/post/{notesPost}", site.Admin, Ct);
        var checklist = Regex.Match(edit.Body, "(?s)<ul class=\"pg-tax__checklist\" data-np-tax-list>(.*?)</ul>\\s*</div>").Groups[1].Value;
        var names = Regex.Matches(checklist, "> ([^<]+)</label>").Select(static m => m.Groups[1].Value).ToList();
        Assert.Equal(["随笔", "未分类", "装备", "帐篷"], names);
        // 「最多使用」：挂着已发布内容的
        Assert.Matches("(?s)data-np-tax-popular>\\s*<li class=\"is-popular\"><label class=\"np-check\"><input type=\"checkbox\" value=\"[0-9]+\" checked", edit.Body);

        // —— 步骤：列表按层级缩进并把数量链到内容列表 ——
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var tentPost = await contents.SaveAsync(
                new ContentDraft("post")
                {
                    Title = "一顶双人帐",
                    Status = ContentStatus.Published,
                    Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [gear] },
                },
                Ct);
            Assert.False(tentPost.Vetoed, string.Join("；", tentPost.Messages));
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

        // 有术语时：搜索框、四列都能排序（缺省按名称正序，点名称变倒序，其余从正序开始）、批量删除
        Assert.Contains("id=\"np-term-q\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-sort=\"ascending\"><a class=\"np-th-sort is-asc\" href=\"/admin/terms/category?order=-name&amp;type=post\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/terms/category?order=description&amp;type=post\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/terms/category?order=slug&amp;type=post\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/terms/category?order=count&amp;type=post\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\"", html, StringComparison.Ordinal);

        // 数量列链到内容列表并按这个术语筛选（0 条也是链接，同 WordPress）
        Assert.Contains("href=\"/admin/content/post?term.category=gear\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/content/post?term.category=notes\"", html, StringComparison.Ordinal);

        // 行操作：编辑、删除（提交到隐藏表单，删除前照 WordPress 确认）
        Assert.Contains($"?edit={gear}", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{gear}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-confirm=\"您即将从您的站点永久删除这些项目。", html, StringComparison.Ordinal);

        // 点了表头：平铺、不再缩进；按别名倒序 tent → notes → gear → uncategorized 之外的顺序由别名决定
        var bySlug = await site.GetAsync("/admin/terms/category?order=-slug", site.Admin, Ct);
        Assert.DoesNotContain("pg-terms__indent", bySlug.Body, StringComparison.Ordinal);
        var slugs = Regex.Matches(bySlug.Body, "<td class=\"pg-terms__col-slug\">([^<]+)</td>").Select(static m => m.Groups[1].Value).ToList();
        Assert.Equal(["uncategorized", "tent", "notes", "gear"], slugs);
        Assert.Contains("aria-sort=\"descending\"", bySlug.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/terms/category?order=slug\"", bySlug.Body, StringComparison.Ordinal);

        // 搜索
        var search = await site.GetAsync("/admin/terms/category?q=" + Uri.EscapeDataString("帐"), site.Admin, Ct);
        Assert.Contains(">帐篷</a>", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">随笔</a>", search.Body, StringComparison.Ordinal);

        // 编辑态（照 term.php）：整页表单回填并带版本号，「更新」与删除
        var editing = await site.GetAsync($"/admin/terms/category?edit={gear}", site.Admin, Ct);
        Assert.Contains("<h1 class=\"np-h1\">编辑分类</h1>", editing.Body, StringComparison.Ordinal);
        Assert.Contains(">更新<", editing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("添加分类", editing.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"id\" value=\"{gear}\"", editing.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"装备\"", editing.Body, StringComparison.Ordinal);
        // 自己不在父分类候选里
        Assert.DoesNotContain($"<option value=\"{gear}\"", editing.Body, StringComparison.Ordinal);

        // —— 步骤：撰写设置里换默认文章分类与形式，新文章用新值，旧文章保留自己的形式 ——
        long news;
        await using (var scope = site.Site.CreateScope())
        {
            news = (await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(new TermDraft("category") { Name = "新闻", Slug = "news" }, Ct)).Term!.Id;
        }

        var writing = await site.GetAsync("/admin/settings/writing", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, writing.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">撰写设置</h1>", writing.Body, StringComparison.Ordinal);
        Assert.Contains(">默认文章分类</label>", writing.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"default.category\"", writing.Body, StringComparison.Ordinal);
        Assert.Contains("for=\"default_post_format\">默认文章形式</label>", writing.Body, StringComparison.Ordinal);
        var formatSelect = Regex.Match(writing.Body, "(?s)<select[^>]*id=\"default_post_format\"[^>]*>(.*?)</select>").Groups[1].Value;
        Assert.NotEmpty(formatSelect);
        Assert.Equal(
            ["0", "aside", "chat", "gallery", "link", "image", "quote", "status", "video", "audio"],
            Regex.Matches(formatSelect, "<option value=\"([^\"]+)\"").Select(static m => m.Groups[1].Value));
        Assert.Equal(
            ["标准", "日志", "聊天", "相册", "链接", "图片", "引语", "状态", "视频", "音频"],
            Regex.Matches(formatSelect, "<option[^>]*>([^<]+)</option>").Select(static m => m.Groups[1].Value));
        Assert.Matches("<option value=\"0\" selected[^>]*>标准</option>", formatSelect);
        Assert.Matches("<input[^>]*id=\"post-format-0\"[^>]*checked", box);
        using (var initialBlock = System.Text.Json.JsonDocument.Parse(Regex.Match(
            (await site.GetAsync("/admin/content/post/new?editor=block", site.Admin, Ct)).Body,
            "(?s)<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>").Groups[1].Value))
        {
            Assert.Equal("standard", initialBlock.RootElement.GetProperty("type").GetProperty("defaultPostFormat").GetString());
        }
        Assert.Matches("<option value=\"[0-9]+\" selected[^>]*>未分类</option>", writing.Body);
        Assert.Contains(">保存更改<", writing.Body, StringComparison.Ordinal);

        var token = TokenPattern().Match(writing.Body).Groups[1].Value;
        var handler = Regex.Match(writing.Body, "name=\"_handler\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.Equal("writing", handler);
        var cookie = writing.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["_handler"] = handler,
            ["default.category"] = news.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["default_post_format"] = "quote",
            ["__RequestVerificationToken"] = token,
        };
        var saved = await site.FormAsync("/admin/settings/writing", settings, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);

        await using (var scope = site.Site.CreateScope())
        {
            Assert.Equal(news, (await scope.ServiceProvider.GetRequiredService<ITermStore>().DefaultAsync("category", Ct))!.Id);
        }

        var savedWriting = await site.GetAsync("/admin/settings/writing", site.Admin, Ct);
        Assert.Matches("<option value=\"quote\" selected[^>]*>引语</option>", savedWriting.Body);
        var newClassic = await site.GetAsync("/admin/content/post/new?editor=classic", site.Admin, Ct);
        Assert.Matches("<input[^>]*id=\"post-format-quote\"[^>]*checked", newClassic.Body);
        using (var newBlock = System.Text.Json.JsonDocument.Parse(Regex.Match(
            (await site.GetAsync("/admin/content/post/new?editor=block", site.Admin, Ct)).Body,
            "(?s)<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>").Groups[1].Value))
        {
            Assert.Equal("quote", newBlock.RootElement.GetProperty("type").GetProperty("defaultPostFormat").GetString());
        }
        var oldClassic = await site.GetAsync($"/admin/content/post/{notesPost}?editor=classic", site.Admin, Ct);
        Assert.Matches("<input[^>]*id=\"post-format-0\"[^>]*checked", oldClassic.Body);
        using (var oldBlock = System.Text.Json.JsonDocument.Parse(Regex.Match(
            (await site.GetAsync($"/admin/content/post/{notesPost}?editor=block", site.Admin, Ct)).Body,
            "(?s)<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>").Groups[1].Value))
        {
            Assert.Equal(System.Text.Json.JsonValueKind.Null, oldBlock.RootElement.GetProperty("type").GetProperty("defaultPostFormat").ValueKind);
        }

        // 非法形式（含内部 standard 与分类法别名）与不存在的分类，均不能部分写入另一项设置。
        settings["default.category"] = gear.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var invalidFormat in new[] { "no-such-format", "standard", "post-format-aside", "" })
        {
            settings["default_post_format"] = invalidFormat;
            var invalidSettings = await site.FormAsync("/admin/settings/writing", settings, site.Admin, Headers(cookie), Ct);
            Assert.Equal(StatusCodes.Status200OK, invalidSettings.StatusCode);
            Assert.Contains("np-errsum", invalidSettings.Body, StringComparison.Ordinal);
            await AssertDefaultsAsync(news, "quote");
        }
        settings["default_post_format"] = "aside";
        settings["default.category"] = "999999";
        var invalidCategory = await site.FormAsync("/admin/settings/writing", settings, site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status200OK, invalidCategory.StatusCode);
        Assert.Contains("np-errsum", invalidCategory.Body, StringComparison.Ordinal);
        await AssertDefaultsAsync(news, "quote");

        // 第一项分类写入后第二项才失效：服务事务必须撤销第一项，重新请求也仍是旧值。
        await using (var scope = site.Site.CreateScope())
        {
            var writingSettings = scope.ServiceProvider.GetRequiredService<NetPress.Admin.Services.WritingSettingsService>();
            var failedTaxonomy = await writingSettings.SaveAsync(
                new Dictionary<string, long>(StringComparer.Ordinal) { ["category"] = gear, ["no-such-taxonomy"] = news },
                "audio", Ct);
            Assert.Equal("no-such-taxonomy", failedTaxonomy);
        }
        await AssertDefaultsAsync(news, "quote");

        // 旧表单只提交分类时不重置默认形式。
        settings.Remove("default_post_format");
        settings["default.category"] = gear.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(StatusCodes.Status302Found, (await site.FormAsync("/admin/settings/writing", settings, site.Admin, Headers(cookie), Ct)).StatusCode);
        await AssertDefaultsAsync(gear, "quote");

        // 只有能改站点设置的人能进；禁用页不注册 writing 表单，直接提交按站点策略返回 400。
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync("/admin/settings/writing", site.Editor, Ct)).StatusCode);
        var (editorToken, editorCookie) = await TokenAsync(site, "/admin", site.Editor);
        settings["__RequestVerificationToken"] = editorToken;
        settings["default.category"] = news.ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings["default_post_format"] = "audio";
        var forbiddenSave = await site.FormAsync("/admin/settings/writing", settings, site.Editor, Headers(editorCookie), Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, forbiddenSave.StatusCode);
        await AssertDefaultsAsync(gear, "quote");

        // 标准以 WordPress 表单值 0 保存，重新打开与新文章都回到标准形式。
        settings["__RequestVerificationToken"] = token;
        settings["default_post_format"] = "0";
        Assert.Equal(StatusCodes.Status302Found, (await site.FormAsync("/admin/settings/writing", settings, site.Admin, Headers(cookie), Ct)).StatusCode);
        await AssertDefaultsAsync(news, "0");
        Assert.Matches("<input[^>]*id=\"post-format-0\"[^>]*checked", (await site.GetAsync("/admin/content/post/new?editor=classic", site.Admin, Ct)).Body);

        async Task AssertDefaultsAsync(long category, string format)
        {
            await using var scope = site.Site.CreateScope();
            Assert.Equal(category, (await scope.ServiceProvider.GetRequiredService<ITermStore>().DefaultAsync("category", Ct))!.Id);
            var page = await site.GetAsync("/admin/settings/writing", site.Admin, Ct);
            Assert.Matches("<option value=\"" + format + "\" selected[^>]*>", page.Body);
        }
    }

    [Fact]
    public async Task 编辑页快速添加分类()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (token, cookie) = await TokenAsync(site, "/admin/content/post/new");

        // 顶层：建好返回只有它自己的一棵子树，新建的勾上；父级下拉刷新（每深一层三个不换行空格）
        var top = await QuickAddAsync(site, site.Admin, token, cookie, "category", "装备", null);
        Assert.Equal(StatusCodes.Status200OK, top.StatusCode);
        using var topJson = System.Text.Json.JsonDocument.Parse(top.Body);
        var gear = topJson.RootElement.GetProperty("added")[0].GetInt64();
        var tree = Assert.Single(topJson.RootElement.GetProperty("trees").EnumerateArray());
        Assert.Equal(gear, tree.GetProperty("rootId").GetInt64());
        Assert.Equal("装备", tree.GetProperty("terms")[0].GetProperty("name").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, tree.GetProperty("terms")[0].GetProperty("parentId").ValueKind);
        Assert.Equal(["未分类", "装备"], topJson.RootElement.GetProperty("parents").EnumerateArray().Select(static p => p.GetProperty("label").GetString()).Order(StringComparer.Ordinal));
        Assert.False(topJson.RootElement.TryGetProperty("error", out var noError) && noError.ValueKind == System.Text.Json.JsonValueKind.String);

        // 有父级：返回最上层祖先的整棵子树（WordPress 把它换掉并放到最上面）
        var child = await QuickAddAsync(site, site.Admin, token, cookie, "category", "帐篷", gear);
        using var childJson = System.Text.Json.JsonDocument.Parse(child.Body);
        var tent = childJson.RootElement.GetProperty("added")[0].GetInt64();
        var subtree = Assert.Single(childJson.RootElement.GetProperty("trees").EnumerateArray());
        Assert.Equal(gear, subtree.GetProperty("rootId").GetInt64());
        Assert.Equal([gear, tent], subtree.GetProperty("terms").EnumerateArray().Select(static t => t.GetProperty("id").GetInt64()));
        Assert.Equal(gear, subtree.GetProperty("terms")[1].GetProperty("parentId").GetInt64());
        Assert.Contains(childJson.RootElement.GetProperty("parents").EnumerateArray(), static p => p.GetProperty("label").GetString() == "   帐篷" && p.GetProperty("depth").GetInt32() == 1);

        // 同一父级下同名：不建，给原因（WordPress「父项目中已存在同名项目。」）
        var duplicate = await QuickAddAsync(site, site.Admin, token, cookie, "category", "装备", null);
        using var duplicateJson = System.Text.Json.JsonDocument.Parse(duplicate.Body);
        Assert.Equal(0, duplicateJson.RootElement.GetProperty("added").GetArrayLength());
        Assert.Equal("父项目中已存在同名项目。", duplicateJson.RootElement.GetProperty("error").GetString());

        // 逗号分隔一次加几个
        var many = await QuickAddAsync(site, site.Admin, token, cookie, "category", "炉具, 睡袋", null);
        using var manyJson = System.Text.Json.JsonDocument.Parse(many.Body);
        Assert.Equal(2, manyJson.RootElement.GetProperty("added").GetArrayLength());

        // 作者没有管理分类的能力（WordPress 的 edit_terms）：403；令牌不对：400；扁平分类法：404
        var (authorToken, authorCookie) = await TokenAsync(site, "/admin/content/post/new", site.Author);
        Assert.Equal(StatusCodes.Status403Forbidden, (await QuickAddAsync(site, site.Author, authorToken, authorCookie, "category", "偷加的", null)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await QuickAddAsync(site, site.Admin, "bad-token", cookie, "category", "坏令牌", null)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await QuickAddAsync(site, site.Admin, token, cookie, "tag", "标签", null)).StatusCode);

        await using var scope = site.Site.CreateScope();
        var all = await scope.ServiceProvider.GetRequiredService<ITermStore>().QueryAsync(TermQuery.For("category"), Ct);
        Assert.Equal(new[] { "炉具", "睡袋", "装备", "帐篷", "未分类" }.Order(StringComparer.Ordinal), all.Items.Select(static t => t.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>批量删除几个术语（同名多值 <c>ids</c> 自己拼正文）。</summary>
    private static Task<NetPress.Testing.TestResponse> BulkDeleteAsync(AdminSite site, string token, string cookie, string taxonomy, string returnUrl, params long[] ids)
    {
        string[] parts =
        [
            "taxonomy=" + taxonomy,
            "action=delete",
            .. ids.Select(static id => "ids=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            "returnUrl=" + Uri.EscapeDataString(returnUrl),
            "__RequestVerificationToken=" + Uri.EscapeDataString(token),
        ];
        var body = string.Join('&', parts);
        return site.Site.SendAsync(new NetPress.Testing.TestRequest("/admin/_actions/terms")
        {
            Method = "POST",
            User = site.Admin,
            Body = body,
            ContentType = "application/x-www-form-urlencoded",
            Headers = Headers(cookie),
        }, Ct);
    }

    /// <summary>编辑页「分类目录」框的快速添加：同脚本一样带上页面的防伪令牌 POST，返回 JSON。</summary>
    private static Task<NetPress.Testing.TestResponse> QuickAddAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user, string token, string cookie, string taxonomy, string name, long? parentId) =>
        site.FormAsync(
            "/admin/_actions/terms/quick-add",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["taxonomy"] = taxonomy,
                ["name"] = name,
                ["parentId"] = parentId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                ["__RequestVerificationToken"] = token,
            },
            user,
            Headers(cookie),
            Ct);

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
