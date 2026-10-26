using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Audit;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Themes;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>
/// 主题包的后台（第 5 周，照 WordPress themes.php / theme-install.php / update.php）：主题页的「安装主题」按钮与虚线卡、作者行、「删除」只给能删的主题、
/// 「损坏的主题」、主题更新的菜单计数与提示、启用被主题要求挡住时的提示；安装页的上传区、上传结果、已安装时的比较表与替换 / 取消、
/// 不可变部署；动作端点的 Ajax 删除与更新；上传端点放开的请求体上限；审计记录。
/// </summary>
public sealed partial class ThemeInstallTests
{
    private const string AddPath = "/admin/themes/add";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 主题页_能装时出安装主题与虚线卡_作者行_损坏的主题不进网格()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        var html = (await site.GetAsync("/admin/themes", site.Admin, Ct)).Body;

        // 标题旁的「安装主题」与网格末尾的虚线卡都去安装页
        Assert.Contains("href=\"/admin/themes/add\"", html, StringComparison.Ordinal);
        Assert.Contains(">安装主题</a>", html, StringComparison.Ordinal);
        Assert.Contains("pg-theme pg-theme--add", html, StringComparison.Ordinal);

        // 作者行（有作者主页时是链接）；没写作者的仍显示主题 ID
        Assert.Contains("作者：<a href=\"https://example.com/ink\" rel=\"noopener noreferrer\">墨水工作室</a>", html, StringComparison.Ordinal);
        Assert.Contains("主题 ID：<code>paper</code>", html, StringComparison.Ordinal);

        // 父主题缺失的主题：不进网格，列在「损坏的主题」里；随部署的不给删
        Assert.DoesNotContain("data-np-theme=\"orphan\"", html, StringComparison.Ordinal);
        Assert.Contains("<h3>损坏的主题</h3>", html, StringComparison.Ordinal);
        Assert.Contains("下列主题已安装但不完整。", html, StringComparison.Ordinal);
        Assert.Contains("缺失父级主题。请安装「nope」父级主题。", html, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"delete:orphan\"", html, StringComparison.Ordinal);

        // 都是随部署的主题：没有一个能删
        Assert.DoesNotContain("data-np-theme-delete", html, StringComparison.Ordinal);

