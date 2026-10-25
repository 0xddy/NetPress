using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Sites;

namespace NetPress.Admin.Tests;

/// <summary>站点设置（常规）页（35 P22）：当前值、语言与时区下拉、保存、地址与时区的校验、按能力的 403。</summary>
public sealed partial class SiteSettingsTests
{
    private const string Path = "/admin/settings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员看到当前值与两个下拉()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">常规选项</h1>", html, StringComparison.Ordinal);

        // 当前值（还没有站点行时是快照的默认值）
        var current = site.Site.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal("NetPress", current.Name);
        Assert.Contains($"name=\"name\" value=\"{current.Name}\"", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"url\" value=\"{current.Url}\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"description\"", html, StringComparison.Ordinal);
        Assert.Contains("随请求域名的开关在部署配置里", html, StringComparison.Ordinal);

        // 管理员电子邮箱（WordPress options-general.php 里紧跟站点地址）：没设过时填第一个管理员的邮箱
        Assert.Contains("管理员电子邮箱", html, StringComparison.Ordinal);
        Assert.Contains("name=\"adminEmail\" value=\"admin@example.com\"", html, StringComparison.Ordinal);
        Assert.Contains("用于管理事项，例如评论审核通知。", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("name=\"url\"", StringComparison.Ordinal) < html.IndexOf("name=\"adminEmail\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("name=\"adminEmail\"", StringComparison.Ordinal) < html.IndexOf("name=\"locale\"", StringComparison.Ordinal));

