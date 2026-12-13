using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Modules.ClassicEditor;
using NetPress.Modules.Posts;
using NetPress.Samples.Events;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>内容编辑页（35 P05 / P06 / P06b），静态表单由 Blazor 表单处理接 POST。五条场景：新建页 / 编辑页 → 投稿者只能提交审核 → 保存草稿 / 发布 / 定时 → 能力 → 回收站；
/// 可见性（置顶 / 密码 / 私密）→ 讨论框与页面默认关闭评论 → 置顶受类型限制；版本冲突 → 自动保存与恢复修订；插件声明的字段；主题声明的模板下拉。</summary>
public sealed partial class ContentEditTests
{
    private const string NewPath = "/admin/posts/new";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 经典插件的默认编辑器切换权限和个人偏好()
    {
        const string writing = "/admin/settings/writing";
        const string account = "/admin/account";
        const string pageNew = "/admin/pages/new";
        const string classicMount = "data-np-module=\"@netpress/editor/classic\"";
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(ClassicEditorPlugin)], Ct);

        var activated = await site.GetAsync(NewPath + "?editor=block", site.Admin, Ct);
        Assert.Contains(classicMount, activated.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"{NewPath}?editor=block\"", activated.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"editor-preference\"", (await site.GetAsync(account, site.Author, Ct)).Body, StringComparison.Ordinal);

        async Task SaveSettingsAsync(string allowSwitching)
        {
            var (fields, headers) = await FormAsync(site, writing, site.Admin,
                ("editor-default", "block"), ("editor-switch", allowSwitching));
            Redirected(await site.FormAsync(writing, fields, site.Admin, headers, Ct));
            var reopened = await site.GetAsync(writing, site.Admin, Ct);
            Assert.Matches("name=\"editor-default\" value=\"block\"[^>]*checked", reopened.Body);
            Assert.Matches($"name=\"editor-switch\" value=\"{allowSwitching}\"[^>]*checked", reopened.Body);
        }

        await SaveSettingsAsync("false");
        var locked = await site.GetAsync(pageNew + "?editor=classic", site.Admin, Ct);
        Assert.Equal(JsonValueKind.Null, EditorData(locked.Body).GetProperty("urls").GetProperty("classic").ValueKind);
        var (forged, forgedHeaders) = await FormAsync(site, pageNew + "?editor=classic", site.Admin,
            ("action", "save"), ("title", "禁用切换时的经典表单"), ("mode", "classic"), ("content", "<p>不应写入</p>"));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(pageNew + "?editor=classic", forged, site.Admin, forgedHeaders, Ct)).StatusCode);

        await SaveSettingsAsync("true");
        Assert.Equal(pageNew + "?editor=classic", EditorData((await site.GetAsync(pageNew, site.Admin, Ct)).Body)
            .GetProperty("urls").GetProperty("classic").GetString());
        Assert.Contains(classicMount, (await site.GetAsync(pageNew + "?editor=classic", site.Admin, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, EditorData((await site.GetAsync("/admin/patterns/new?editor=classic", site.Admin, Ct)).Body)
            .GetProperty("urls").GetProperty("classic").ValueKind);

        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(author);
        var (preference, preferenceHeaders) = await FormAsync(site, account, site.Author,
            ("editor-preference", "classic"), ("displayName", author.DisplayName), ("email", author.Email), ("slug", author.Slug));
        Redirected(await site.FormAsync(account, preference, site.Author, preferenceHeaders, Ct));
        Assert.Matches("name=\"editor-preference\" value=\"classic\"[^>]*checked", (await site.GetAsync(account, site.Author, Ct)).Body);
        Assert.Contains(classicMount, (await site.GetAsync(NewPath, site.Author, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal("post", EditorData((await site.GetAsync(NewPath, site.Admin, Ct)).Body).GetProperty("type").GetProperty("name").GetString());

        const string plugins = "/admin/plugins";
        var (disable, disableHeaders) = await FormAsync(site, plugins, site.Admin,
            ("action", "disable:netpress.classic-editor"), ("returnUrl", plugins));
        var disabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, disable, site.Admin, disableHeaders, Ct);
        Redirected(disabled);
        Assert.Equal("success", Flash(disabled).Tone);
        Assert.Equal(JsonValueKind.Null, EditorData((await site.GetAsync(NewPath + "?editor=classic", site.Author, Ct)).Body)
            .GetProperty("urls").GetProperty("classic").ValueKind);
        Assert.DoesNotContain("name=\"editor-default\"", (await site.GetAsync(writing, site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 两位编辑共用上次入口且经典表单只在确认后转换区块正文()
    {
        const string classicMount = "data-np-module=\"@netpress/editor/classic\"";
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct);
        await SetPolicyAsync(defaultToClassic: false, allowSwitching: true);
        await using (var scope = site.Site.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IClassicEditor>().SavePreferenceAsync(site.Author.GetUserId()!.Value, true, Ct);

        var body = BlockTree.FromText("区块第一段\n区块第二段");
        var id = await SeedPostAsync(site, "区块旧稿", ContentStatus.Draft, site.Author, body);
        var original = await GetAsync(site, id);
        var path = $"/admin/posts/{id}";
        var classicPath = path + "?editor=classic";
        var blockPath = path + "?editor=block";
        Assert.Null(await LastEditorAsync(original));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(classicPath, site.Subscriber, Ct)).StatusCode);
        Assert.Null(await LastEditorAsync(original));
        Assert.Equal(id, EditorData((await site.GetAsync(path, site.Author, Ct)).Body).GetProperty("contentId").GetInt64());
        Assert.False(await LastEditorAsync(original));

        var classic = await site.GetAsync(classicPath, site.Author, Ct);
        Assert.Contains(classicMount, classic.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"protectedBody\" value=\"1\"", classic.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"convertBody\" value=\"1\"", classic.Body, StringComparison.Ordinal);
        Assert.DoesNotMatch("name=\"convertBody\"[^>]*checked", classic.Body);
        Assert.True(await LastEditorAsync(original));
        var (openForm, openHeaders) = await FormAsync(site, classicPath, site.Author,
            ("action", "save"), ("mode", "classic"), ("protectedBody", "1"), ("title", "已打开的经典表单"));
        Assert.Contains(classicMount, (await site.GetAsync(path, site.Admin, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(id, EditorData((await site.GetAsync(blockPath, site.Admin, Ct)).Body).GetProperty("contentId").GetInt64());
        Assert.Equal(id, EditorData((await site.GetAsync(path, site.Author, Ct)).Body).GetProperty("contentId").GetInt64());
        Assert.False(await LastEditorAsync(original));
        var reopened = await GetAsync(site, id);
        Assert.Equal(original.Version, reopened.Version);
        Assert.Equal(original.Body.ToJson(), reopened.Body.ToJson());

        Redirected(await site.FormAsync(path, openForm, site.Author, openHeaders, Ct));
        var authorSaved = await GetAsync(site, id);
        Assert.Equal("已打开的经典表单", authorSaved.Title);
        Assert.Equal(original.Body.ToJson(), authorSaved.Body.ToJson());
        Assert.False(await LastEditorAsync(authorSaved));

        await SetPolicyAsync(defaultToClassic: true, allowSwitching: false);
        Assert.Contains(classicMount, (await site.GetAsync(blockPath, site.Admin, Ct)).Body, StringComparison.Ordinal);
        Assert.Contains(classicMount, (await site.GetAsync(classicPath, site.Admin, Ct)).Body, StringComparison.Ordinal);
        var (locked, lockedHeaders) = await FormAsync(site, blockPath, site.Admin,
            ("action", "save"), ("title", "站点锁定下不应改写"), ("mode", "blocks"), ("body", BlockTree.Empty.ToJson()));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(blockPath, locked, site.Admin, lockedHeaders, Ct)).StatusCode);
        Assert.Equal(authorSaved.Version, (await GetAsync(site, id)).Version);
        Assert.False(await LastEditorAsync(original));

        long category;
        await using (var scope = site.Site.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<ITermStore>()
                .SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "新分类", Slug = "new-category" }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            category = result.Term!.Id;
        }

        var (metadata, metadataHeaders) = await FormAsync(site, path, site.Admin,
            ("action", "save"), ("mode", "classic"), ("protectedBody", "1"), ("title", "只改标题和分类"),
            ("terms.category.present", "1"), ("terms.category", Id(category)), ("content", "<p>不能覆盖原区块</p>"));
        Redirected(await site.FormAsync(path, metadata, site.Admin, metadataHeaders, Ct));
        var updated = await GetAsync(site, id);
        Assert.Equal("只改标题和分类", updated.Title);
        Assert.Equal(category, Assert.Single(updated.Terms[PostsPlugin.CategoryTaxonomy]));
        Assert.Equal(original.Body.ToJson(), updated.Body.ToJson());
        Assert.False(await LastEditorAsync(updated));

        var (legacyForm, legacyHeaders) = await FormAsync(site, path, site.Admin,
            ("action", "save"), ("mode", "text"), ("title", updated.Title), ("text", "旧式纯文本也不能覆盖原区块"));
        Redirected(await site.FormAsync(path, legacyForm, site.Admin, legacyHeaders, Ct));
        updated = await GetAsync(site, id);
        Assert.Equal(original.Body.ToJson(), updated.Body.ToJson());

        // 自动保存也从服务端的当前正文确定是否需要保护。
        var (autosave, autosaveHeaders) = await FormAsync(site, path, site.Admin,
            ("type", "post"), ("id", Id(id)), ("mode", "classic"), ("title", "自动保存标题"), ("content", "<p>不能覆盖原区块</p>"));
        var autoResponse = await site.FormAsync(Endpoints.ContentEditEndpoints.AutosavePath, autosave, site.Admin, autosaveHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, autoResponse.StatusCode);
        var (stale, staleHeaders) = await FormAsync(site, path, site.Admin,
            ("type", "post"), ("id", Id(id)), ("mode", "classic"), ("protectedBody", "1"), ("version", Id(original.Version)),
            ("title", "过期自动保存"), ("content", "<p>过期正文</p>"));
        var staleResponse = await site.FormAsync(Endpoints.ContentEditEndpoints.AutosavePath, stale, site.Admin, staleHeaders, Ct);
        Assert.Equal(StatusCodes.Status409Conflict, staleResponse.StatusCode);
        var (wrongAutosave, wrongAutosaveHeaders) = await FormAsync(site, path, site.Admin,
            ("type", "post"), ("id", Id(id)), ("mode", "blocks"), ("title", "错误的自动保存模式"), ("body", BlockTree.Empty.ToJson()));
        var rejectedAutosave = await site.FormAsync(Endpoints.ContentEditEndpoints.AutosavePath, wrongAutosave, site.Admin, wrongAutosaveHeaders, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, rejectedAutosave.StatusCode);
        await using (var scope = site.Site.CreateScope())
        {
            var revision = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAutosaveAsync(id, site.Admin.GetUserId()!.Value, Ct);
            Assert.NotNull(revision);
            Assert.Equal("自动保存标题", revision.Title);
            Assert.Equal(original.Body.ToJson(), revision.Body.ToJson());
        }
        Assert.Equal(updated.Version, (await GetAsync(site, id)).Version);

        // 模拟正文仍在、但已经没有正式修订的旧稿。转换必须补齐可恢复的快照。
        await using (var scope = site.Site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var removed = await db.ContentRevisions.Where(revision => revision.ContentId == id && revision.Kind != "autosave")
                .ExecuteDeleteAsync(Ct);
            Assert.True(removed > 0);
            var revisions = await scope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(id, includeAutosaves: true, Ct);
            Assert.Equal(RevisionKind.Autosave, Assert.Single(revisions).Kind);
        }

        const string convertedHtml = "<p>明确替换为经典内容</p>";
        var (conversion, conversionHeaders) = await FormAsync(site, path, site.Admin,
            ("action", "save"), ("mode", "classic"), ("protectedBody", "1"), ("convertBody", "1"),
            ("title", updated.Title), ("content", convertedHtml));
        Redirected(await site.FormAsync(path, conversion, site.Admin, conversionHeaders, Ct));
        var converted = await GetAsync(site, id);
        Assert.Equal("core/freeform", Assert.Single(converted.Body.Blocks).Type);
        Assert.Equal(convertedHtml, Services.ContentEditService.ClassicHtml(converted.Body));
        long revisionId;
        await using (var scope = site.Site.CreateScope())
        {
            var revisions = await scope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(id, includeAutosaves: false, Ct);
            revisionId = revisions.First(revision => revision.Title == updated.Title && revision.Body.Equals(updated.Body)).Id;
        }
        var (restore, restoreHeaders) = await FormAsync(site, path, site.Admin,
            ("action", $"restore:{revisionId}"), ("mode", "classic"));
        Redirected(await site.FormAsync(path, restore, site.Admin, restoreHeaders, Ct));
        Assert.Equal(original.Body.ToJson(), (await GetAsync(site, id)).Body.ToJson());
        Assert.False(await LastEditorAsync(original));

        var lockedDraft = await CreateRestDraftAsync("?editor=block", "锁定时建立的 REST 草稿");
        Assert.Null(await LastEditorAsync(lockedDraft));
        await SetPolicyAsync(defaultToClassic: false, allowSwitching: true);
        Assert.Equal(id, EditorData((await site.GetAsync(path, site.Author, Ct)).Body).GetProperty("contentId").GetInt64());

        var largeClassicHtml = "<p>原经典正文的开头</p><p>" + new string('x', 256 * 1024) + "</p><p>原经典正文的结尾 &amp; 标记</p>";
        var oldClassicBody = Services.ContentEditService.Classic(largeClassicHtml);
        var oldClassicBlock = Assert.Single(oldClassicBody.Blocks);
        oldClassicBlock.Id = "legacy-freeform";
        oldClassicBlock.Name = "旧稿正文块";
        var oldClassicId = await SeedPostAsync(site, "经典旧稿", ContentStatus.Draft, site.Admin, oldClassicBody);
        var oldClassic = await GetAsync(site, oldClassicId);
        var oldClassicPath = $"/admin/posts/{oldClassicId}";
        Assert.Null(await LastEditorAsync(oldClassic));
        var legacyPage = await site.GetAsync(oldClassicPath, site.Admin, Ct);
        Assert.Contains(classicMount, legacyPage.Body, StringComparison.Ordinal);
        var textarea = Regex.Match(legacyPage.Body, "<textarea[^>]*id=\"np-edit-content\"[^>]*>(.*?)</textarea>", RegexOptions.Singleline);
        Assert.True(textarea.Success);
        Assert.Equal(largeClassicHtml, System.Net.WebUtility.HtmlDecode(textarea.Groups[1].Value));
        var blockVisit = await site.GetAsync(oldClassicPath + "?editor=block", site.Editor, Ct);
        Assert.Equal(oldClassicId, EditorData(blockVisit.Body).GetProperty("contentId").GetInt64());
        Assert.False(await LastEditorAsync(oldClassic));
        Assert.Equal(oldClassicId, EditorData((await site.GetAsync(oldClassicPath, site.Admin, Ct)).Body).GetProperty("contentId").GetInt64());

        const string editedHtml = "<p>修改经典正文</p>";
        var (editClassic, editClassicHeaders) = await FormAsync(site, oldClassicPath + "?editor=classic", site.Admin,
            ("action", "save"), ("mode", "classic"), ("title", "经典旧稿"), ("content", editedHtml));
        Redirected(await site.FormAsync(oldClassicPath, editClassic, site.Admin, editClassicHeaders, Ct));
        var editedClassic = await GetAsync(site, oldClassicId);
        var editedClassicBlock = Assert.Single(editedClassic.Body.Blocks);
        Assert.Equal(editedHtml, Services.ContentEditService.ClassicHtml(editedClassic.Body));
        Assert.Equal(oldClassicBlock.Id, editedClassicBlock.Id);
        Assert.Equal(oldClassicBlock.Name, editedClassicBlock.Name);

        var normalDraft = await CreateRestDraftAsync("", "普通 REST 空草稿");
        Assert.True(normalDraft.Body.IsEmpty);
        Assert.Null(await LastEditorAsync(normalDraft));
        Assert.Contains(classicMount, (await site.GetAsync($"/admin/posts/{normalDraft.Id}", site.Author, Ct)).Body, StringComparison.Ordinal);
        Assert.True(await LastEditorAsync(normalDraft));
        Assert.Contains(classicMount, (await site.GetAsync($"/admin/posts/{normalDraft.Id}", site.Admin, Ct)).Body, StringComparison.Ordinal);

        var blockDraft = await CreateRestDraftAsync("?editor=block", "标记编辑器的 REST 空草稿");
        Assert.True(blockDraft.Body.IsEmpty);
        Assert.False(await LastEditorAsync(blockDraft));
        Assert.Equal(blockDraft.Id, EditorData((await site.GetAsync($"/admin/posts/{blockDraft.Id}", site.Author, Ct)).Body).GetProperty("contentId").GetInt64());

        var classicNew = NewPath + "?editor=classic";
        var (newForm, newHeaders) = await FormAsync(site, classicNew, site.Admin,
            ("action", "save"), ("mode", "classic"), ("title", "通过经典表单新建的空草稿"));
        var newResponse = await site.FormAsync(classicNew, newForm, site.Admin, newHeaders, Ct);
        Redirected(newResponse);
        var newPath = PathOf(newResponse.Headers.Location);
        var classicDraft = await GetAsync(site, long.Parse(newPath.Split('/')[^1], CultureInfo.InvariantCulture));
        Assert.True(classicDraft.Body.IsEmpty);
        Assert.True(await LastEditorAsync(classicDraft));
        Assert.Contains(classicMount, (await site.GetAsync(newPath, site.Admin, Ct)).Body, StringComparison.Ordinal);

        async Task SetPolicyAsync(bool defaultToClassic, bool allowSwitching)
        {
            await using var scope = site.Site.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IClassicEditor>()
                .SaveSettingsAsync(new ClassicEditorSettings(defaultToClassic, allowSwitching), Ct);
        }

        async Task<bool?> LastEditorAsync(Content content)
        {
            await using var scope = site.Site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IClassicEditor>().ReadLastEditorAsync(content, Ct);
        }

        async Task<Content> CreateRestDraftAsync(string query, string title)
        {
            var response = await site.Site.SendAsync(new Testing.TestRequest("/api/v1/content/post" + query)
            {
                Method = "POST",
                User = site.Author,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { title, status = ContentStatus.Draft }),
            }, Ct);
            Assert.Equal(StatusCodes.Status201Created, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            return await GetAsync(site, json.RootElement.GetProperty("id").GetInt64());
        }
    }

    [Fact]
    public async Task 新建编辑保存发布定时与回收站()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：管理员打开新建页与编辑页 ——
        var seeded = await SeedPostAsync(site, "秋日登山装备清单", ContentStatus.Published, site.Author);

        var fresh = await site.GetAsync(NewPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, fresh.StatusCode);
        Assert.Contains("name=\"title\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"_handler\"", fresh.Body, StringComparison.Ordinal);
        // 经典编辑器的「发布」框（同 WordPress）：新建时状态下拉只有待审 / 草稿，「已发布」靠主按钮；私密在「可见性」里
        Assert.DoesNotContain("<option value=\"published\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"visibility\" value=\"private\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"terms.category.present\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("装备", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"terms.tag.names\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"featuredMediaId\"", fresh.Body, StringComparison.Ordinal);
        // 新建缺省是经典编辑器（照 WordPress 经典编辑器插件）：正文是 name=content 的 HTML 文本框，可视化视图是 JS 应用页模块
        Assert.Contains("name=\"mode\" value=\"classic\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"content\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-mount=\"module\" data-np-module=\"@netpress/editor/classic\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("切换到区块编辑器", fresh.Body, StringComparison.Ordinal);
        Assert.Contains(">发布<", fresh.Body, StringComparison.Ordinal);

        // ?editor=block：区块编辑页是 WordPress 式外壳（@netpress/editor 前端应用，文章走 REST）：页面只给挂载点、带 nonce 的上下文与页面数据
        var blocks = await site.GetAsync(NewPath + "?editor=block", site.Admin, Ct);
        Assert.Contains("data-np-mount=\"module\" data-np-module=\"@netpress/editor\"", blocks.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-ctx nonce=\"", blocks.Body, StringComparison.Ordinal);
        Assert.Contains("\"apiBase\":\"/api/v1\"", blocks.Body, StringComparison.Ordinal);
        var data = EditorData(blocks.Body);
        Assert.Equal("post", data.GetProperty("type").GetProperty("name").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, data.GetProperty("contentId").ValueKind);
        Assert.Equal("/admin/posts/new?editor=classic", data.GetProperty("urls").GetProperty("classic").GetString());
        Assert.Equal("/admin/posts/{id}", data.GetProperty("urls").GetProperty("edit").GetString());
        Assert.True(data.GetProperty("can").GetProperty("publish").GetBoolean());
        Assert.Contains(data.GetProperty("taxonomies").EnumerateArray(), static t => t.GetProperty("name").GetString() == "category" && t.GetProperty("hierarchical").GetBoolean());
        Assert.Contains("name=\"_handler\" value=\"edit\"", blocks.Body, StringComparison.Ordinal);   // 没有脚本时仍能整表单提交
        Assert.DoesNotContain("name=\"id\"", fresh.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-autosave=", fresh.Body, StringComparison.Ordinal);

        var edit = await site.GetAsync($"/admin/posts/{seeded}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, edit.StatusCode);
        Assert.Contains("value=\"秋日登山装备清单\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"id\" value=\"{seeded}\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"version\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-autosave=\"/admin/_actions/content-autosave\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains(">更新<", edit.Body, StringComparison.Ordinal);
        Assert.Contains("固定链接：", edit.Body, StringComparison.Ordinal);
        Assert.Contains("checked", Regex.Match(edit.Body, "<input[^>]*value=\"[0-9]+\"[^>]*name=\"terms.category\"[^>]*>|<input[^>]*name=\"terms.category\"[^>]*>").Value, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/posts/987654", site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/content/nope/new", site.Admin, Ct)).StatusCode);

        // —— 步骤：投稿者新建只能提交审核 ——
        var contributorPage = await site.GetAsync(NewPath, site.Contributor, Ct);
        Assert.Equal(StatusCodes.Status200OK, contributorPage.StatusCode);
        Assert.DoesNotContain("<option value=\"published\"", contributorPage.Body, StringComparison.Ordinal);
        Assert.Contains(">提交审核<", contributorPage.Body, StringComparison.Ordinal);

        var (submit, submitHeaders) = await FormAsync(site, NewPath, site.Contributor, ("action", "publish"), ("title", "投稿者的新稿"), ("mode", "text"), ("text", "第一段"));
        var submitted = await site.FormAsync(NewPath, submit, site.Contributor, submitHeaders, Ct);
        Redirected(submitted);
        var location = PathOf(submitted.Headers.Location);
        Assert.StartsWith("/admin/posts/", location, StringComparison.Ordinal);
        var pending = await GetAsync(site, long.Parse(location[(location.LastIndexOf('/') + 1)..], CultureInfo.InvariantCulture));
        Assert.Equal(ContentStatus.Pending, pending.Status);
        Assert.Equal(site.Contributor.GetUserId(), pending.AuthorId);
        Assert.Equal("已提交审核。", Flash(submitted).Text);

        // —— 步骤：保存草稿、发布与定时 ——
        var draftBody = BlockTree.FromText("第一段\n第二段");
        var (create, headers) = await FormAsync(site, NewPath + "?editor=block", site.Admin, ("action", "save"), ("title", "川西小环线"), ("mode", "blocks"), ("body", draftBody.ToJson()), ("excerpt", "摘要"), ("terms.tag.names", "摄影，秦岭"));
        var created = await site.FormAsync(NewPath, create, site.Admin, headers, Ct);
        Redirected(created);
        Assert.Equal("已保存。", Flash(created).Text);
        var id = long.Parse(PathOf(created.Headers.Location).Split('/')[^1], CultureInfo.InvariantCulture);
        var draft = await GetAsync(site, id);
        Assert.Equal(ContentStatus.Draft, draft.Status);
        Assert.Equal(2, draft.Body.Blocks.Count);
        Assert.Equal("摘要", draft.Excerpt);
        Assert.NotEmpty(draft.Slug);
        Assert.Equal(2, draft.Terms[PostsPlugin.TagTaxonomy].Count);

        var path = $"/admin/posts/{id}";
        // 区块新稿记住其编辑器。切到经典后，分类标签仍留在编辑页。
        var editPage = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(id, EditorData(editPage.Body).GetProperty("contentId").GetInt64());
        Assert.Contains("摄影，秦岭", (await site.GetAsync(path + "?editor=classic", site.Admin, Ct)).Body, StringComparison.Ordinal);

        var (publish, headers2) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "川西小环线"), ("mode", "blocks"), ("body", draft.Body.ToJson()), ("when", "now"));
        var published = await site.FormAsync(path, publish, site.Admin, headers2, Ct);
        Redirected(published);
        Assert.Equal("已发布。", Flash(published).Text);
        var live = await GetAsync(site, id);
        Assert.Equal(ContentStatus.Published, live.Status);
        Assert.NotNull(live.PublishedAt);
        Assert.Equal(2, live.Body.Blocks.Count);

        var (schedule, headers3) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "川西小环线"), ("mode", "blocks"), ("body", live.Body.ToJson()), ("when", "later"), ("publishedAt", "2030-01-01T08:00"));
        var scheduled = await site.FormAsync(path, schedule, site.Admin, headers3, Ct);
        Redirected(scheduled);
        Assert.Equal("已定时发布。", Flash(scheduled).Text);
        var later = await GetAsync(site, id);
        Assert.Equal(ContentStatus.Scheduled, later.Status);
        Assert.Equal(2030, later.PublishedAt!.Value.Year);
        var again = await site.GetAsync(path + "?editor=classic", site.Admin, Ct);   // 定时的时间在经典编辑器的「发布」框里看
        Assert.Contains("value=\"2030-01-01T08:00\"", again.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"when\" value=\"later\"", again.Body, StringComparison.Ordinal);   // 经典编辑器的「发布」框用隐藏域记「定时」
        Assert.Contains("<meta name=\"np-utc-offset\" content=\"480\"", again.Body, StringComparison.Ordinal);

        // npui 日期选择器交上来的是空格写法（2031-02-03 09:15），服务端同样认
        var (picked, headers4) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "川西小环线"), ("mode", "blocks"), ("body", live.Body.ToJson()), ("when", "later"), ("publishedAt", "2031-02-03 09:15"));
        Redirected(await site.FormAsync(path, picked, site.Admin, headers4, Ct));
        var moved = await GetAsync(site, id);
        Assert.Equal(new DateTime(2031, 2, 3, 9, 15, 0), moved.PublishedAt!.Value.ToOffset(TimeSpan.FromHours(8)).DateTime);

        // —— 步骤：没有能力的人打不开也改不了 ——
        var editorsDraft = await SeedPostAsync(site, "编辑的稿", ContentStatus.Draft, site.Editor);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(NewPath, site.Subscriber, Ct)).StatusCode);
        var others = await site.GetAsync($"/admin/posts/{editorsDraft}", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, others.StatusCode);
        Assert.Contains("没有权限", others.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(NewPath, null, Ct)).StatusCode);

        // —— 步骤：移到回收站后回列表，再打开是只读 ——
        var doomed = await SeedPostAsync(site, "要删的", ContentStatus.Draft, site.Admin);
        var doomedPath = $"/admin/posts/{doomed}";
        var (trash, trashHeaders) = await FormAsync(site, doomedPath, site.Admin, ("action", "trash"), ("title", "要删的"));
        var trashed = await site.FormAsync(doomedPath, trash, site.Admin, trashHeaders, Ct);
        Redirected(trashed);
        Assert.Equal("/admin/posts", PathOf(trashed.Headers.Location));
        Assert.Equal("已移到回收站。", Flash(trashed).Text);
        Assert.Equal(ContentStatus.Trashed, (await GetAsync(site, doomed)).Status);

        var readOnly = await site.GetAsync(doomedPath, site.Admin, Ct);
        Assert.Contains("在回收站中", readOnly.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"trash\"", readOnly.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 可见性讨论框与类型声明的特性()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：可见性公开、置顶、密码保护与私密 ——
        var id = await SeedPostAsync(site, "可见性试稿", ContentStatus.Published, site.Admin);
        var path = $"/admin/posts/{id}";

        // 「发布」框的可见性（照 WordPress #visibility-radio-select）：三个单选、「公开」下面的置顶、「密码保护」下面的密码框
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Contains("可见性：<strong data-np-misc-label>公开</strong>", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"visibility\" value=\"public\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"visibility\" value=\"password\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"visibility\" value=\"private\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("将此文章置于首页顶端", page.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-edit-password\" name=\"password\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"maxlength=\"{ContentPassword.MaxLength}\"", page.Body, StringComparison.Ordinal);

        // 区块编辑页：可见性与置顶在前端的「状态」弹出层里，页面数据告诉它这个类型支持置顶
        var blocks = EditorData((await site.GetAsync(path + "?editor=block", site.Admin, Ct)).Body);
        Assert.Contains(blocks.GetProperty("type").GetProperty("supports").EnumerateArray(), static s => s.GetString() == "sticky");

        // 从区块编辑器显式切回经典，再用「发布」框设置公开和置顶。
        var classicPath = path + "?editor=classic";
        var (sticky, h1) = await FormAsync(site, classicPath, site.Admin, ("action", "publish"), ("title", "可见性试稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("status", "published"), ("visibility", "public"), ("sticky", "sticky"));
        Redirected(await site.FormAsync(classicPath, sticky, site.Admin, h1, Ct));
        var stuck = await GetAsync(site, id);
        Assert.True(stuck.Sticky);
        Assert.Null(stuck.Password);
        Assert.Equal(ContentStatus.Published, stuck.Status);
        var reopened = await site.GetAsync(path, site.Admin, Ct);
        Assert.Contains("可见性：<strong data-np-misc-label>公开，置顶</strong>", reopened.Body, StringComparison.Ordinal);
        Assert.Matches("name=\"sticky\" value=\"sticky\"[^>]*checked", reopened.Body);

        // 密码保护：存去掉首尾空白的密码，并去掉置顶（同 WordPress _wp_translate_postdata）
        var (locked, h2) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "可见性试稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("status", "published"), ("visibility", "password"), ("password", " 秋天 "), ("sticky", "sticky"));
        Redirected(await site.FormAsync(path, locked, site.Admin, h2, Ct));
        var guarded = await GetAsync(site, id);
        Assert.Equal("秋天", guarded.Password);
        Assert.True(guarded.IsProtected);
        Assert.False(guarded.Sticky);
        var withPassword = await site.GetAsync(path, site.Admin, Ct);
        Assert.Contains("可见性：<strong data-np-misc-label>密码保护</strong>", withPassword.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"password\" value=\"秋天\"", withPassword.Body, StringComparison.Ordinal);
        Assert.Matches("name=\"visibility\" value=\"password\"[^>]*checked", withPassword.Body);

        // 私密：状态变私密、密码清空
        var (hidden, h3) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "可见性试稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("status", "published"), ("visibility", "private"), ("password", "秋天"));
        var saved = await site.FormAsync(path, hidden, site.Admin, h3, Ct);
        Redirected(saved);
        Assert.Equal("已私密发布。", Flash(saved).Text);
        var secret = await GetAsync(site, id);
        Assert.Equal(ContentStatus.Private, secret.Status);
        Assert.Null(secret.Password);
        Assert.Contains("可见性：<strong data-np-misc-label>私密</strong>", (await site.GetAsync(path, site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 密码太长：不保存
        var (tooLong, h4) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "可见性试稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("visibility", "password"), ("password", new string('a', ContentPassword.MaxLength + 1)));
        var rejected = await site.FormAsync(path, tooLong, site.Admin, h4, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains($"密码最多 {ContentPassword.MaxLength} 个字符。", rejected.Body, StringComparison.Ordinal);
        Assert.Equal(ContentStatus.Private, (await GetAsync(site, id)).Status);

        // —— 步骤：讨论框开关评论 ——
        var commentable = await SeedPostAsync(site, "可以评论的稿", ContentStatus.Published, site.Admin);
        var commentablePath = $"/admin/posts/{commentable}";

        // 「讨论」框（照 WordPress #commentstatusdiv）：一个「允许评论」复选框，缺省勾上（站点「讨论」设置允许）；缺省藏起来，「显示选项」里能打开
        var discussion = await site.GetAsync(commentablePath, site.Admin, Ct);
        Assert.Contains("id=\"commentstatusdiv\"", discussion.Body, StringComparison.Ordinal);
        Assert.Contains(">讨论<", discussion.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"commentsPresent\" value=\"1\"", discussion.Body, StringComparison.Ordinal);
        Assert.Matches("name=\"commentsOpen\" value=\"open\"[^>]*checked", discussion.Body);
        Assert.DoesNotContain("pingback", discussion.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("data-np-screen-box=\"commentstatusdiv\"", discussion.Body, StringComparison.Ordinal);

        // 不勾 = 关掉评论
        var (closed, c1) = await FormAsync(site, commentablePath, site.Admin, ("action", "publish"), ("title", "可以评论的稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("status", "published"), ("visibility", "public"), ("commentsPresent", "1"));
        Redirected(await site.FormAsync(commentablePath, closed, site.Admin, c1, Ct));
        Assert.False((await GetAsync(site, commentable)).CommentsOpen);
        var closedPage = await site.GetAsync(commentablePath, site.Admin, Ct);
        Assert.DoesNotMatch("name=\"commentsOpen\" value=\"open\"[^>]*checked", closedPage.Body);

        // 勾上 = 开回来；区块版式侧栏同一个复选框
        var (open, c2) = await FormAsync(site, commentablePath, site.Admin, ("action", "publish"), ("title", "可以评论的稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("status", "published"), ("visibility", "public"), ("commentsPresent", "1"), ("commentsOpen", "open"));
        Redirected(await site.FormAsync(commentablePath, open, site.Admin, c2, Ct));
        Assert.True((await GetAsync(site, commentable)).CommentsOpen);
        var blockDiscussion = EditorData((await site.GetAsync(commentablePath + "?editor=block", site.Admin, Ct)).Body);
        Assert.Contains(blockDiscussion.GetProperty("type").GetProperty("supports").EnumerateArray(), static s => s.GetString() == "comments");
        Assert.Equal(JsonValueKind.Null, blockDiscussion.GetProperty("type").GetProperty("defaultCommentsOpen").ValueKind);
        var blockPostNew = EditorData((await site.GetAsync(NewPath + "?editor=block", site.Admin, Ct)).Body);
        Assert.True(blockPostNew.GetProperty("type").GetProperty("defaultCommentsOpen").GetBoolean());

        // 表单里没有这一组（比如自动保存）：不动它
        var (silent, c3) = await FormAsync(site, commentablePath, site.Admin, ("action", "publish"), ("title", "可以评论的稿"), ("mode", "classic"), ("content", "<p>正文</p>"), ("status", "published"), ("visibility", "public"));
        Redirected(await site.FormAsync(commentablePath, silent, site.Admin, c3, Ct));
        Assert.True((await GetAsync(site, commentable)).CommentsOpen);

        // —— 步骤：页面有讨论框，默认关闭，勾选后可以开启 ——
        const string pagePath = "/admin/pages/new";
        var pageNew = await site.GetAsync(pagePath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, pageNew.StatusCode);
        Assert.Contains("id=\"commentstatusdiv\"", pageNew.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"commentsOpen\" value=\"open\"", pageNew.Body, StringComparison.Ordinal);
        Assert.DoesNotMatch("name=\"commentsOpen\" value=\"open\"[^>]*checked", pageNew.Body);
        var blockPage = EditorData((await site.GetAsync(pagePath + "?editor=block", site.Admin, Ct)).Body);
        Assert.Contains(blockPage.GetProperty("type").GetProperty("supports").EnumerateArray(), static s => s.GetString() == "comments");
        Assert.False(blockPage.GetProperty("type").GetProperty("defaultCommentsOpen").GetBoolean());

        var (contact, contactHeaders) = await FormAsync(site, pagePath, site.Admin, ("action", "publish"), ("title", "联系我们"), ("mode", "text"), ("text", "正文"), ("commentsPresent", "1"), ("commentsOpen", "open"));
        var contactCreated = await site.FormAsync(pagePath, contact, site.Admin, contactHeaders, Ct);
        Redirected(contactCreated);
        var contactPath = PathOf(contactCreated.Headers.Location);
        var contactPage = await GetAsync(site, long.Parse(contactPath.Split('/')[^1], CultureInfo.InvariantCulture));
        Assert.True(contactPage.CommentsOpen);
        var reopenedContact = await site.GetAsync(contactPath + "?editor=classic", site.Admin, Ct);
        Assert.Matches("name=\"commentsOpen\" value=\"open\"[^>]*checked", reopenedContact.Body);

        // —— 步骤：置顶只对声明了置顶的类型生效 ——
        // 页面没有置顶（类型没声明 ContentFeature.Sticky），但有密码保护
        Assert.DoesNotContain("置于首页顶端", pageNew.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"visibility\" value=\"password\"", pageNew.Body, StringComparison.Ordinal);

        var (about, aboutHeaders) = await FormAsync(site, pagePath, site.Admin, ("action", "publish"), ("title", "关于"), ("mode", "text"), ("text", "正文"), ("visibility", "public"), ("sticky", "sticky"));
        var aboutCreated = await site.FormAsync(pagePath, about, site.Admin, aboutHeaders, Ct);
        Redirected(aboutCreated);
        var aboutPage = await GetAsync(site, long.Parse(PathOf(aboutCreated.Headers.Location).Split('/')[^1], CultureInfo.InvariantCulture));
        Assert.False(aboutPage.Sticky);
        Assert.False(aboutPage.CommentsOpen);

        // 站点关闭评论后，新文章的默认值随设置切换。
        await using (var scope = site.Site.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
            var discussionSettings = await options.DiscussionAsync(Ct);
            await options.SaveDiscussionAsync(discussionSettings with { AllowComments = false }, Ct);
        }

        var blockPostClosed = EditorData((await site.GetAsync(NewPath + "?editor=block", site.Admin, Ct)).Body);
        Assert.False(blockPostClosed.GetProperty("type").GetProperty("defaultCommentsOpen").GetBoolean());

        // —— 步骤：只用区块编辑器的类型（样板）：?editor=classic 也是区块编辑器、没有切换；选项字段按显示名出；列表多一列同步状态 ——
        var patternNew = await site.GetAsync("/admin/patterns/new?editor=classic", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, patternNew.StatusCode);
        Assert.Contains("data-np-module=\"@netpress/editor\"", patternNew.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("切换到经典编辑器", patternNew.Body, StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, EditorData(patternNew.Body).GetProperty("type").GetProperty("defaultCommentsOpen").ValueKind);
        Assert.Contains("<option value=\"unsynced\">不同步</option>", patternNew.Body, StringComparison.Ordinal);
        var patterns = await site.GetAsync("/admin/patterns/manage", site.Admin, Ct);
        Assert.Contains("同步状态", patterns.Body, StringComparison.Ordinal);
        Assert.Contains("新建样板", patterns.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 版本冲突自动保存与恢复修订()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：版本冲突弹对话框，覆盖后保存 ——
        var id = await SeedPostAsync(site, "原标题", ContentStatus.Draft, site.Admin);
        var path = $"/admin/posts/{id}?editor=classic";
        var (mine, headers) = await FormAsync(site, path, site.Admin, ("action", "save"), ("title", "我的标题"), ("mode", "text"), ("text", "我的正文"));

        // 别人先改了一版
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var current = (await contents.GetAsync(id, Ct))!;
            var result = await contents.SaveAsync(current.ToDraft() with { Title = "别人的标题", Version = current.Version }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }

        var conflicted = await site.FormAsync(path, mine, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, conflicted.StatusCode);
        Assert.Contains("被改过", conflicted.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"force\" value=\"1\"", conflicted.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"我的标题\"", conflicted.Body, StringComparison.Ordinal);
        Assert.Equal("别人的标题", (await GetAsync(site, id)).Title);

        var (force, headers2) = await FormAsync(site, path, site.Admin, ("action", "save"), ("force", "1"), ("title", "我的标题"), ("mode", "text"), ("text", "我的正文"));
        var overwritten = await site.FormAsync(path, force, site.Admin, headers2, Ct);
        Redirected(overwritten);
        Assert.Equal("我的标题", (await GetAsync(site, id)).Title);

        // —— 步骤：自动保存与恢复修订 ——
        var revised = await SeedPostAsync(site, "第一版", ContentStatus.Draft, site.Admin);
        var revisedPath = $"/admin/posts/{revised}";

        var (autosave, autosaveHeaders) = await FormAsync(site, revisedPath, site.Admin, ("type", "post"), ("id", revised.ToString(CultureInfo.InvariantCulture)), ("title", "自动保存的标题"), ("mode", "text"), ("text", "自动保存的正文"));
        var response = await site.FormAsync(Endpoints.ContentEditEndpoints.AutosavePath, autosave, site.Admin, autosaveHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        long autosaveId;
        using (var json = JsonDocument.Parse(response.Body))
        {
            Assert.Matches("^[0-9]{2}:[0-9]{2}$", json.RootElement.GetProperty("savedAt").GetString());
            autosaveId = json.RootElement.GetProperty("revisionId").GetInt64();
            Assert.True(autosaveId > 0);
            // 状态栏那句照 WordPress：「草稿保存于 下午5:30:12。」
            Assert.Matches("^草稿保存于 (上午|下午)[0-9]{1,2}:[0-9]{2}:[0-9]{2}。$", json.RootElement.GetProperty("message").GetString());
        }

        Assert.Equal("第一版", (await GetAsync(site, revised)).Title);
        var page = await site.GetAsync(revisedPath, site.Admin, Ct);
        // 「修订版本」框（wp_list_post_revisions）：自动保存带「[自动保存]」，日期链到修订对比页；标题下提示有更新的自动保存
        Assert.Contains(" [自动保存]", page.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/posts/{revised}/revisions?revision=", page.Body, StringComparison.Ordinal);
        Assert.Contains("此文章存在比以下修订版本更新的自动保存。", page.Body, StringComparison.Ordinal);
        var blockPath = revisedPath + "?editor=block";
        var ownAutosave = EditorData((await site.GetAsync(blockPath, site.Admin, Ct)).Body).GetProperty("newerAutosave");
        Assert.Equal(autosaveId, ownAutosave.GetProperty("revisionId").GetInt64());
        Assert.Equal(JsonValueKind.Null, EditorData((await site.GetAsync(blockPath, site.Editor, Ct)).Body).GetProperty("newerAutosave").ValueKind);

        // 正式保存第二版，第一版成为修订；恢复回第一版
        var (second, secondHeaders) = await FormAsync(site, revisedPath, site.Admin, ("action", "save"), ("title", "第二版"), ("mode", "text"), ("text", "第二版正文"));
        Redirected(await site.FormAsync(revisedPath, second, site.Admin, secondHeaders, Ct));
        Assert.Equal("第二版", (await GetAsync(site, revised)).Title);

        long revisionId;
        await using (var scope = site.Site.CreateScope())
        {
            var revisions = await scope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(revised, includeAutosaves: false, Ct);
            revisionId = revisions.First(r => r.Title == "第一版").Id;
        }

        var restorePath = revisedPath + "?editor=classic";
        var (restore, restoreHeaders) = await FormAsync(site, restorePath, site.Admin, ("action", $"restore:{revisionId}"));
        var restored = await site.FormAsync(restorePath, restore, site.Admin, restoreHeaders, Ct);
        Redirected(restored);
        Assert.Equal("已恢复到那个版本。", Flash(restored).Text);
        Assert.Equal("第一版", (await GetAsync(site, revised)).Title);

        // 作者不能自动保存别人的内容
        var (forbidden, forbiddenHeaders) = await FormAsync(site, NewPath, site.Author, ("type", "post"), ("id", revised.ToString(CultureInfo.InvariantCulture)), ("title", "偷改"));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(Endpoints.ContentEditEndpoints.AutosavePath, forbidden, site.Author, forbiddenHeaders, Ct)).StatusCode);
    }

    [Fact]
    public async Task 字段经编辑器注册表读写并逐字段报错()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin), typeof(EventsPlugin)], Ct);
        const string path = "/admin/content/event/new";
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("name=\"field.starts_at\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("type=\"datetime-local\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.capacity\"", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-binding-empty", page.Body, StringComparison.Ordinal);

        var (bad, headers) = await FormAsync(site, path, site.Admin, ("action", "save"), ("title", "秋季徒步"), ("mode", "text"), ("text", "集合地点见群公告"), ("field.starts_at", "2027-05-01T09:30"), ("field.capacity", "abc"));
        var rejected = await site.FormAsync(path, bad, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("「名额」要填整数。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"秋季徒步\"", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"2027-05-01T09:30\"", rejected.Body, StringComparison.Ordinal);

        var (good, headers2) = await FormAsync(site, path, site.Admin, ("action", "save"), ("title", "秋季徒步"), ("mode", "text"), ("text", "集合地点见群公告"), ("field.starts_at", "2027-05-01T09:30"), ("field.capacity", "30"), ("field.venue", "山脚集合"), ("field.binding_text", "原绑定文本"));
        var saved = await site.FormAsync(path, good, site.Admin, headers2, Ct);
        Redirected(saved);
        var content = await GetAsync(site, long.Parse(PathOf(saved.Headers.Location).Split('/')[^1], CultureInfo.InvariantCulture));
        Assert.Equal(30, content.Fields["capacity"].GetInt64());
        Assert.StartsWith("2027-05-01T09:30", content.Fields["starts_at"].GetString(), StringComparison.Ordinal);

        var editPath = $"/admin/content/event/{content.Id}?editor=classic";
        var reopened = await site.GetAsync(editPath, site.Admin, Ct);
        Assert.Contains("value=\"2027-05-01T09:30\"", reopened.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"30\"", reopened.Body, StringComparison.Ordinal);

        // —— 步骤：区块编辑页：字段是画布下面的元框（Blazor 渲染的表单），保存前交给后台解析成字段 JSON，同一套校验 ——
        var blockPath = $"/admin/content/event/{content.Id}?editor=block";
        var blockPage = await site.GetAsync(blockPath, site.Admin, Ct);
        Assert.Contains("<form id=\"np-meta-boxes\"", blockPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.capacity\"", blockPage.Body, StringComparison.Ordinal);
        Assert.Equal(Endpoints.ContentEditEndpoints.FieldsPath, EditorData(blockPage.Body).GetProperty("metaBoxes").GetProperty("parseUrl").GetString());
        var id = content.Id.ToString(CultureInfo.InvariantCulture);
        var (wrong, wrongHeaders) = await FormAsync(site, blockPath, site.Admin, ("type", "event"), ("id", id), ("field.starts_at", "2027-06-01T08:00"), ("field.capacity", "abc"));
        var parsedWrong = System.Text.Json.JsonDocument.Parse((await site.FormAsync(Endpoints.ContentEditEndpoints.FieldsPath, wrong, site.Admin, wrongHeaders, Ct)).Body).RootElement;
        Assert.Equal("「名额」要填整数。", parsedWrong.GetProperty("errors").GetProperty("capacity").GetString());
        var (right, rightHeaders) = await FormAsync(site, blockPath, site.Admin, ("type", "event"), ("id", id), ("field.starts_at", "2027-06-01T08:00"), ("field.capacity", "40"));
        var parsedRight = System.Text.Json.JsonDocument.Parse((await site.FormAsync(Endpoints.ContentEditEndpoints.FieldsPath, right, site.Admin, rightHeaders, Ct)).Body).RootElement;
        Assert.Equal(40, parsedRight.GetProperty("fields").GetProperty("capacity").GetInt64());
        Assert.Empty(parsedRight.GetProperty("errors").EnumerateObject());

        // —— 步骤：绑定 setter('') 明确保留空串；普通空表单、空白与省略字段仍沿用原语义 ——
        async Task<JsonElement> ParseFieldsAsync(params (string Name, string Value)[] fields)
        {
            var values = new[] { ("type", "event"), ("id", id) }.Concat(fields).ToArray();
            var (form, formHeaders) = await FormAsync(site, blockPath, site.Admin, values);
            var response = await site.FormAsync(Endpoints.ContentEditEndpoints.FieldsPath, form, site.Admin, formHeaders, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            Assert.Empty(json.RootElement.GetProperty("errors").EnumerateObject());
            return json.RootElement.GetProperty("fields").Clone();
        }

        var explicitEmpty = await ParseFieldsAsync(("field.binding_text", ""), ("field.binding_text.binding-empty", "1"));
        Assert.Equal(JsonValueKind.String, explicitEmpty.GetProperty("binding_text").ValueKind);
        Assert.Equal("", explicitEmpty.GetProperty("binding_text").GetString());
        Assert.Equal("山脚集合", explicitEmpty.GetProperty("venue").GetString());
        foreach (var value in new[] { "", " \t " })
        {
            var ordinaryEmpty = await ParseFieldsAsync(("field.binding_text", value));
            Assert.False(ordinaryEmpty.TryGetProperty("binding_text", out _));
        }

        var whitespace = await ParseFieldsAsync(("field.binding_text", " \t "), ("field.binding_text.binding-empty", "1"));
        Assert.False(whitespace.TryGetProperty("binding_text", out _));
        var unmarked = await ParseFieldsAsync(("field.binding_text", ""), ("field.binding_text.binding-empty", "0"));
        Assert.False(unmarked.TryGetProperty("binding_text", out _));
        var missing = await ParseFieldsAsync(("field.binding_text.binding-empty", "1"));
        Assert.Equal("原绑定文本", missing.GetProperty("binding_text").GetString());
        var lastEmpty = await ParseFieldsAsync(("field.binding_text", "旧值"), ("field.binding_text", ""), ("field.binding_text.binding-empty", "1"));
        Assert.Equal("", lastEmpty.GetProperty("binding_text").GetString());
        var lastText = await ParseFieldsAsync(("field.binding_text", ""), ("field.binding_text", " 新值 "), ("field.binding_text.binding-empty", "1"));
        Assert.Equal("新值", lastText.GetProperty("binding_text").GetString());

        var (emptySave, emptyHeaders) = await FormAsync(site, editPath, site.Admin, ("action", "save"), ("title", content.Title), ("mode", "text"), ("text", "集合地点见群公告"), ("field.binding_text", ""), ("field.binding_text.binding-empty", "1"));
        Redirected(await site.FormAsync(editPath, emptySave, site.Admin, emptyHeaders, Ct));
        var emptyContent = await GetAsync(site, content.Id);
        Assert.Equal(JsonValueKind.String, emptyContent.Fields["binding_text"].ValueKind);
        Assert.Equal("", emptyContent.Fields["binding_text"].GetString());
        Assert.Equal("山脚集合", emptyContent.Fields["venue"].GetString());
        var emptyPage = await site.GetAsync(blockPath, site.Admin, Ct);
        var emptyInput = Regex.Match(emptyPage.Body, "<input[^>]*name=\"field.binding_text\"[^>]*>").Value;
        Assert.Contains("data-np-binding-empty=\"true\"", emptyInput, StringComparison.Ordinal);
        var absentInput = Regex.Match(emptyPage.Body, "<input[^>]*name=\"field.binding_alt\"[^>]*>").Value;
        Assert.NotEmpty(absentInput);
        Assert.DoesNotContain("data-np-binding-empty", absentInput, StringComparison.Ordinal);

        // setter(undefined) 省略真实控件；即使留下孤立标记也不能清掉服务器已有值。
        var (omitSave, omitHeaders) = await FormAsync(site, editPath, site.Admin, ("action", "save"), ("title", content.Title), ("mode", "text"), ("text", "集合地点见群公告"), ("field.venue.binding-empty", "1"));
        Redirected(await site.FormAsync(editPath, omitSave, site.Admin, omitHeaders, Ct));
        var keptContent = await GetAsync(site, content.Id);
        Assert.Equal("", keptContent.Fields["binding_text"].GetString());
        Assert.Equal("山脚集合", keptContent.Fields["venue"].GetString());

        // 同站点注册表：可绑定的文本字段共用空串约定，必填和其它类型没有被标记绕过。
        await using (var scope = site.Site.CreateScope())
        {
            var services = scope.ServiceProvider;
            var editors = services.GetRequiredService<IAdminFieldEditorRegistry>();
            var emptyForm = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>(StringComparer.Ordinal)
            {
                ["field.value"] = "",
                ["field.value.binding-empty"] = "1",
            });
            foreach (var type in new[] { FieldTypes.Text, FieldTypes.Textarea, FieldTypes.RichText })
            {
                var field = new FieldDefinition { Name = "value", Label = "文本", Type = type };
                var parsed = Services.AdminFieldForm.Read([field], emptyForm, services, editors);
                Assert.True(parsed.IsValid);
                Assert.Equal(JsonValueKind.String, parsed.Values["value"].ValueKind);
                Assert.Equal("", parsed.Values["value"].GetString());
                var required = Services.AdminFieldForm.Read([field with { Required = true }], emptyForm, services, editors);
                Assert.False(required.IsValid);
                Assert.Contains("value", required.Errors.Keys);
                Assert.False(required.Values.ContainsKey("value"));
            }

            foreach (var type in new[] { FieldTypes.Email, FieldTypes.Url, FieldTypes.Color, FieldTypes.Integer })
            {
                var field = new FieldDefinition { Name = "value", Label = "其它字段", Type = type };
                var parsed = Services.AdminFieldForm.Read([field], emptyForm, services, editors);
                Assert.True(parsed.IsValid);
                Assert.False(parsed.Values.ContainsKey("value"));
            }

            var overridden = new NetPress.Kernel.Admin.AdminFieldEditorRegistry();
            var textEditor = editors.Find(FieldTypes.Text)!;
            overridden.Add(textEditor with { Read = static _ => AdminFieldValue.Of("插件读值") });
            var overrideResult = Services.AdminFieldForm.Read([new FieldDefinition { Name = "value", Label = "文本", Type = FieldTypes.Text }], emptyForm, services, overridden);
            Assert.Equal("插件读值", overrideResult.Values["value"].GetString());

            // 示例内容类型没有多行字段，直接用同一请求服务渲染既有组件，区分未设置与已存空串。
            await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
            foreach (var value in new JsonElement?[] { null, emptyContent.Fields["binding_text"] })
            {
                var html = await renderer.Dispatcher.InvokeAsync(async () =>
                {
                    var field = new FieldDefinition { Name = "value", Label = "多行文本", Type = FieldTypes.Textarea };
                    var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
                    {
                        ["Field"] = new AdminFieldContext(field, "field.value", "np-field-value", value, null, false),
                    });
                    var rendered = await renderer.RenderComponentAsync<Components.Fields.TextareaFieldEditor>(parameters);
                    return rendered.ToHtmlString();
                });
                Assert.Contains("data-np-binding-text=\"true\"", html, StringComparison.Ordinal);
                Assert.Equal(value is not null, html.Contains("data-np-binding-empty=\"true\"", StringComparison.Ordinal));
            }

            // 多选选项字段（如 seo_robots）：逐项输出唯一 DOM id 并保留统一 name，提交回写正常。
            var robotsField = new FieldDefinition
            {
                Name = "seo_robots",
                Label = "附加机器人指令",
                Type = FieldTypes.Select,
                Settings = JsonSerializer.SerializeToElement(new SelectSettings
                {
                    Options = ["noimageindex", "noarchive", "nosnippet"],
                    Multiple = true,
                }, FieldJsonContext.Default.SelectSettings),
            };
            var robotsValue = JsonSerializer.SerializeToElement(new[] { "noarchive" });
            var choiceHtml = await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Field"] = new AdminFieldContext(robotsField, Services.AdminFieldForm.NameOf(robotsField), Services.AdminFieldForm.IdOf(robotsField), robotsValue, null, false),
                });
                var rendered = await renderer.RenderComponentAsync<Components.Fields.ChoiceFieldEditor>(parameters);
                return rendered.ToHtmlString();
            });
            var choiceIds = IdPattern().Matches(choiceHtml).Select(static m => m.Groups[1].Value).ToList();
            Assert.Empty(choiceIds.GroupBy(static id => id, StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(static g => g.Key));
            Assert.Contains("id=\"np-field-seo-robots-0\"", choiceHtml, StringComparison.Ordinal);
            Assert.Contains("id=\"np-field-seo-robots-1\"", choiceHtml, StringComparison.Ordinal);
            Assert.Contains("id=\"np-field-seo-robots-2\"", choiceHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"field.seo_robots\"", choiceHtml, StringComparison.Ordinal);
            Assert.Equal(3, choiceHtml.Split("name=\"field.seo_robots\"").Length - 1);
            Assert.DoesNotMatch("value=\"noimageindex\"[^>]*checked", choiceHtml);
            Assert.Matches("value=\"noarchive\"[^>]*checked", choiceHtml);
            Assert.DoesNotMatch("value=\"nosnippet\"[^>]*checked", choiceHtml);
            var choiceForm = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>(StringComparer.Ordinal)
            {
                ["field.seo_robots"] = new(["noimageindex", "nosnippet"]),
            });
            var choiceParsed = Services.AdminFieldForm.Read([robotsField], choiceForm, services, editors);
            Assert.True(choiceParsed.IsValid);
            Assert.Equal(["noimageindex", "nosnippet"], choiceParsed.Values["seo_robots"].EnumerateArray().Select(static x => x.GetString()).ToArray());
        }

        // 投稿者不能借它碰别人的内容
        var (stranger, strangerHeaders) = await FormAsync(site, "/admin/content/event/new", site.Contributor, ("type", "event"), ("id", id), ("field.capacity", "1"), ("field.binding_text", ""), ("field.binding_text.binding-empty", "1"));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(Endpoints.ContentEditEndpoints.FieldsPath, stranger, site.Contributor, strangerHeaders, Ct)).StatusCode);
    }

    [Fact]
    public async Task 模板是主题声明的那几项的下拉()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct, AdminSite.ThemesPath, "aurora");
        const string path = "/admin/pages/new";

        // —— 步骤：页面的「页面属性」框是下拉，文章没有这一项 ——
        // aurora 的 theme.json 给 page 声明了 page-no-title，下拉是默认模板 + 无标题页面，不再是文本框
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<select class=\"np-select\" id=\"np-edit-template\" name=\"template\">", page.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"default\" selected>默认模板</option>", page.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"page-no-title\">无标题页面</option>", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"template\" value=", page.Body, StringComparison.Ordinal);

        // 区块编辑页：「模板」行的候选在页面数据里
        var blocks = EditorData((await site.GetAsync(path + "?editor=block", site.Admin, Ct)).Body);
        Assert.Contains(blocks.GetProperty("templates").EnumerateArray(), static t => t.GetProperty("value").GetString() == "page-no-title" && t.GetProperty("label").GetString() == "无标题页面");

        // 文章：主题没给它声明模板，整项不出（同 WordPress get_page_templates() 为空）
        var post = await site.GetAsync(NewPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, post.StatusCode);
        Assert.DoesNotContain("name=\"template\"", post.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-edit-template", post.Body, StringComparison.Ordinal);

        // —— 步骤：不在清单里的名字报 WordPress 的原话，清单里的存下来并选中，「默认模板」= 清空 ——
        var (bad, h1) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "关于"), ("mode", "text"), ("text", "正文"), ("template", "no-such-template"));
        var rejected = await site.FormAsync(path, bad, site.Admin, h1, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("无效的页面模板。", rejected.Body, StringComparison.Ordinal);

        var (good, h2) = await FormAsync(site, path, site.Admin, ("action", "publish"), ("title", "关于"), ("mode", "text"), ("text", "正文"), ("template", "page-no-title"));
        var created = await site.FormAsync(path, good, site.Admin, h2, Ct);
        Redirected(created);
        var id = long.Parse(PathOf(created.Headers.Location).Split('/')[^1], CultureInfo.InvariantCulture);
        Assert.Equal("page-no-title", (await GetAsync(site, id)).Template);
        var editPath = $"/admin/pages/{id}?editor=classic";
        var reopened = await site.GetAsync(editPath, site.Admin, Ct);
        Assert.Contains("<option value=\"page-no-title\" selected>无标题页面</option>", reopened.Body, StringComparison.Ordinal);

        var (cleared, h3) = await FormAsync(site, editPath, site.Admin, ("action", "publish"), ("id", Id(id)), ("title", "关于"), ("mode", "text"), ("text", "正文"), ("template", Services.ContentEditService.DefaultTemplate));
        Redirected(await site.FormAsync(editPath, cleared, site.Admin, h3, Ct));
        Assert.Null((await GetAsync(site, id)).Template);

        // —— 步骤：原来的模板不在清单里也能原样保存 ——
        long legacy;
        await using (var scope = site.Site.CreateScope())
        {
            // 换过主题留下来的模板名（aurora 没有声明它）
            var result = await scope.ServiceProvider.GetRequiredService<IContentStore>()
                .SaveAsync(new ContentDraft("page") { Title = "老页面", Status = ContentStatus.Published, Template = "legacy-page", AuthorId = site.Admin.GetUserId() }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            legacy = result.Content!.Id;
        }

        // 下拉里仍列出它（文字就用那个值）并选中
        var legacyPath = $"/admin/pages/{legacy}";
        var opened = await site.GetAsync(legacyPath, site.Admin, Ct);
        Assert.Contains("<option value=\"legacy-page\" selected>legacy-page</option>", opened.Body, StringComparison.Ordinal);

        var (keep, h4) = await FormAsync(site, legacyPath, site.Admin, ("action", "publish"), ("id", Id(legacy)), ("title", "老页面"), ("mode", "text"), ("text", "正文"), ("template", "legacy-page"));
        Redirected(await site.FormAsync(legacyPath, keep, site.Admin, h4, Ct));
        Assert.Equal("legacy-page", (await GetAsync(site, legacy)).Template);
    }

    [Fact]
    public async Task 经典页面跨页选择父级并在保存标题后保留层级()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct);
        long parentId;
        long childId;
        await using (var scope = site.Site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Contents.AddRange(Enumerable.Range(0, ContentQuery.MaxPageSize).Select(index => new NetPress.Data.Entities.ContentRecord
            {
                Uid = Guid.CreateVersion7(),
                Type = "page",
                Title = $"page-{Id(index)}",
                Slug = $"page-{Id(index)}",
                Status = ContentStatus.Published,
                Locale = "zh-CN",
                Fields = "{}",
                Body = BlockTree.Empty.ToJson(),
            }));
            await db.SaveChangesAsync(Ct);
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            parentId = (await contents.SaveAsync(new ContentDraft("page") { Title = "zz-parent" }, Ct)).Content!.Id;
            childId = (await contents.SaveAsync(new ContentDraft("page") { Title = "zz-child", ParentId = parentId }, Ct)).Content!.Id;
            Assert.False((await contents.SaveAsync(new ContentDraft("page") { Title = "zz-grandchild", ParentId = childId }, Ct)).Vetoed);
        }

        var path = $"/admin/pages/{Id(childId)}?editor=classic";
        var opened = await site.GetAsync(path, site.Admin, Ct);
        Assert.Contains($"<option value=\"{Id(parentId)}\" selected>zz-parent</option>", opened.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("zz-child</option>", opened.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("zz-grandchild</option>", opened.Body, StringComparison.Ordinal);
        var (fields, headers) = await FormAsync(site, path, site.Admin, ("action", "save"), ("id", Id(childId)), ("title", "改过的标题"),
            ("mode", "text"), ("text", ""), ("parentId", Id(parentId)));
        Redirected(await site.FormAsync(path, fields, site.Admin, headers, Ct));
        var updated = await GetAsync(site, childId);
        Assert.Equal("改过的标题", updated.Title);
        Assert.Equal(parentId, updated.ParentId);
    }

    [Fact]
    public async Task 多分类法列表与编辑页单条批量加载与热门回退()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(MultiTaxonomyPlugin)], Ct);
        long regionTie1;
        long regionTie2;
        long regionHigh;
        long categoryId;
        long audioId;
        long dlsiteId;
        long studioId;
        long singleId;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var defaultCategory = await terms.DefaultAsync(PostsPlugin.CategoryTaxonomy, Ct);
            Assert.NotNull(defaultCategory);
            categoryId = defaultCategory!.Id;
            var whisper = (await terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "轻语", Slug = "whisper" }, Ct)).Term!;
            var audio = (await terms.SaveAsync(new TermDraft("tb-media") { Name = "音声", Slug = "audio" }, Ct)).Term!;
            var dlsite = (await terms.SaveAsync(new TermDraft("tb-platform") { Name = "DLsite", Slug = "dlsite" }, Ct)).Term!;
            var studio = (await terms.SaveAsync(new TermDraft("tb-format") { Name = "专门录制", Slug = "studio" }, Ct)).Term!;
            var single = (await terms.SaveAsync(new TermDraft("tb-acquisition") { Name = "单售", Slug = "single" }, Ct)).Term!;
            audioId = audio.Id;
            dlsiteId = dlsite.Id;
            studioId = studio.Id;
            singleId = single.Id;

            var rZero = (await terms.SaveAsync(new TermDraft("tb-region") { Name = "aaa-zero", Slug = "aaa-zero" }, Ct)).Term!;
            var rTieA = (await terms.SaveAsync(new TermDraft("tb-region") { Name = "same", Slug = "same-1" }, Ct)).Term!;
            var rTieB = (await terms.SaveAsync(new TermDraft("tb-region") { Name = "same", Slug = "same-2" }, Ct)).Term!;
            var rTieC = (await terms.SaveAsync(new TermDraft("tb-region") { Name = "alpha-tie", Slug = "alpha-tie" }, Ct)).Term!;
            var rHigh = (await terms.SaveAsync(new TermDraft("tb-region") { Name = "zzz-high", Slug = "zzz-high" }, Ct)).Term!;
            regionTie1 = rTieA.Id;
            regionTie2 = rTieB.Id;
            regionHigh = rHigh.Id;
            // 种一篇管理员可编辑的文章，确保 /admin/posts 进入 QuickEditOptionsAsync 分支并复用同一批预载术语
            var postSaved = await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "多维作品样例",
                Status = ContentStatus.Published,
                AuthorId = site.Admin.GetUserId(),
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
                {
                    [PostsPlugin.TagTaxonomy] = [whisper.Id],
                    ["tb-media"] = [audio.Id],
                    ["tb-platform"] = [dlsite.Id],
                    ["tb-format"] = [studio.Id],
                    ["tb-acquisition"] = [single.Id],
                    ["tb-region"] = [rHigh.Id],
                },
            }, Ct);
            Assert.False(postSaved.Vetoed, string.Join("；", postSaved.Messages));
            await db.Terms.Where(t => t.Id == rZero.Id).ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, 0), Ct);
            await db.Terms.Where(t => t.Id == rTieA.Id || t.Id == rTieB.Id || t.Id == rTieC.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, 5), Ct);
            await db.Terms.Where(t => t.Id == rHigh.Id).ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, 9), Ct);
        }

        // —— 步骤 1：7 个分类法挂载到 post 且存在可编辑行（命中 QuickEditOptionsAsync）时，/admin/posts 仅发 1 条 terms 候选项查询 ——
        var listTermSql = new List<string>();
        Testing.TestResponse listResponse;
        using (new AdminSqlObserver(sql =>
        {
            if (sql.Contains("terms", StringComparison.OrdinalIgnoreCase) && !sql.Contains("content_terms", StringComparison.OrdinalIgnoreCase))
            {
                listTermSql.Add(sql);
            }
        }))
        {
            listResponse = await site.GetAsync("/admin/posts", site.Admin, Ct);
        }

        Assert.Equal(StatusCodes.Status200OK, listResponse.StatusCode);
        Assert.Single(listTermSql);
        Assert.Contains("UNION ALL", listTermSql[0], StringComparison.OrdinalIgnoreCase);
        foreach (var taxonomy in new[] { "category", "tb-media", "tb-region", "tb-platform", "tb-format", "tb-acquisition" })
        {
            Assert.Contains($"id=\"np-filter-{taxonomy}\"", listResponse.Body, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("id=\"np-filter-tag\"", listResponse.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-more-filters-btn\"", listResponse.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-more-filters\"", listResponse.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("轻语</option>", listResponse.Body, StringComparison.Ordinal);
        Assert.Contains("音声</option>", listResponse.Body, StringComparison.Ordinal);
        Assert.Contains("DLsite</option>", listResponse.Body, StringComparison.Ordinal);
        // 仅在快速编辑模板（不含批量编辑模板）内按全部 6 个分层分类法核对实际预载术语的复选框控件
        var inlineMatch = Regex.Match(listResponse.Body, "<template data-np-inline-template>(.*?)</template>", RegexOptions.Singleline);
        Assert.True(inlineMatch.Success, "列表页应渲染快速编辑模板");
        var inlineHtml = inlineMatch.Groups[1].Value;
        foreach (var (taxonomy, expectedId) in new[] { (PostsPlugin.CategoryTaxonomy, categoryId), ("tb-media", audioId), ("tb-region", regionHigh), ("tb-platform", dlsiteId), ("tb-format", studioId), ("tb-acquisition", singleId) })
        {
            var checklistMatch = Regex.Match(inlineHtml, $"data-np-inline-terms=\"{Regex.Escape(taxonomy)}\"[^>]*>(.*?)</ul>", RegexOptions.Singleline);
            Assert.True(checklistMatch.Success, $"快速编辑模板缺少分类法 {taxonomy} 的复选清单");
            Assert.Contains($"<input type=\"checkbox\" name=\"terms.{taxonomy}\" value=\"{Id(expectedId)}\"", checklistMatch.Groups[1].Value, StringComparison.Ordinal);
        }

        // —— 步骤 2：编辑页 6 个分层分类法走 1 条批量查询，完整页内存稳定排序算热门 Top 10（按独立表名捕获全部引用 terms 的 SQL，含任何意外的 content_terms 联查） ——
        static (int Batch, int Popular, int Count, int DefaultLookup, int Other) ClassifyTermSql(IEnumerable<string> statements)
        {
            int batch = 0, popular = 0, count = 0, defaultLookup = 0, other = 0;
            foreach (var sql in statements)
            {
                if (sql.Contains("content_terms", StringComparison.OrdinalIgnoreCase))
                {
                    other++;
                }
                else if (sql.Contains("UNION ALL", StringComparison.OrdinalIgnoreCase))
                {
                    batch++;
                }
                else if (Regex.IsMatch(sql, @"ORDER\s+BY\s+[^,]*count\W+DESC", RegexOptions.IgnoreCase))
                {
                    popular++;
                }
                else if (Regex.IsMatch(sql, @"SELECT\s+COUNT\s*\(", RegexOptions.IgnoreCase))
                {
                    count++;
                }
                else if (Regex.IsMatch(sql, @"WHERE\s+[^,]*""?id""?\s*=", RegexOptions.IgnoreCase))
                {
                    defaultLookup++;
                }
                else
                {
                    other++;
                }
            }

            return (batch, popular, count, defaultLookup, other);
        }

        static bool ReferencesTermTables(string sql) =>
            sql.Contains("content_terms", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(sql, @"(?:FROM|JOIN)\s+[""`\[]?terms[""`\]]?(?:\s|$)", RegexOptions.IgnoreCase);

        await using (var scope = site.Site.CreateScope())
        {
            var types = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
            var editor = scope.ServiceProvider.GetRequiredService<Services.ContentEditService>();
            var termSql = new List<string>();
            Services.ContentEditModel? model;
            using (new AdminSqlObserver(sql =>
            {
                if (ReferencesTermTables(sql))
                {
                    termSql.Add(sql);
                }
            }))
            {
                model = await editor.LoadAsync(types.Get("post"), id: null, site.Admin, cancellationToken: Ct);
            }

            Assert.NotNull(model);
            var (batch, popular, count, defaultLookup, other) = ClassifyTermSql(termSql);
            Assert.Equal(1, batch);
            Assert.Equal(0, popular);
            Assert.Equal(0, count);
            Assert.True(defaultLookup <= 1);
            Assert.Equal(0, other);
            var regionPanel = model!.Taxonomies.Single(static t => t.Taxonomy.Name == "tb-region");
            // 热门排除 count=0；按 count DESC，同计数保留数据库 (Name ASC, Id ASC)：alpha-tie → same-1 → same-2
            Assert.Equal(new[] { "zzz-high", "alpha-tie", "same-1", "same-2" }, regionPanel.Popular.Select(static t => t.Slug));
            Assert.Equal(regionHigh, regionPanel.Popular[0].Id);
            Assert.Equal(regionTie1, regionPanel.Popular[2].Id);
            Assert.Equal(regionTie2, regionPanel.Popular[3].Id);
        }

        // —— 步骤 3：某分层分类法超过 MaxPageSize（1000）且最热门词落在名称首页之外时，仅该分类法回退查库拿热门 Top 10 ——
        await using (var scope = site.Site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Terms.AddRange(Enumerable.Range(0, TermQuery.MaxPageSize).Select(index => new NetPress.Data.Entities.TermRecord
            {
                Uid = Guid.CreateVersion7(),
                Taxonomy = "tb-media",
                Name = $"m-{index:D4}",
                Slug = $"m-{index:D4}",
                Fields = "{}",
                Count = 1,
            }));
            db.Terms.Add(new NetPress.Data.Entities.TermRecord
            {
                Uid = Guid.CreateVersion7(),
                Taxonomy = "tb-media",
                Name = "zz-super-hot",
                Slug = "zz-super-hot",
                Fields = "{}",
                Count = 999,
            });
            await db.SaveChangesAsync(Ct);

            var types = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
            var editor = scope.ServiceProvider.GetRequiredService<Services.ContentEditService>();
            var termSql = new List<string>();
            Services.ContentEditModel? model;
            using (new AdminSqlObserver(sql =>
            {
                if (ReferencesTermTables(sql))
                {
                    termSql.Add(sql);
                }
            }))
            {
                model = await editor.LoadAsync(types.Get("post"), id: null, site.Admin, cancellationToken: Ct);
            }

            Assert.NotNull(model);
            var (batch, popular, count, defaultLookup, other) = ClassifyTermSql(termSql);
            Assert.Equal(1, batch);
            // 仅截断的 tb-media 回退 QueryAsync(PageSize=10, CountDescending)，满 10 条附带 1 条 COUNT(*)，其余 5 个分层分类法不发额外 SQL
            Assert.Equal(1, popular);
            Assert.Equal(1, count);
            Assert.True(defaultLookup <= 1);
            Assert.Equal(0, other);
            var mediaPanel = model!.Taxonomies.Single(static t => t.Taxonomy.Name == "tb-media");
            Assert.Equal(TermQuery.MaxPageSize, mediaPanel.Tree.Count);
            Assert.Equal("zz-super-hot", mediaPanel.Popular[0].Slug);
            Assert.Equal(10, mediaPanel.Popular.Count);
        }
    }

    private sealed class MultiTaxonomyPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Taxonomies.Add("tb-media", t => t.Label("作品媒介").Hierarchical().Public("tb-media").For("post"));
            shell.Taxonomies.Add("tb-region", t => t.Label("创作地区").Hierarchical().Public("tb-region").For("post"));
            shell.Taxonomies.Add("tb-platform", t => t.Label("来源平台").Hierarchical().Public("tb-platform").For("post"));
            shell.Taxonomies.Add("tb-format", t => t.Label("录制形式").Hierarchical().Public("tb-format").For("post"));
            shell.Taxonomies.Add("tb-acquisition", t => t.Label("获取方式").Hierarchical().Public("tb-acquisition").For("post"));
        }
    }

    private sealed class AdminSqlObserver : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<Action<string>?> Current = new();
        private readonly Action<string>? _previous;
        private readonly List<IDisposable> _subscriptions = [];

        public AdminSqlObserver(Action<string> onCommand)
        {
            _previous = Current.Value;
            Current.Value = onCommand;
            _subscriptions.Add(System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(this));
        }

        public void OnNext(System.Diagnostics.DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name)
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuting.Name
                && value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data
                && Current.Value is { } callback)
            {
                callback(data.Command.CommandText);
            }
        }

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }

        public void Dispose()
        {
            Current.Value = _previous;
            foreach (var subscription in _subscriptions)
            {
                subscription.Dispose();
            }
        }
    }

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task<long> SeedPostAsync(AdminSite site, string title, string status, System.Security.Claims.ClaimsPrincipal author, BlockTree? body = null)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var gear = await terms.FindAsync(PostsPlugin.CategoryTaxonomy, "gear", Ct) ?? (await terms.SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "装备", Slug = "gear" }, Ct)).Term!;
        var result = await contents.SaveAsync(
            new ContentDraft("post")
            {
                Title = title,
                Status = status,
                AuthorId = author.GetUserId(),
                Body = body ?? BlockTree.Empty,
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { [PostsPlugin.CategoryTaxonomy] = [gear.Id] },
            },
            Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }

    private static async Task<Content> GetAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct))!;
    }

    /// <summary>打开页面拿防伪令牌与表单处理器名，拼成要 POST 的字段与请求头。</summary>
    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(AdminSite site, string path, System.Security.Claims.ClaimsPrincipal user, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token) };
        if (handler.Length > 0)
        {
            list.Add(new KeyValuePair<string, string>("_handler", handler));
        }

        if (fields.All(static f => f.Name != "version") && VersionPattern().Match(page.Body) is { Success: true } version)
        {
            list.Add(new KeyValuePair<string, string>("version", version.Groups[1].Value));
        }

        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    /// <summary>区块编辑页的页面数据（script#np-editor-data 里的 JSON）。</summary>
    private static System.Text.Json.JsonElement EditorData(string html)
    {
        var match = EditorDataPattern().Match(html);
        Assert.True(match.Success, "页面上没有 np-editor-data");
        return System.Text.Json.JsonDocument.Parse(match.Groups[1].Value).RootElement.Clone();
    }

    /// <summary>Location 头的路径部分（Blazor 的跳转给绝对地址）。</summary>
    private static string PathOf(Microsoft.Extensions.Primitives.StringValues location) =>
        Uri.TryCreate(location.ToString(), UriKind.Absolute, out var uri) ? uri.AbsolutePath : location.ToString().Split('?')[0];

    /// <summary>断言是 302；不是就把页面上的错误汇总 / 冲突文字带进失败信息。</summary>
    private static void Redirected(Testing.TestResponse response)
    {
        if (response.StatusCode == StatusCodes.Status302Found)
        {
            return;
        }

        var summary = Regex.Match(response.Body, "<ul class=\"np-error-summary__list\">(.*?)</ul>", RegexOptions.Singleline).Groups[1].Value;
        var conflict = response.Body.Contains("被改过", StringComparison.Ordinal) ? "［冲突对话框］" : "";
        Assert.Fail($"期望 302，实际 {response.StatusCode}：{conflict}{Regex.Replace(summary, "<[^>]+>", " ").Trim()}");
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex("name=\"version\" value=\"([0-9]+)\"")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex EditorDataPattern();

    [GeneratedRegex("\\bid=\"([^\"]+)\"")]
    private static partial Regex IdPattern();
}