        // 「删除」「立即更新」借的隐藏表单
        Assert.Contains("id=\"np-theme-actions\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 不可变部署时没有安装入口_安装页只出提示_提交是403()
    {
        await using var site = await ThemeSite.CreateAsync(Ct, runtimeInstall: false);
        var list = (await site.GetAsync("/admin/themes", site.Admin, Ct)).Body;
        Assert.DoesNotContain("href=\"/admin/themes/add\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-theme--add", list, StringComparison.Ordinal);

        var page = await site.GetAsync(AddPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("不可变部署模式。", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"file\"", page.Body, StringComparison.Ordinal);

        var (fields, headers) = await FormAsync(site, "upload");
        var posted = await site.MultipartAsync(AddPath, [("themezip", "lumen.zip", ThemeSite.Theme("lumen"), "application/zip")], fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, posted.StatusCode);
        Assert.Null(site.Find("lumen"));
    }

    [Fact]
    public async Task 安装页_上传主题开关与上传区_菜单仍点亮主题_没有权限403()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        var page = await site.GetAsync(AddPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Contains("<h1 class=\"np-h1\">安装主题</h1>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-upload-toggle=\"np-theme-upload\"", html, StringComparison.Ordinal);
        Assert.Contains(">上传主题</a>", html, StringComparison.Ordinal);
        Assert.Contains("如果您有 .zip 格式的主题，可以在这里通过上传的方式安装。", html, StringComparison.Ordinal);
        Assert.Contains("<label class=\"np-sr\" for=\"themezip\">主题压缩文件</label>", html, StringComparison.Ordinal);
        Assert.Contains("accept=\".zip,.nupkg\"", html, StringComparison.Ordinal);
        Assert.Contains("立即安装", html, StringComparison.Ordinal);
        Assert.Contains("name=\"_handler\" value=\"upload\"", html, StringComparison.Ordinal);
        // 没配主题源：上传区直接展开（下面没有浏览）
        Assert.Contains("id=\"np-theme-upload\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("搜索主题", html, StringComparison.Ordinal);
        // 不是菜单项：侧栏点亮的是「外观 → 主题」
        Assert.Contains("class=\"is-current\" data-np-nav=\"themes\"", html, StringComparison.Ordinal);

        var editor = await site.GetAsync(AddPath, site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, editor.StatusCode);
    }

    [Fact]
    public async Task 上传新主题_结果页一步一行_给实时预览启用与转到主题页_写审计()
    {
        await using var site = await ThemeSite.CreateAsync(Ct, audit: true);
        var (fields, headers) = await FormAsync(site, "upload");
        var posted = await site.MultipartAsync(AddPath, [("themezip", "lumen.zip", ThemeSite.Theme("lumen", prefix: "lumen/"), "application/zip")], fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        var html = posted.Body;
        Assert.Contains("正在安装您上传的主题：lumen.zip", html, StringComparison.Ordinal);
        Assert.Contains("<p>正在解压缩安装包…</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p>正在安装主题…</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p>主题安装成功。</p>", html, StringComparison.Ordinal);
        Assert.Contains("value=\"preview:lumen\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"activate:lumen\"", html, StringComparison.Ordinal);
        Assert.Contains("转到「主题」页面", html, StringComparison.Ordinal);
        Assert.Equal("1.0.0", site.Find("lumen")?.Version);

        // 主题页：装上的主题出卡片，浮层里有「删除」与确认语；当前主题没有
        var list = (await site.GetAsync("/admin/themes?theme=lumen", site.Admin, Ct)).Body;
        Assert.Contains("data-np-theme=\"lumen\"", list, StringComparison.Ordinal);
        Assert.Contains("data-np-theme-delete=\"lumen\"", list, StringComparison.Ordinal);
        Assert.Contains("value=\"delete:lumen\"", list, StringComparison.Ordinal);
        var confirm = System.Net.WebUtility.HtmlDecode(ConfirmPattern().Match(list).Groups[1].Value);
        Assert.Equal("您确认删除此主题吗？\n\n点击「取消」放弃，点击「确定」删除。", confirm);
        Assert.DoesNotContain("data-np-theme-delete=\"ink\"", list, StringComparison.Ordinal);

        var entries = await site.AuditAsync(Ct);
        Assert.Contains(entries, static e => e.Action == AuditActions.Install && e.ObjectType == AuditObjectTypes.Theme && e.ObjectId == "lumen" && e.Summary.Contains("上传 lumen.zip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 没选文件或扩展名不对_照WordPress报错不装()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        var (fields, headers) = await FormAsync(site, "upload");
        var empty = await site.MultipartAsync(AddPath, [], fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("请选择一个文件", empty.Body, StringComparison.Ordinal);

        var (again, againHeaders) = await FormAsync(site, "upload");
        var wrong = await site.MultipartAsync(AddPath, [("themezip", "lumen.tar", ThemeSite.Theme("lumen"), "application/x-tar")], again, site.Admin, againHeaders, Ct);
        Assert.Contains("只能上传 .zip 或 .nupkg 压缩文件。", wrong.Body, StringComparison.Ordinal);
        Assert.Contains("返回「主题安装器」页面", wrong.Body, StringComparison.Ordinal);
        Assert.Null(site.Find("lumen"));
    }

    [Fact]
    public async Task 同ID再上传_出比较表_替换后升级成功()
    {
        await using var site = await ThemeSite.CreateAsync(Ct, audit: true);
        await site.InstallAsync(ThemeSite.Theme("lumen", "1.0.0", author: "甲"));

        var (fields, headers) = await FormAsync(site, "upload");
        var posted = await site.MultipartAsync(AddPath, [("themezip", "lumen-1.1.zip", ThemeSite.Theme("lumen", "1.1.0", author: "乙"), "application/zip")], fields, site.Admin, headers, Ct);
        var html = posted.Body;
        Assert.Contains("<p class=\"pg-theme-install__error\">目标目录已存在。</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("主题安装失败。", html, StringComparison.Ordinal);
        Assert.Contains("该主题已安装。", html, StringComparison.Ordinal);
        Assert.Contains("<tr><th></th><th>已安装</th><th>主题已上传</th></tr>", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"pg-theme-install__label\">版本</td>\n                <td>1.0.0</td>\n                <td>1.1.0</td>", html, StringComparison.Ordinal);
        // 作者不同：右列标红；名称相同不标
        Assert.Contains("<td class=\"pg-theme-install__label\">作者</td>\n                <td>甲</td>\n                <td class=\"is-warning\">乙</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"pg-theme-install__label\">所需的 NetPress 版本</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"pg-theme-install__label\">程序集</td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">父主题</td>", html, StringComparison.Ordinal);   // 两边都没有父主题：不出这一行
        Assert.Contains("您正在升级一款主题。请确保事先备份您的数据库和文件。", html, StringComparison.Ordinal);
        Assert.Contains("使用上传的版本替换已安装版本", html, StringComparison.Ordinal);
        Assert.Contains("取消并返回", html, StringComparison.Ordinal);
        Assert.Contains("原上传文件已过期。请返回并重新上传该文件。", html, StringComparison.Ordinal);
        Assert.Contains("data-np-upload-expires=\"7140000\"", html, StringComparison.Ordinal);
        var pending = PendingPattern().Match(html).Groups[1].Value;
        Assert.Matches("^[0-9a-f]{32}$", pending);
        Assert.Equal("1.0.0", site.Find("lumen")?.Version);   // 还没换

        var (replace, replaceHeaders) = await FormAsync(site, "replace", ("pending", pending), ("file", "lumen-1.1.zip"));
        var replaced = await site.FormAsync(AddPath, replace, site.Admin, replaceHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, replaced.StatusCode);
        Assert.Contains("正在安装您上传的主题：lumen-1.1.zip", replaced.Body, StringComparison.Ordinal);
        Assert.Contains("<p>正在升级主题…</p>", replaced.Body, StringComparison.Ordinal);
        Assert.Contains("<p>正在移除主题的旧版本…</p>", replaced.Body, StringComparison.Ordinal);
        Assert.Contains("<p>主题升级成功。</p>", replaced.Body, StringComparison.Ordinal);
        Assert.Equal("1.1.0", site.Find("lumen")?.Version);

        var entries = await site.AuditAsync(Ct);
        Assert.Contains(entries, static e => e.Action == AuditActions.Update && e.ObjectId == "lumen" && e.Summary.StartsWith("升级：1.0.0 → 1.1.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 降级时版本格标红_取消并返回丢掉暂存_再替换就过期()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        await site.InstallAsync(ThemeSite.Theme("lumen", "1.1.0"));

        var (fields, headers) = await FormAsync(site, "upload");
        var html = (await site.MultipartAsync(AddPath, [("themezip", "old.zip", ThemeSite.Theme("lumen", "1.0.0"), "application/zip")], fields, site.Admin, headers, Ct)).Body;
        Assert.Contains("<td>1.1.0</td>\n                <td class=\"is-warning\">1.0.0</td>", html, StringComparison.Ordinal);
        Assert.Contains("您正在上传已安装主题的旧版本。您可以继续安装旧版本，但请务必先备份您的数据库和文件。", html, StringComparison.Ordinal);
        Assert.Contains("data-np-long=\"正在降级主题…\"", html, StringComparison.Ordinal);
        var pending = PendingPattern().Match(html).Groups[1].Value;

        var (discard, discardHeaders) = await FormAsync(site, "discard", ("pending", pending));
        var discarded = await site.FormAsync(AddPath, discard, site.Admin, discardHeaders, Ct);
        Assert.Equal(StatusCodes.Status302Found, discarded.StatusCode);
        Assert.EndsWith(AddPath, discarded.Headers.Location.ToString(), StringComparison.Ordinal);

        var (replace, replaceHeaders) = await FormAsync(site, "replace", ("pending", pending), ("file", "old.zip"));
        var expired = (await site.FormAsync(AddPath, replace, site.Admin, replaceHeaders, Ct)).Body;
        Assert.Contains("<p class=\"pg-theme-install__error\">原上传文件已过期。请返回并重新上传该文件。</p>", expired, StringComparison.Ordinal);
        Assert.Equal("1.1.0", site.Find("lumen")?.Version);
    }

    [Fact]
    public async Task 新包要求的NetPress版本不满足_列原因不给替换按钮()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        await site.InstallAsync(ThemeSite.Theme("lumen", "1.0.0"));

        var (fields, headers) = await FormAsync(site, "upload");
        var html = (await site.MultipartAsync(AddPath, [("themezip", "next.zip", ThemeSite.Theme("lumen", "2.0.0", extra: ", \"requires\": { \"netpress\": \">=99.0.0\" }"), "application/zip")], fields, site.Admin, headers, Ct)).Body;
        Assert.Contains("该主题已安装。", html, StringComparison.Ordinal);
        Assert.Contains("主题无法更新，原因如下：", html, StringComparison.Ordinal);
        Assert.Contains("但是该上传主题要求版本为 &gt;=99.0.0。", html, StringComparison.Ordinal);
        Assert.DoesNotContain("使用上传的版本替换已安装版本", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"pending\"", html, StringComparison.Ordinal);
        Assert.Contains("<a class=\"np-btn\" href=\"/admin/themes/add\">取消并返回</a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 删除动作_Ajax回JSON_随部署与当前主题删不掉_写审计()
    {
        await using var site = await ThemeSite.CreateAsync(Ct, audit: true);
        await site.InstallAsync(ThemeSite.Theme("lumen"));

        var bundled = await site.ActionAsync(Ct, ("action", "delete:paper"), ("ajax", "1"));
        Assert.Equal(StatusCodes.Status200OK, bundled.StatusCode);
        using (var json = JsonDocument.Parse(bundled.Body))
        {
            Assert.False(json.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("bundled", json.RootElement.GetProperty("code").GetString());
        }

        var deleted = await site.ActionAsync(Ct, ("action", "delete:lumen"), ("ajax", "1"));
        using (var json = JsonDocument.Parse(deleted.Body))
        {
            Assert.True(json.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("主题已删除。", json.RootElement.GetProperty("message").GetString());
            Assert.Equal("lumen", json.RootElement.GetProperty("theme").GetString());
        }

        Assert.Null(site.Find("lumen"));
        var entries = await site.AuditAsync(Ct);
        Assert.Contains(entries, static e => e.Action == AuditActions.Delete && e.ObjectType == AuditObjectTypes.Theme && e.ObjectId == "lumen");

        // 没有脚本：302 回列表、闪存「主题已删除。」；当前主题删不掉
        await site.InstallAsync(ThemeSite.Theme("lumen"));
        var form = await site.ActionAsync(Ct, ("action", "delete:lumen"), ("returnUrl", "/admin/themes?theme=lumen"));
        Assert.Equal(StatusCodes.Status302Found, form.StatusCode);
        Assert.Equal("/admin/themes", form.Headers.Location.ToString());
        Assert.Contains("主题已删除。", Flash(form), StringComparison.Ordinal);

        await site.InstallAsync(ThemeSite.Theme("lumen"));
        await site.ActionAsync(Ct, ("action", "activate:lumen"));
        Assert.Equal("lumen", site.Site.ShellHost.Current.Descriptor.Theme);
        var active = await site.ActionAsync(Ct, ("action", "delete:lumen"), ("ajax", "1"));
        using (var json = JsonDocument.Parse(active.Body))
        {
            Assert.False(json.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("active", json.RootElement.GetProperty("code").GetString());
        }

        Assert.NotNull(site.Find("lumen"));
    }

    [Fact]
    public async Task 有更新时菜单带计数_卡片与浮层出提示_Ajax更新后计数没了()
    {
        await using var site = await ThemeSite.CreateAsync(Ct, sources: true);
        site.Publish("lumen", "1.0.0");
        var installed = await site.Installer.InstallAsync("lumen", null, new ThemeInstallOptions(), Ct);
        Assert.True(installed.Succeeded, string.Join("；", installed.Findings.Select(static f => f.Code + " " + f.Message)));
        site.Publish("lumen", "1.1.0");
        var available = await site.Installer.CheckAsync(Ct);
        Assert.Single(available);

        var html = (await site.GetAsync("/admin/themes", site.Admin, Ct)).Body;
        Assert.Matches(@"data-np-nav=""themes""><a href=""/admin/themes""[^>]*>主题 <span class=""np-bubble"">1</span>", html);
        Assert.Contains("data-np-theme-has-update=\"1\"", html, StringComparison.Ordinal);
        Assert.Contains("有新版本可用。<button type=\"submit\" form=\"np-theme-actions\" name=\"action\" value=\"update:lumen\"", html, StringComparison.Ordinal);
        Assert.Contains("<h3 class=\"pg-overlay__update-title\">更新可用</h3>", html, StringComparison.Ordinal);
        Assert.Contains("Theme lumen 有新版本可用。", html, StringComparison.Ordinal);
        // 安装页的浏览：主题源里的主题，装着的标「已安装」
        var add = (await site.GetAsync(AddPath, site.Admin, Ct)).Body;
        Assert.Contains("搜索主题", add, StringComparison.Ordinal);
        Assert.Contains("data-np-theme-package=\"lumen\"", add, StringComparison.Ordinal);
        Assert.Contains("<p>已安装</p>", add, StringComparison.Ordinal);
        Assert.Contains("id=\"np-theme-upload\" hidden", add, StringComparison.Ordinal);   // 有源时上传区先收起

        var updated = await site.ActionAsync(Ct, ("action", "update:lumen"), ("ajax", "1"));
        using (var json = JsonDocument.Parse(updated.Body))
        {
            Assert.True(json.RootElement.GetProperty("success").GetBoolean(), updated.Body);
            Assert.Equal("1.0.0", json.RootElement.GetProperty("oldVersion").GetString());
            Assert.Equal("1.1.0", json.RootElement.GetProperty("newVersion").GetString());
        }

        Assert.Equal("1.1.0", site.Find("lumen")?.Version);
        var after = (await site.GetAsync("/admin/themes", site.Admin, Ct)).Body;
        Assert.DoesNotContain("np-bubble", after, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-theme-update=", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 从主题源装_结果页标题与下载那一行()
    {
        await using var site = await ThemeSite.CreateAsync(Ct, sources: true);
        site.Publish("lumen", "1.0.0");
        var (fields, headers) = await FormAsync(site, "source", ("id", "lumen"), ("source", "local"));
        var posted = await site.FormAsync(AddPath, fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains("正在安装主题：Theme lumen 1.0.0", posted.Body, StringComparison.Ordinal);
        Assert.Contains("正在从 <span class=\"np-mono\">local</span> 下载安装包…", posted.Body, StringComparison.Ordinal);
        Assert.Contains("<p>主题安装成功。</p>", posted.Body, StringComparison.Ordinal);
        Assert.Equal("1.0.0", site.Find("lumen")?.Version);

        // 升级器皮肤 after() 的 'web' 分支：最后一项回主题安装器，不是主题页
        Assert.Contains("<a href=\"/admin/themes/add\">转到「主题安装器」页面</a>", posted.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("转到「主题」页面", posted.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 启用缺必需插件的主题_回列表列出缺的()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        var response = await site.ActionAsync(Ct, ("action", "activate:needy"));
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/themes?unmet=needy", response.Headers.Location.ToString());
        Assert.Equal("ink", site.Site.ShellHost.Current.Descriptor.Theme);

        var html = (await site.GetAsync("/admin/themes?unmet=needy", site.Admin, Ct)).Body;
        Assert.Contains("无法启用主题「Needy」：", html, StringComparison.Ordinal);
        Assert.Contains("acme.missing", html, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-themes__problem\"", html, StringComparison.Ordinal);

        // 同 WordPress 不兼容的主题：卡片与浮层出红色提示，「启用」换成灰掉的「无法启用」，「实时预览」灰掉、不提交
        Assert.Contains("data-np-theme-incompatible=\"needy\"><p>由于缺少所需的插件或插件未启用，因此无法启用此主题。</p>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-plugins__notice pg-plugins__notice--error pg-overlay__incompatible\"", html, StringComparison.Ordinal);
        Assert.Contains("disabled aria-label=\"无法启用「Needy」\">无法启用</button>", html, StringComparison.Ordinal);
        Assert.Contains("disabled aria-label=\"实时预览Needy\">实时预览</button>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"activate:needy\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"preview:needy\"", html, StringComparison.Ordinal);

        // 要求都满足的照常
        Assert.Contains("value=\"activate:paper\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-theme-incompatible=\"paper\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 批量停用插件时挡住当前主题要的插件()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        await site.InstallAsync(ThemeSite.Theme("shop", extra: """, "requires": { "plugins": { "netpress.posts": "*" } }"""));
        Assert.Equal(StatusCodes.Status302Found, (await site.ActionAsync(Ct, ("action", "activate:shop"))).StatusCode);
        Assert.Equal("shop", site.Site.ShellHost.Current.Descriptor.Theme);

        var (token, cookie) = await site.TokenAsync("/admin/plugins");
        var fields = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token), new("action", "bulk-disable"), new("ids", "netpress.posts"), new("returnUrl", "/admin/plugins") };
        var response = await site.FormAsync(PluginActionEndpoints.PluginsPath, fields, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("没有停用：当前主题「Theme shop」需要插件 netpress.posts，切换到别的主题之前不能停用它。", Flash(response));
        Assert.Contains(site.Site.ShellHost.Current.Descriptor.Plugins, static p => p.Id == "netpress.posts");
    }

    [Fact]
    public async Task 收包的端点放开请求体上限()
    {
        await using var site = await ThemeSite.CreateAsync(Ct);
        var expected = new PluginOptions().MaxPackageSize + (1024 * 1024);
        var endpoints = site.Site.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        foreach (var route in new[] { AddPath, "/admin/plugins/add", ThemeActionEndpoints.ThemesPath })
        {
            var endpoint = endpoints.First(e => string.Equals(e.RoutePattern.RawText, route, StringComparison.Ordinal));
            Assert.Equal(expected, endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
            Assert.Equal(expected, endpoint.Metadata.GetMetadata<IFormOptionsMetadata>()?.MultipartBodyLengthLimit);
        }

        // 别的后台页不动
        var other = endpoints.First(static e => string.Equals(e.RoutePattern.RawText, "/admin/themes", StringComparison.Ordinal));
        Assert.Null(other.Metadata.GetMetadata<IRequestSizeLimitMetadata>());
    }

    /// <summary>闪存 cookie 里的那句话（URL 编码的 JSON，中文按 \uXXXX 转义）。</summary>
    private static string Flash(TestResponse response)
    {
        var json = System.Net.WebUtility.UrlDecode(response.Headers.SetCookie.First(static c => c!.StartsWith("np_flash=", StringComparison.Ordinal))!.Split('=', 2)[1].Split(';')[0]);
        using var flash = JsonDocument.Parse(json);
        return flash.RootElement.GetProperty("text").GetString() ?? "";
    }

    [GeneratedRegex("data-np-theme-confirm=\"([^\"]*)\"")]
    private static partial Regex ConfirmPattern();

    /// <summary>取防伪令牌与 cookie，拼一张表单；<paramref name="handler"/> 是 <c>@formname</c>（upload / source / replace / discard）。</summary>
    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(ThemeSite site, string handler, params (string Name, string Value)[] fields)
    {
        var (token, cookie) = await site.TokenAsync(AddPath);
        var list = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token), new("_handler", handler) };
        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    [GeneratedRegex("name=\"pending\" value=\"([0-9a-f]{32})\"")]
    private static partial Regex PendingPattern();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    internal static partial Regex TokenPattern();

    /// <summary>
    /// 一个带后台的站点：随部署的主题在临时目录（ink 当前、带作者与截图；paper；orphan 的父主题不在；needy 要一个没装的插件），
    /// 主题安装根是夹具给的每站点临时目录；可选一个本地目录当主题源（<c>local</c>）、审计模块、不可变部署。
    /// </summary>
    private sealed class ThemeSite : IAsyncDisposable
    {
        private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

        private readonly ShellFixture _fixture = new();
        private readonly string _root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"b3-{Guid.NewGuid():N}");

        public TestSite Site { get; private set; } = null!;

        public ClaimsPrincipal Admin { get; private set; } = null!;

        public ClaimsPrincipal Editor { get; private set; } = null!;

        public IThemeInstaller Installer => Site.Services.GetRequiredService<IThemeInstaller>();

        private string Feed => Path.Combine(_root, "feed");

        public static async Task<ThemeSite> CreateAsync(CancellationToken cancellationToken, bool runtimeInstall = true, bool sources = false, bool audit = false)
        {
            var result = new ThemeSite();
            var themes = Path.Combine(result._root, "themes");
            Write(themes, "ink", """{ "id": "ink", "name": "Ink", "version": "1.0.0", "author": "墨水工作室", "authorUri": "https://example.com/ink" }""");
            await File.WriteAllBytesAsync(Path.Combine(themes, "ink", "assets", "screenshot.png"), Pixel, cancellationToken);
            Write(themes, "paper", """{ "id": "paper", "name": "Paper", "version": "2.0.0" }""");
            Write(themes, "orphan", """{ "id": "orphan", "name": "Orphan", "version": "1.0.0", "parent": "nope" }""");
            Write(themes, "needy", """{ "id": "needy", "name": "Needy", "version": "1.0.0", "requires": { "plugins": { "acme.missing": "*" } } }""");
            Directory.CreateDirectory(result.Feed);

            result.Site = await result._fixture.CreateSiteAsync(
                new TestSiteOptions
                {
                    DatabasePath = Path.Combine(result._root, "site.db"),
                    UploadsDirectory = Path.Combine(result._root, "uploads"),
                    ThemesPath = themes,
                    Theme = "ink",
                },
                plugins: audit ? [typeof(PostsPlugin), typeof(AuditPlugin)] : [typeof(PostsPlugin)],
                configure: kernel => kernel.ConfigurePlugins(options =>
                {
                    options.AllowRuntimeInstall = runtimeInstall;
                    options.InstallDirectory = Path.Combine(result._root, "plugins");
                    options.ShadowCopyDirectory = Path.Combine(result._root, "shadow");
                    options.SyncPackages = false;
                    options.AuditVulnerabilities = false;
                    if (sources)
                    {
                        options.Sources.Add(new PluginSourceOptions { Name = "local", Url = result.Feed });
                    }
                }),
                cancellationToken: cancellationToken);

            // 启用主题要把新描述写回存储：存储里先有当前版本，保存才不冲突
            await result.Site.Store.SaveAsync(result.Site.Shell.Descriptor, cancellationToken);
            await using var scope = result.Site.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            result.Admin = await Create(users, "admin", CoreRoles.Administrator, cancellationToken);
            result.Editor = await Create(users, "editor", CoreRoles.Editor, cancellationToken);
            return result;
        }

        /// <summary>拼一个主题 zip：<c>theme.json</c> + 首页模板 + 样式 + 截图，可以放在唯一一层顶级目录下（WordPress 式）。</summary>
        public static byte[] Theme(string id, string version = "1.0.0", string prefix = "", string? author = null, string? extra = null, bool nuspec = false)
        {
            var manifest = $$"""{ "id": "{{id}}", "name": "Theme {{id}}", "version": "{{version}}"{{(author is null ? "" : $", \"author\": \"{author}\"")}}{{extra}} }""";
            var entries = new List<(string Path, byte[] Content)>
            {
                (prefix + "theme.json", Encoding.UTF8.GetBytes(manifest)),
                (prefix + "templates/index.liquid", Encoding.UTF8.GetBytes("<p class=\"marker\">" + id + " " + version + "</p>")),
                (prefix + "assets/main.css", Encoding.UTF8.GetBytes("body { color: #123456; }")),
                (prefix + "assets/screenshot.png", Pixel),
            };
            if (nuspec)
            {
                entries.Add(($"{id}.nuspec", Encoding.UTF8.GetBytes($"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>
                        <id>{id}</id>
                        <version>{version}</version>
                        <description>theme</description>
                        <authors>netpress</authors>
                        <tags>netpress-theme</tags>
                        <packageTypes>
                          <packageType name="NetPressTheme" />
                        </packageTypes>
                      </metadata>
                    </package>
                    """)));
            }

            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, content) in entries)
                {
                    var entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
                    entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var stream = entry.Open();
                    stream.Write(content);
                }
            }

            return buffer.ToArray();
        }

        /// <summary>往本地主题源里放一个 nupkg（<c>{id}.{version}.nupkg</c>）。</summary>
        public void Publish(string id, string version) =>
            File.WriteAllBytes(Path.Combine(Feed, $"{id}.{version}.nupkg"), Theme(id, version, nuspec: true));

        /// <summary>直接经安装器装一个（同 ID 已装时替换）。</summary>
        public async Task InstallAsync(byte[] package)
        {
            using var stream = new MemoryStream(package);
            var result = await Installer.InstallAsync(stream, new ThemeInstallOptions { Replace = true }, CancellationToken.None);
            Assert.True(result.Succeeded, string.Join("；", result.Findings.Select(static f => f.Code + " " + f.Message)));
        }

        /// <summary>目录里的某个主题（随部署或装上的）。</summary>
        public ThemeManifest? Find(string id) => Site.Services.GetRequiredService<IThemeCatalog>().Find(id);

        public async Task<IReadOnlyList<AuditEntry>> AuditAsync(CancellationToken cancellationToken)
        {
            await using var scope = Site.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IAuditLog>().QueryAsync(new AuditQuery { PageSize = AuditQuery.MaxPageSize }, cancellationToken);
            return page.Items;
        }

        public async Task<(string Token, string Cookie)> TokenAsync(string path)
        {
            var page = await GetAsync(path, Admin, CancellationToken.None);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            var token = TokenPattern().Match(page.Body).Groups[1].Value;
            Assert.NotEmpty(token);
            var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
            return (token, cookie);
        }

        /// <summary>带防伪令牌提交一个主题动作（<c>POST /admin/_actions/themes</c>）。</summary>
        public async Task<TestResponse> ActionAsync(CancellationToken cancellationToken, params (string Name, string Value)[] fields)
        {
            var (token, cookie) = await TokenAsync("/admin/themes");
            var list = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token) };
            list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
            if (!fields.Any(static f => f.Name == "returnUrl"))
            {
                list.Add(new("returnUrl", "/admin/themes"));
            }

            return await FormAsync(ThemeActionEndpoints.ThemesPath, list, Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, cancellationToken);
        }

        public Task<TestResponse> GetAsync(string path, ClaimsPrincipal? user, CancellationToken cancellationToken) =>
            Site.SendAsync(new TestRequest(path) { User = user }, cancellationToken);

        public Task<TestResponse> FormAsync(string path, IEnumerable<KeyValuePair<string, string>> fields, ClaimsPrincipal? user, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken) =>
            Site.SendAsync(new TestRequest(path)
            {
                Method = "POST",
                User = user,
                Body = string.Join('&', fields.Select(static kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))),
                ContentType = "application/x-www-form-urlencoded",
                Headers = headers,
            }, cancellationToken);

        public Task<TestResponse> MultipartAsync(
            string path,
            IEnumerable<(string Field, string FileName, byte[] Content, string Mime)> files,
            IEnumerable<KeyValuePair<string, string>> fields,
            ClaimsPrincipal? user,
            IReadOnlyDictionary<string, string> headers,
            CancellationToken cancellationToken)
        {
            var boundary = "----np" + Guid.NewGuid().ToString("N");
            using var stream = new MemoryStream();
            foreach (var (name, value) in fields)
            {
                stream.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n"));
            }

            foreach (var (field, fileName, content, mime) in files)
            {
                stream.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{field}\"; filename=\"{fileName}\"\r\nContent-Type: {mime}\r\n\r\n"));
                stream.Write(content);
                stream.Write(Encoding.UTF8.GetBytes("\r\n"));
            }

            stream.Write(Encoding.UTF8.GetBytes($"--{boundary}--\r\n"));
            return Site.SendAsync(new TestRequest(path)
            {
                Method = "POST",
                User = user,
                RawBody = stream.ToArray(),
                ContentType = "multipart/form-data; boundary=" + boundary,
                Headers = headers,
            }, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await _fixture.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(_root))
                {
                    Directory.Delete(_root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 留给系统临时目录清理
            }
        }

        private static void Write(string themes, string id, string manifest)
        {
            Directory.CreateDirectory(Path.Combine(themes, id, "assets"));
            File.WriteAllText(Path.Combine(themes, id, "theme.json"), manifest);
        }

        private static async Task<ClaimsPrincipal> Create(IUserDirectory users, string name, string role, CancellationToken cancellationToken)
        {
            var result = await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.com", DisplayName = name + "显示名", Roles = [role] }, "secret-pass-1", cancellationToken);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return NetPressClaims.ForUser(result.User!.Id, name);
        }
    }
}