        // 语言（照 WordPress 的 WPLANG）：「已安装」「可用」两组，文字是本地名、不带代码，当前值选中；标签后面有 translation 图标
        Assert.Contains("<optgroup label=\"已安装\">", html, StringComparison.Ordinal);
        Assert.Contains("<optgroup label=\"可用\">", html, StringComparison.Ordinal);
        Assert.Matches("<option value=\"zh-CN\" lang=\"zh-CN\"[^>]*selected[^>]*>简体中文</option>", html);
        Assert.Contains("<option value=\"zh-TW\" lang=\"zh-TW\">繁體中文</option>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("· zh-CN", html, StringComparison.Ordinal);
        Assert.Contains("data-icon-fill=\"translation\"", html, StringComparison.Ordinal);

        // 时区：IANA id + 当前偏移 + 此刻时间
        Assert.Matches("<option value=\"Asia/Shanghai\"[^>]*selected", html);
        Assert.Matches(@">Asia/Shanghai（UTC\+08:00，现在 [0-9]{2}:[0-9]{2}）<", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains("当地时间为 <code class=\"pg-site__now\">", html, StringComparison.Ordinal);

        // 「保存更改」：还没保存过，不显示「上次保存」
        Assert.Contains(">保存更改<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("上次保存", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 保存站点名与副标题()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var posted = await PostAsync(site, ("name", "山海笔记"), ("description", "走过的山，记下的路"), ("url", "https://shanhai.example.com/"), ("locale", "zh-TW"), ("timeZone", "Asia/Tokyo"));
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        // 照 WordPress：回到 ?settings-updated=true，标题下出可关闭的「设置已保存。」，地址栏随后去掉参数
        Assert.EndsWith("/admin/settings?settings-updated=true", posted.Headers.Location.ToString(), StringComparison.Ordinal);
        var notice = await site.GetAsync("/admin/settings?settings-updated=true", site.Admin, Ct);
        Assert.Contains("设置已保存。", notice.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-canonical=\"/admin/settings\"", notice.Body, StringComparison.Ordinal);
        Assert.Matches(@"data-np-site-title=""https://shanhai\.example\.com/?""", notice.Body);
        Assert.DoesNotContain("设置已保存。", (await site.GetAsync("/admin/settings", site.Admin, Ct)).Body, StringComparison.Ordinal);

        var current = site.Site.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal("山海笔记", current.Name);
        Assert.Equal("走过的山，记下的路", current.Description);
        Assert.Equal("https://shanhai.example.com", current.Url);
        Assert.Equal("zh-TW", current.Locale);
        Assert.Equal("Asia/Tokyo", current.TimeZone);

        // 回到页面：新值在；同 WordPress 的 p.submit，只有「保存更改」，没有「上次保存」
        var again = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains("name=\"name\" value=\"山海笔记\"", again.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"走过的山，记下的路\"", again.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"Asia/Tokyo\"[^>]*selected", again.Body);
        Assert.DoesNotContain("上次保存", again.Body, StringComparison.Ordinal);

        // 副标题可以清空
        var cleared = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("locale", "zh-TW"), ("timeZone", "Asia/Tokyo"));
        Assert.Equal(StatusCodes.Status302Found, cleared.StatusCode);
        Assert.Null(site.Site.Services.GetRequiredService<ISiteInfo>().Current.Description);
    }

    [Fact]
    public async Task 地址不合法与时区不存在都回到页面带错误()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var bad = await PostAsync(site, ("name", "山海笔记"), ("description", "走过的山"), ("url", "shanhai.example.com"), ("locale", "zh-CN"), ("timeZone", "Mars/Olympus"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("站点地址必须是 http(s) 绝对地址。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("时区 Mars/Olympus 不存在。", bad.Body, StringComparison.Ordinal);

        // 已填的值还在（时区不在列表里也列出来并选中）
        Assert.Contains("name=\"name\" value=\"山海笔记\"", bad.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"url\" value=\"shanhai.example.com\"", bad.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"走过的山\"", bad.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"Mars/Olympus\"[^>]*selected", bad.Body);

        // 什么都没写进库
        var current = site.Site.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal("NetPress", current.Name);
        Assert.Equal("Asia/Shanghai", current.TimeZone);

        // 站点名必填
        var empty = await PostAsync(site, ("name", "  "), ("description", ""), ("url", "https://shanhai.example.com"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("要填站点名。", empty.Body, StringComparison.Ordinal);
        Assert.Equal("NetPress", site.Site.Services.GetRequiredService<ISiteInfo>().Current.Name);
    }

    [Fact]
    public async Task 管理员邮箱存进设置并校验格式()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var saved = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss@shanhai.example.com"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("boss@shanhai.example.com", await AdminEmailAsync(site));
        Assert.Contains("name=\"adminEmail\" value=\"boss@shanhai.example.com\"", (await site.GetAsync(Path, site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 格式不对：回到页面带错误，设置不动
        var bad = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss(at)example.com"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("邮箱不合法。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"boss(at)example.com\"", bad.Body, StringComparison.Ordinal);
        Assert.Equal("boss@shanhai.example.com", await AdminEmailAsync(site));

        // 留空就是不单独指定：设置里去掉这个属性，页面回到第一个管理员的邮箱
        var cleared = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", ""), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status302Found, cleared.StatusCode);
        Assert.Null(await AdminEmailAsync(site));
        Assert.Contains("name=\"adminEmail\" value=\"admin@example.com\"", (await site.GetAsync(Path, site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有站点设置能力的人看不到这一页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync(Path, site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.Contains("没有权限打开这一页", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"timeZone\"", page.Body, StringComparison.Ordinal);
    }

    /// <summary>设置表 netpress.general 里存着的管理员邮箱（没存过为 <see langword="null"/>）；通知模块读的就是它。</summary>
    private static async Task<string?> AdminEmailAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var general = await scope.ServiceProvider.GetRequiredService<NetPress.Settings.ISettingStore>().GetAsync("netpress.general", Ct);
        return general is { ValueKind: System.Text.Json.JsonValueKind.Object } root
            && root.TryGetProperty("adminEmail", out var email)
            && email.ValueKind == System.Text.Json.JsonValueKind.String
                ? email.GetString()
                : null;
    }

    /// <summary>先 GET 取防伪令牌与表单处理器名，再把字段 POST 回同一个地址。</summary>
    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        Assert.Equal("site", handler);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var form = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };
        form.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        return await site.FormAsync(Path, form, site.Admin, headers, Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();
}
