using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>修订对比页（35 P06 / E8，38 第 9 周）一条场景：外壳 + 修订列表 JSON + JS 应用页挂载点与兜底列表 → 编辑页与冲突对话框链过来 → 能力与 404。</summary>
public sealed partial class ContentRevisionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 修订页编辑页入口与能力()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：修订页给脚本修订列表与挂载点并留兜底列表 ——
        var id = await SeedPostAsync(site, "第一版", site.Admin);
        await SaveAgainAsync(site, id, "第二版", site.Editor.GetUserId());
        await SaveAgainAsync(site, id, "第三版", site.Admin.GetUserId());

        var page = await site.GetAsync($"/admin/content/post/{id}/revisions", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        // 照 WordPress revision.php：「比较《标题》的修订版本」，标题链到编辑页；下面「← 转到编辑器」
        Assert.Contains($"比较《<a href=\"/admin/content/post/{id}\">第三版</a>》的修订版本", page.Body, StringComparison.Ordinal);
        Assert.Contains("转到编辑器", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-restored=\"文章已还原到在 {date} 的版本。\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-mount=\"module\" data-np-module=\"@netpress/editor/revisions\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-style=\"/_content/NetPress.Admin/editor/revisions.css?v=", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-content-type=\"post\" data-np-content-id=\"{id}\" data-np-edit-url=\"/admin/content/post/{id}\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-ctx nonce=\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/post/{id}\"", page.Body, StringComparison.Ordinal);

        // 修订列表 JSON：当前版本 + 两条正式修订（新的在前），驼峰字段，带作者名与看页面的人
        var json = Regex.Match(page.Body, "<script type=\"application/json\" data-np-revisions[^>]*>(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
        Assert.NotEmpty(json);
        using (var document = JsonDocument.Parse(json))
        {
            var current = document.RootElement.GetProperty("current");
            Assert.Equal("第三版", current.GetProperty("title").GetString());
            Assert.Equal(site.Admin.GetUserId(), current.GetProperty("userId").GetInt64());
            Assert.Equal((await GetAsync(site, id)).Version, current.GetProperty("version").GetInt32());
            // 每次保存都留一条修订：新的在前，最早那条是第一版
            var revisions = document.RootElement.GetProperty("revisions").EnumerateArray().ToList();
            Assert.True(revisions.Count >= 2, $"修订只有 {revisions.Count} 条");
            var titles = revisions.Select(static r => r.GetProperty("title").GetString()).ToList();
            Assert.Contains("第一版", titles);
            Assert.Contains("第二版", titles);
            Assert.Equal("第一版", titles[^1]);
            var stamps = revisions.Select(static r => r.GetProperty("createdAt").GetDateTimeOffset()).ToList();
            Assert.Equal(stamps.OrderByDescending(static s => s).ToList(), stamps);
            Assert.Equal("manual", revisions[0].GetProperty("kind").GetString());
            // 最新那条是这次保存留下的快照（与当前相同），缺省不拿它来对比；更早的不是
            Assert.True(revisions[0].GetProperty("isCurrent").GetBoolean());
            Assert.False(revisions[^1].GetProperty("isCurrent").GetBoolean());
            Assert.Equal("修订", revisions[0].GetProperty("kindLabel").GetString());
            Assert.True(revisions[0].GetProperty("id").GetInt64() > 0);
            Assert.Equal("admin显示名", revisions[0].GetProperty("author").GetString());
            Assert.Equal("editor显示名", revisions.Single(r => r.GetProperty("title").GetString() == "第二版").GetProperty("author").GetString());
            Assert.False(string.IsNullOrEmpty(revisions[0].GetProperty("at").GetString()));
            // 作者卡片上的「N 分 前」与「2026年10月25日 @ 17:20」，恢复提示里的「2026年10月25日 17:20:36」
            Assert.EndsWith(" 前", revisions[0].GetProperty("ago").GetString(), StringComparison.Ordinal);
            Assert.Matches("^[0-9]{4}年[0-9]{1,2}月[0-9]{1,2}日 @ [0-9]{2}:[0-9]{2}$", revisions[0].GetProperty("dateShort").GetString());
            Assert.Matches("^[0-9]{4}年[0-9]{1,2}月[0-9]{1,2}日 [0-9]{2}:[0-9]{2}:[0-9]{2}$", revisions[0].GetProperty("revisionDate").GetString());
            Assert.EndsWith(" 前", current.GetProperty("ago").GetString(), StringComparison.Ordinal);
        }

        // 没有脚本时的兜底列表
        Assert.Contains("pg-revisions__nojs", page.Body, StringComparison.Ordinal);
        Assert.Contains("修订 · ", page.Body, StringComparison.Ordinal);
        Assert.Contains("第一版", page.Body, StringComparison.Ordinal);

        // —— 步骤：编辑页与冲突对话框链到对比页 ——
        var linked = await SeedPostAsync(site, "原标题", site.Admin);
        var path = $"/admin/content/post/{linked}";
        await SaveAgainAsync(site, linked, "改过一次");

        // 区块编辑页：修订页地址在页面数据里（前端「文章」标签的「修订」行用它）；经典编辑器：「发布」框里「修订版本：N 浏览」
        var edit = await site.GetAsync(path + "?editor=block", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, edit.StatusCode);
        var editorData = JsonDocument.Parse(EditorDataPattern().Match(edit.Body).Groups[1].Value).RootElement;
        Assert.Equal("/admin/content/post/{id}/revisions", editorData.GetProperty("urls").GetProperty("revisions").GetString());
        Assert.Equal(linked, editorData.GetProperty("contentId").GetInt64());
        var classic = await site.GetAsync(path + "?editor=classic", site.Admin, Ct);
        Assert.Matches($"修订版本：<strong>[0-9]+</strong></span>\\s*<a href=\"/admin/content/post/{linked}/revisions\">浏览</a>", classic.Body);
        // 编辑器拿到内容类型与 ID（自动保存与服务端预览的上下文）
        Assert.Contains($"data-np-content-type=\"post\" data-np-content-id=\"{linked}\"", edit.Body, StringComparison.Ordinal);

        // 冲突：我拿着旧版本号保存，别人先改了 → 对话框里有「对比两个版本」，指向 ?compare=mine
        var classicPath = path + "?editor=classic";
        var (mine, headers) = await FormAsync(site, classicPath, site.Admin, ("action", "save"), ("title", "我的标题"), ("mode", "text"), ("text", "我的正文"));
        await SaveAgainAsync(site, linked, "别人的标题");
        var conflicted = await site.FormAsync(classicPath, mine, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, conflicted.StatusCode);
        Assert.Contains("被改过", conflicted.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/post/{linked}/revisions?compare=mine\"", conflicted.Body, StringComparison.Ordinal);
        Assert.Contains("对比两个版本", conflicted.Body, StringComparison.Ordinal);

        // —— 步骤：没有权限的人看不了，不存在的是 404 ——
        var editors = await SeedPostAsync(site, "编辑的稿", site.Editor);
        var editorsPath = $"/admin/content/post/{editors}/revisions";

        var others = await site.GetAsync(editorsPath, site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, others.StatusCode);
        Assert.Contains("没有权限", others.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-revisions", others.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(editorsPath, site.Subscriber, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(editorsPath, null, Ct)).StatusCode);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/content/post/987654/revisions", site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync($"/admin/content/nope/{editors}/revisions", site.Admin, Ct)).StatusCode);
    }

    private static async Task<long> SeedPostAsync(AdminSite site, string title, System.Security.Claims.ClaimsPrincipal author)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var result = await contents.SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Draft, AuthorId = author.GetUserId() }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }

    private static async Task<Content> GetAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct))!;
    }

    /// <summary>再存一版（上一版成为修订）。</summary>
    private static async Task SaveAgainAsync(AdminSite site, long id, string title, long? authorId = null)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var current = (await contents.GetAsync(id, Ct))!;
        var result = await contents.SaveAsync(current.ToDraft() with { Title = title, Version = current.Version, AuthorId = authorId ?? current.AuthorId }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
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

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex("<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex EditorDataPattern();

    [GeneratedRegex("name=\"version\"[^>]*value=\"([0-9]+)\"")]
    private static partial Regex VersionPattern();
}
