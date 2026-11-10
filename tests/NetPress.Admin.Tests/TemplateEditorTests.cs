using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Themes;

namespace NetPress.Admin.Tests;

/// <summary>覆盖模板文件清单、权限与语法诊断，以及模板覆盖保存、还原和独立预览。</summary>
public sealed partial class TemplateEditorTests
{
    private const string Path = "/admin/themes/aurora/templates";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>模板覆盖编辑器使用的独立 Liquid 主题夹具目录。</summary>
    private static string ThemesPath => AdminSite.ThemesPath;

    [Fact]
    public async Task 从站点设计打开当前主题的模板目录()
    {
        await using var site = await CreateAsync();
        const string workspace = "/admin/site-editor/templates";
        const string filters = "?view=table&q=single";

        var design = await site.GetAsync("/admin/site-editor", site.Admin, Ct);
        Assert.Contains($"href=\"{workspace}\"", design.Body, StringComparison.Ordinal);

        var directory = await site.GetAsync(workspace + filters, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, directory.StatusCode);
        Assert.Contains("data-site-directory", directory.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-ctx", directory.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-template-results=\"table\"", directory.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-template-item=\"templates/single.liquid\"", directory.Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            const string markup = "{% layout 'base' %}<p>页面内容</p>";
            Assert.NotNull((await store.SaveAsync("aurora", "templates/single-page.liquid", markup, Ct)).Override);
            Assert.NotNull((await store.SaveAsync("aurora", "templates/page.liquid", markup, Ct)).Override);
        }
        var pages = await site.GetAsync(workspace + "?view=table&q=page", site.Admin, Ct);
        Assert.Contains("data-np-template-item=\"templates/single-page.liquid\">页面</a>", pages.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-template-item=\"templates/page.liquid\">页面后备模板</a>", pages.Body, StringComparison.Ordinal);

        var settings = await site.GetAsync("/admin/themes/aurora/design/templates" + filters, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, settings.StatusCode);
        Assert.DoesNotContain("data-site-directory", settings.Body, StringComparison.Ordinal);

        foreach (var path in new[] { workspace, workspace + "/new", workspace + "/edit?path=templates/single.liquid" })
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(path, site.Subscriber, Ct)).StatusCode);
    }

    [Fact]
    public async Task 左栏清单能力与语法错误()
    {
        await using var site = await CreateAsync();

        // —— 步骤：左栏列出已有覆盖与主题文件清单 ——
        var empty = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("还没有覆盖。", empty.Body, StringComparison.Ordinal);
        Assert.Contains("选一个模板", empty.Body, StringComparison.Ordinal);
        Assert.Contains("写不了程序代码", empty.Body, StringComparison.Ordinal);
        // 候选来自主题目录（aurora 的 templates/ parts/ layouts/）与核心兜底（aurora 没有 search.liquid）
        // 右侧「主题文件」树：每个文件是 ?path= 链接，按层分组（有核心兜底时出「核心」一组）
        Assert.Contains("?path=templates%2Fsingle.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("?path=parts%2Fheader.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("?path=layouts%2Fbase.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("?path=templates%2Fsearch.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("<h3 class=\"pg-templates__layer\" id=\"pg-templates-layer-1\">核心</h3>", empty.Body, StringComparison.Ordinal);
        // 树是 ARIA 树（脚本做键盘导航）：每层一棵 ul[role=tree]，目录是展开的 treeitem，文件是 a[role=treeitem]
        Assert.Contains("<ul role=\"tree\" aria-labelledby=\"pg-templates-layer-1\" data-np-tree>", empty.Body, StringComparison.Ordinal);
        Assert.Contains("<li role=\"treeitem\" aria-expanded=\"true\" tabindex=\"-1\">", empty.Body, StringComparison.Ordinal);
        Assert.Contains("role=\"treeitem\" tabindex=\"-1\" href=", empty.Body, StringComparison.Ordinal);
        // 第一次来时的警告（脚本决定显不显示）：服务端渲染成 hidden
        Assert.Contains("data-np-file-warning=\"template-editor-warning\" hidden", empty.Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var files = await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ListAsync("aurora", Ct);
            Assert.Equal(ThemeFileLayer.Theme, files.First(f => f.Path == "templates/single.liquid").Layer);
            Assert.Equal(ThemeFileLayer.Core, files.First(f => f.Path == "templates/search.liquid").Layer);
            Assert.DoesNotContain(files, static f => f.Overridden);
            var source = await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ReadAsync("aurora", "parts/header.liquid", Ct);
            Assert.Contains("site-header", source, StringComparison.Ordinal);
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ReadAsync("aurora", "../secrets.txt", Ct));
        }

        // 选中一个还没覆盖的模板：编辑区预填主题文件的原内容
        var opened = await site.GetAsync(Path + "?path=parts/header.liquid", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, opened.StatusCode);
        Assert.Contains("name=\"content\"", opened.Body, StringComparison.Ordinal);
        Assert.Contains("site-header", opened.Body, StringComparison.Ordinal);
        Assert.Contains("主题文件", opened.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("还原到主题文件", opened.Body, StringComparison.Ordinal);
        // 有脚本时「更新文件」走 Ajax：表单上带保存地址与主题 ID，代码框下面有放提示的容器
        Assert.Contains("data-np-save-url=\"/admin/_actions/template-save\"", opened.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"theme\" value=\"aurora\"", opened.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-file-notices", opened.Body, StringComparison.Ordinal);

        // 路径不在允许的范围里：只报错，不去读文件
        var bad = await site.GetAsync(Path + "?path=../secrets.txt", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("路径只能是", bad.Body, StringComparison.Ordinal);

        // —— 步骤：主题不存在时 404，没有能力时 403 ——
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/themes/nope/templates", site.Admin, Ct)).StatusCode);

        var forbidden = await site.GetAsync(Path, site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Contains("没有权限", forbidden.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(Path, null, Ct)).StatusCode);

        // —— 步骤：语法错误回页面带行号且内容还在 ——
        const string path = "templates/single.liquid";
        const string content = "{% layout 'base' %}\n<p>第二行</p>\n{% if %}\n";
        var rejected = await PostAsync(site, Path + "?path=" + path, "template", ("path", path), ("content", content));
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("处错误，没有保存。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("模板无法解析", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("第 3 行", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("第二行", rejected.Body, StringComparison.Ordinal);

        await using var check = site.Site.CreateScope();
        Assert.Null(await check.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync("aurora", path, Ct));
    }

    [Fact]
    public async Task 新建覆盖脚本保存与还原()
    {
        await using var site = await CreateAsync();
        const string path = "templates/index.liquid";

        // —— 步骤：新建覆盖保存后前台立即用它 ——
        Assert.DoesNotContain("首页覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        const string content = "{% layout 'base' %}<p class=\"home-override\">首页覆盖</p>";
        var saved = await PostAsync(site, Path + "?path=" + path, "template", ("path", path), ("content", content));
        Redirected(saved);
        Assert.StartsWith(Path + "?path=", PathOf(saved.Headers.Location), StringComparison.Ordinal);
        Assert.EndsWith("index.liquid", PathOf(saved.Headers.Location), StringComparison.Ordinal);
        Assert.Equal("已保存。", Flash(saved).Text);

        await using (var scope = site.Site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync("aurora", path, Ct);
            Assert.Equal(content, stored!.Content);
            Assert.True((await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ListAsync("aurora", Ct)).First(f => f.Path == path).Overridden);
        }

        // 改动立即生效在前台
        Assert.Contains("首页覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // 左栏列出它，选中的那条高亮，编辑区是覆盖的内容
        var page = await site.GetAsync(Path + "?path=" + path, site.Admin, Ct);
        Assert.Contains("aria-current=\"true\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("覆盖中", page.Body, StringComparison.Ordinal);
        Assert.Contains("home-override", page.Body, StringComparison.Ordinal);
        Assert.Contains("还原到主题文件", page.Body, StringComparison.Ordinal);
        Assert.Contains("（已覆盖）", page.Body, StringComparison.Ordinal);

        // —— 步骤：脚本保存回 JSON 并带行号 ——
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        List<KeyValuePair<string, string>> Fields(string body) =>
        [
            new("__RequestVerificationToken", token),
            new("theme", "aurora"),
            new("path", path),
            new("content", body),
        ];

        // 存上：回「文件修改成功。」与版本，前台立即用它
        var ajax = await site.FormAsync(Endpoints.TemplateActionEndpoints.SavePath, Fields("{% layout 'base' %}<p>Ajax 覆盖</p>"), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, ajax.StatusCode);
        using (var json = JsonDocument.Parse(ajax.Body))
        {
            Assert.True(json.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("文件修改成功。", json.RootElement.GetProperty("message").GetString());
            Assert.True(json.RootElement.TryGetProperty("version", out _));
        }

        Assert.Contains("Ajax 覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // 语法错误：没存，错误带行号
        var rejected = await site.FormAsync(Endpoints.TemplateActionEndpoints.SavePath, Fields("{% layout 'base' %}\n<p>x</p>\n{% if %}\n"), site.Admin, headers, Ct);
        using (var json = JsonDocument.Parse(rejected.Body))
        {
            Assert.False(json.RootElement.GetProperty("success").GetBoolean());
            var error = json.RootElement.GetProperty("errors")[0];
            Assert.Equal(3, error.GetProperty("line").GetInt32());
            Assert.Contains("模板无法解析", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        Assert.Contains("Ajax 覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // 令牌不对、没有能力：不存
        var expired = await site.FormAsync(Endpoints.TemplateActionEndpoints.SavePath, [new("__RequestVerificationToken", "bad"), new("theme", "aurora"), new("path", path), new("content", "x")], site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, expired.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(Endpoints.TemplateActionEndpoints.SavePath, Fields("x"), null, null, Ct)).StatusCode);

        // —— 步骤：还原到主题文件后覆盖消失 ——
        var confirm = await site.GetAsync(Path + "?path=" + path + "&restore=1", site.Admin, Ct);
        Assert.Contains("还原到主题文件？", confirm.Body, StringComparison.Ordinal);

        var restored = await PostAsync(site, Path + "?path=" + path + "&restore=1", "restore", ("path", path));
        Redirected(restored);
        Assert.Equal("已还原到主题文件。", Flash(restored).Text);

        await using (var scope = site.Site.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync("aurora", path, Ct));
        }

        Assert.DoesNotContain("Ajax 覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // —— 版本化实体保存：无覆盖为 null，已有覆盖的零版本不能与其混淆 ——
        await using var firstScope = site.Site.CreateScope();
        await using var secondScope = site.Site.CreateScope();
        var firstStore = firstScope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
        var secondStore = secondScope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
        Assert.Null(await firstStore.GetAsync("aurora", path, Ct));
        Assert.Null(await secondStore.GetAsync("aurora", path, Ct));
        Assert.Null(await firstStore.TrySaveAsync("aurora", path, "<p>不存在的版本不能创建</p>", 1, Ct));
        Assert.Null(await firstStore.GetAsync("aurora", path, Ct));
        var created = await firstStore.TrySaveAsync("aurora", path, "{% layout 'base' %}<p>版本化模板初稿</p>", null, Ct);
        Assert.NotNull(created?.Override);
        var version = created.Override.Version;
        Assert.Equal(0, version);
        Assert.Contains("版本化模板初稿", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Null(await secondStore.TrySaveAsync("aurora", path, "<p>陈旧的创建</p>", null, Ct));
        var secondOpened = await secondStore.GetAsync("aurora", path, Ct);
        Assert.Equal(version, secondOpened!.Version);
        var updated = await firstStore.TrySaveAsync("aurora", path, "{% layout 'base' %}<p>版本化模板新稿</p>", version, Ct);
        Assert.NotNull(updated?.Override);
        Assert.Equal(version + 1, updated.Override.Version);
        Assert.Null(await secondStore.TrySaveAsync("aurora", path, "<p>陈旧的替换</p>", secondOpened.Version, Ct));
        var afterConflict = await secondStore.GetAsync("aurora", path, Ct);
        Assert.Equal(updated.Override, afterConflict);
        Assert.Contains("版本化模板新稿", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        var invalid = await secondStore.TrySaveAsync("aurora", path, "{% if %}", updated.Override.Version, Ct);
        Assert.NotNull(invalid);
        Assert.True(invalid.Vetoed);
        Assert.NotEmpty(invalid.Messages);
        Assert.Equal(afterConflict, await secondStore.GetAsync("aurora", path, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => firstStore.TrySaveAsync("aurora", path, "<p>负版本</p>", -1, Ct));
        Assert.True(await firstStore.DeleteAsync("aurora", path, Ct));
        Assert.DoesNotContain("版本化模板", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // —— JSON 页面模板走同一个真实表单、目录与脚本端点，保存后替换已暖的 Liquid 首页 ——
        const string jsonPath = "templates/index.json";
        const string jsonContent = """{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"JSON首页覆盖 {{ site.title }}"}}]}""";
        var originalHome = await site.Site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, originalHome.StatusCode);
        var jsonSaved = await PostAsync(site, Path + "?path=" + jsonPath, "template", ("path", jsonPath), ("content", jsonContent));
        Redirected(jsonSaved);
        Assert.Equal("已保存。", Flash(jsonSaved).Text);
        var jsonPage = await site.GetAsync(Path + "?path=" + jsonPath, site.Admin, Ct);
        Assert.Contains("?path=templates%2Findex.json\"", jsonPage.Body, StringComparison.Ordinal);
        Assert.Contains("aria-current=\"true\"", jsonPage.Body, StringComparison.Ordinal);
        Assert.Contains("还原到主题文件", jsonPage.Body, StringComparison.Ordinal);
        var jsonHome = await site.Site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, jsonHome.StatusCode);
        Assert.Contains("JSON首页覆盖 {{ site.title }}", jsonHome.Body, StringComparison.Ordinal);
        Assert.Contains("np-site-blocks", jsonHome.Body, StringComparison.Ordinal);

        var jsonToken = TokenPattern().Match(jsonPage.Body).Groups[1].Value;
        Assert.NotEmpty(jsonToken);
        var jsonCookie = jsonPage.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        List<KeyValuePair<string, string>> JsonFields(string body) =>
        [
            new("__RequestVerificationToken", jsonToken), new("theme", "aurora"),
            new("path", jsonPath), new("content", body),
        ];
        var jsonHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = jsonCookie };
        var jsonAjax = await site.FormAsync(Endpoints.TemplateActionEndpoints.SavePath, JsonFields(jsonContent.Replace("JSON首页覆盖", "JSON脚本更新", StringComparison.Ordinal)), site.Admin, jsonHeaders, Ct);
        using (var json = JsonDocument.Parse(jsonAjax.Body))
        {
            Assert.True(json.RootElement.GetProperty("success").GetBoolean());
            Assert.True(json.RootElement.GetProperty("version").GetInt32() > 0);
        }

        var beforeInvalid = await firstStore.GetAsync("aurora", jsonPath, Ct);
        Assert.NotNull(beforeInvalid);
        var invalidJson = await site.FormAsync(Endpoints.TemplateActionEndpoints.SavePath, JsonFields("{\"v\":1,\"blocks\":[null]}"), site.Admin, jsonHeaders, Ct);
        using (var json = JsonDocument.Parse(invalidJson.Body))
        {
            Assert.False(json.RootElement.GetProperty("success").GetBoolean());
            Assert.NotEmpty(json.RootElement.GetProperty("errors").EnumerateArray());
        }

        Assert.Equal(beforeInvalid, await firstStore.GetAsync("aurora", jsonPath, Ct));
        Assert.Contains("JSON脚本更新", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        var jsonRestored = await PostAsync(site, Path + "?path=" + jsonPath + "&restore=1", "restore", ("path", jsonPath));
        Redirected(jsonRestored);
        Assert.Equal("已还原到主题文件。", Flash(jsonRestored).Text);
        Assert.Null(await firstStore.GetAsync("aurora", jsonPath, Ct));
        Assert.DoesNotContain(await firstScope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ListAsync("aurora", Ct), static f => f.Path == jsonPath);
        var restoredHome = await site.Site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, restoredHome.StatusCode);
        Assert.Contains("skip-link", restoredHome.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("JSON脚本更新", restoredHome.Body, StringComparison.Ordinal);
    }

    /// <summary>按选定模板预览首页，验证访问权限、无效路径和访客首页隔离。</summary>
    [Fact]
    public async Task 模板预览按指定文件渲染并与公开首页隔离()
    {
        await using var site = await CreateAsync();
        const string previewPath = "/_np/theme-template-preview?path=";
        const string indexPreview = previewPath + "templates%2Findex.liquid";
        const string homeMarker = "访客首页模板";
        const string indexMarker = "管理员索引模板预览";

        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            var home = await store.SaveAsync("aurora", "templates/home.liquid", $"{{% layout 'base' %}}<p>{homeMarker}</p>", Ct);
            var index = await store.SaveAsync("aurora", "templates/index.liquid", $"{{% layout 'base' %}}<p>{indexMarker}</p>", Ct);
            Assert.NotNull(home.Override);
            Assert.NotNull(index.Override);
        }

        // 首页按模板层级优先使用 home。预览 index 时，两者共用同一个首页样本。
        var publicBefore = await site.Site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, publicBefore.StatusCode);
        Assert.Contains(homeMarker, publicBefore.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(indexMarker, publicBefore.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(indexPreview, null, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(indexPreview, site.Subscriber, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(previewPath + "templates%2Funknown.liquid", site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(previewPath + "templates%2F..%2Ftemplates%2Findex.liquid", site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(previewPath + "parts%2Fheader.liquid", site.Admin, Ct)).StatusCode);

        var preview = await site.GetAsync(indexPreview, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.Contains(indexMarker, preview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(homeMarker, preview.Body, StringComparison.Ordinal);
        Assert.Equal("no-store", preview.Headers.CacheControl.ToString());
        Assert.Equal("SAMEORIGIN", preview.Headers.XFrameOptions.ToString());

        var notFound = await site.GetAsync(previewPath + "templates%2F404.liquid", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, notFound.StatusCode);
        Assert.Contains("class=\"not-found\"", notFound.Body, StringComparison.Ordinal);

        var publicAfter = await site.Site.SendAsync("/", Ct);
        Assert.Equal(publicBefore.StatusCode, publicAfter.StatusCode);
        Assert.Contains(homeMarker, publicAfter.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(indexMarker, publicAfter.Body, StringComparison.Ordinal);
        Assert.Equal(publicBefore.Headers.CacheControl.ToString(), publicAfter.Headers.CacheControl.ToString());
    }

    /// <summary>二〇二五的目录查询只读取公开记录，单页目录占位与独立页面样例分离。</summary>
    [Fact]
    public async Task 二〇二五模板目录隔离主内容与私密查询结果()
    {
        var themes = System.IO.Path.GetFullPath(System.IO.Path.Combine(ThemesPath, "..", "..", "..", "themes"));
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, "twentytwentyfive", Ct);
        const string publicPost = "公开文章用于目录查询";
        const string privatePost = "私密文章不可进入模板目录";
        const string pageBody = "独立预览中的实际页面正文";
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var draft in new[]
            {
                new ContentDraft("post") { Title = publicPost, Status = ContentStatus.Published },
                new ContentDraft("post") { Title = privatePost, Status = ContentStatus.Private },
                new ContentDraft("page") { Title = "实际页面", Status = ContentStatus.Published, Body = NetPress.Blocks.BlockTree.FromText(pageBody) },
            })
            {
                var result = await store.SaveAsync(draft, Ct);
                Assert.NotNull(result.Content);
            }
        }

        const string preview = "/_np/theme-template-preview?path=templates%2F";
        const string examples = "&examples=1";
        var directory = await site.GetAsync("/admin/site-editor/templates?view=list&selected=templates%2Farchive.liquid", site.Admin, Ct);
        Assert.Contains("archive.liquid&amp;examples=1", directory.Body, StringComparison.Ordinal);
        var archive = await site.GetAsync(preview + "archive.liquid" + examples, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, archive.StatusCode);
        Assert.Equal("no-store", archive.Headers.CacheControl.ToString());
        Assert.Contains(publicPost, archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(privatePost, archive.Body, StringComparison.Ordinal);
        Assert.Contains("np-query-no-results", archive.Body, StringComparison.Ordinal);
        Assert.Contains("np-query-pagination-numbers", archive.Body, StringComparison.Ordinal);

        var page = await site.GetAsync(preview + "page.liquid" + examples, site.Admin, Ct);
        Assert.Contains("这是内容区块", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(pageBody, page.Body, StringComparison.Ordinal);
        var sample = await site.GetAsync(preview + "page.liquid", site.Admin, Ct);
        Assert.Contains(pageBody, sample.Body, StringComparison.Ordinal);
    }

    private static Task<AdminSite> CreateAsync() =>
        AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: ThemesPath, theme: "aurora");

    /// <summary>打开页面拿防伪令牌，按 <paramref name="handler"/> 提交那一张命名表单。</summary>
    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, string path, string handler, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.Contains($"name=\"_handler\" value=\"{handler}\"", page.Body, StringComparison.Ordinal);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };
        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return await site.FormAsync(path, list, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
    }

    private static string PathOf(Microsoft.Extensions.Primitives.StringValues location) =>
        Uri.TryCreate(location.ToString(), UriKind.Absolute, out var uri) ? uri.PathAndQuery : location.ToString();

    private static void Redirected(Testing.TestResponse response)
    {
        if (response.StatusCode == StatusCodes.Status302Found)
        {
            return;
        }

        var issues = Regex.Matches(response.Body, "<li class=\"pg-templates__issue\">(.*?)</li>", RegexOptions.Singleline).Select(static m => Regex.Replace(m.Groups[1].Value, "<[^>]+>", " "));
        Assert.Fail($"期望 302，实际 {response.StatusCode}：{string.Join(" / ", issues).Trim()}");
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        using var document = JsonDocument.Parse(Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]));
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
