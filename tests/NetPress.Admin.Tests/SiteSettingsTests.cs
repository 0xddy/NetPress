using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Admin.Tests;

/// <summary>站点设置（常规）页（35 P22），两条场景：当前值、语言与时区下拉 → 没有能力的人看不到 → 地址不合法与时区不存在的校验 → 保存站点名与副标题；
/// 管理员邮箱存进设置并校验格式 → 成员资格、默认角色与日期 / 时间格式的保存、校验与预览。</summary>
public sealed partial class SiteSettingsTests
{
    private const string Path = "/admin/settings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 当前值能力校验与保存站点名()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：管理员看到当前值与两个下拉 ——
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
        Assert.Contains("主域名，用于邮件、后台任务及关闭多域名模式时的默认地址。", html, StringComparison.Ordinal);
        Assert.Contains("name=\"urlFromRequest\"", html, StringComparison.Ordinal);
        Assert.Matches("<input[^>]*name=\"urlFromRequest\"[^>]*checked", html);
        Assert.Contains("多域名模式：跟随当前请求域名（Host）", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-site-url-help-btn\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-site-url-mode-help\"", html, StringComparison.Ordinal);
        Assert.Matches("<div[^>]*id=\"np-site-url-mode-help\"[^>]*data-np-hover", html);
        Assert.Contains("proxy_set_header Host $host;", html, StringComparison.Ordinal);
        Assert.Contains("ASPNETCORE_FORWARDEDHEADERS_ENABLED=true", html, StringComparison.Ordinal);
        Assert.DoesNotContain("NetPress:Site:UrlFromRequest", html, StringComparison.Ordinal);

        // 管理员电子邮箱（WordPress options-general.php 里紧跟站点地址）：没设过时填第一个管理员的邮箱
        Assert.Contains("管理员电子邮箱", html, StringComparison.Ordinal);
        Assert.Contains("name=\"adminEmail\" value=\"admin@example.com\"", html, StringComparison.Ordinal);
        Assert.Contains("用于管理事项，例如评论审核通知。", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("name=\"url\"", StringComparison.Ordinal) < html.IndexOf("name=\"adminEmail\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("name=\"adminEmail\"", StringComparison.Ordinal) < html.IndexOf("name=\"locale\"", StringComparison.Ordinal));

        // 成员资格与新用户默认角色（紧跟管理员邮箱）：缺省不开放注册、默认订阅者
        Assert.Contains("成员资格", html, StringComparison.Ordinal);
        Assert.Contains("name=\"membership\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"membership\" checked", html, StringComparison.Ordinal);
        Assert.Contains("任何人都可以注册", html, StringComparison.Ordinal);
        Assert.Contains("新用户默认角色", html, StringComparison.Ordinal);
        Assert.Matches("<option value=\"subscriber\"[^>]*selected[^>]*>订阅者</option>", html);
        Assert.True(html.IndexOf("name=\"adminEmail\"", StringComparison.Ordinal) < html.IndexOf("name=\"membership\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("name=\"membership\"", StringComparison.Ordinal) < html.IndexOf("name=\"defaultRole\"", StringComparison.Ordinal));

        // 时区之后可按示例和格式代码选择预设，也能输入自定义格式并单独查看预览。
        Assert.Contains("日期格式", html, StringComparison.Ordinal);
        Assert.Contains("name=\"dateFormat\" value=\"yyyy年M月d日\" checked", html, StringComparison.Ordinal);
        Assert.Contains("name=\"dateFormat\" value=\"yyyy-MM-dd\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"dateFormat\" value=\"dd.MM.yyyy\"", html, StringComparison.Ordinal);
        Assert.Contains("<code>dd.MM.yyyy</code>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"dateFormat\" value=\"custom\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"dateFormatCustom\" value=\"yyyy年M月d日\"", html, StringComparison.Ordinal);
        Assert.Contains("时间格式", html, StringComparison.Ordinal);
        Assert.Contains("name=\"timeFormat\" value=\"tth:mm\" checked", html, StringComparison.Ordinal);
        Assert.Contains("name=\"timeFormatCustom\" value=\"tth:mm\"", html, StringComparison.Ordinal);
        Assert.Contains("自定义：", html, StringComparison.Ordinal);
        Assert.Matches(@"(?s)<noscript>(?:(?!</noscript>).)*?<button\b[^>]*value=""preview""", html);
        Assert.Matches(@"<strong>预览：</strong>\s*<span\b[^>]*data-np-format-output[^>]*>[0-9]{4}年[0-9]{1,2}月[0-9]{1,2}日</span>", html);
        Assert.Matches(@"href=""https://learn\.microsoft\.com/(?:[^/"" ]+/)?dotnet/[^""]*date-and-time-format-strings", html);
        Assert.True(html.IndexOf("name=\"timeZone\"", StringComparison.Ordinal) < html.IndexOf("name=\"dateFormat\"", StringComparison.Ordinal));

        // 一周开始于：缺省周一
        Assert.Contains("一周开始于", html, StringComparison.Ordinal);
        Assert.Matches("<option value=\"1\"[^>]*selected[^>]*>星期一</option>", html);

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

        // —— 步骤：没有站点设置能力的人看不到这一页 ——
        var denied = await site.GetAsync(Path, site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.Contains("没有权限打开这一页", denied.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"timeZone\"", denied.Body, StringComparison.Ordinal);

        // —— 步骤：地址不合法与时区不存在都回到页面带错误 ——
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
        var untouched = site.Site.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal("NetPress", untouched.Name);
        Assert.Equal("Asia/Shanghai", untouched.TimeZone);

        // 站点名必填
        var empty = await PostAsync(site, ("name", "  "), ("description", ""), ("url", "https://shanhai.example.com"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("要填站点名。", empty.Body, StringComparison.Ordinal);
        Assert.Equal("NetPress", site.Site.Services.GetRequiredService<ISiteInfo>().Current.Name);

        // —— 步骤：保存站点名与副标题 ——
        var posted = await PostAsync(site, ("name", "山海笔记"), ("description", "走过的山，记下的路"), ("url", "https://shanhai.example.com/"), ("locale", "zh-TW"), ("timeZone", "Asia/Tokyo"));
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        // 照 WordPress：回到 ?settings-updated=true，标题下出可关闭的「设置已保存。」，地址栏随后去掉参数
        Assert.EndsWith("/admin/settings?settings-updated=true", posted.Headers.Location.ToString(), StringComparison.Ordinal);
        var notice = await site.GetAsync("/admin/settings?settings-updated=true", site.Admin, Ct);
        Assert.Contains("设置已保存。", notice.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-canonical=\"/admin/settings\"", notice.Body, StringComparison.Ordinal);
        Assert.Matches(@"data-np-site-title=""https://shanhai\.example\.com/?""", notice.Body);
        Assert.DoesNotContain("设置已保存。", (await site.GetAsync("/admin/settings", site.Admin, Ct)).Body, StringComparison.Ordinal);

        var saved = site.Site.Services.GetRequiredService<ISiteInfo>().Current;
        Assert.Equal("山海笔记", saved.Name);
        Assert.Equal("走过的山，记下的路", saved.Description);
        Assert.Equal("https://shanhai.example.com", saved.Url);
        Assert.Equal("zh-TW", saved.Locale);
        Assert.Equal("Asia/Tokyo", saved.TimeZone);
        Assert.False((await GeneralAsync(site)).UrlFromRequest);
        Assert.False(saved.UrlFromRequest);

        // 回到页面：新值在；未勾选的多域名开关回显为未选；同 WordPress 的 p.submit，只有「保存更改」，没有「上次保存」
        var again = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains("name=\"name\" value=\"山海笔记\"", again.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"走过的山，记下的路\"", again.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"Asia/Tokyo\"[^>]*selected", again.Body);
        Assert.DoesNotMatch("<input[^>]*name=\"urlFromRequest\"[^>]*checked", again.Body);
        Assert.DoesNotContain("上次保存", again.Body, StringComparison.Ordinal);

        // 副标题可以清空，并重新开启多域名模式
        var cleared = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("locale", "zh-TW"), ("timeZone", "Asia/Tokyo"), ("urlFromRequest", "on"));
        Assert.Equal(StatusCodes.Status302Found, cleared.StatusCode);
        Assert.Null(site.Site.Services.GetRequiredService<ISiteInfo>().Current.Description);
        Assert.True((await GeneralAsync(site)).UrlFromRequest);
        Assert.True(site.Site.Services.GetRequiredService<ISiteInfo>().Current.UrlFromRequest);
    }

    [Fact]
    public async Task 管理员邮箱成员资格与日期时间格式()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：管理员邮箱存进设置并校验格式 ——
        var saved = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss@shanhai.example.com"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("boss@shanhai.example.com", await AdminEmailAsync(site));
        Assert.Contains("name=\"adminEmail\" value=\"boss@shanhai.example.com\"", (await site.GetAsync(Path, site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 格式不对：回到页面带错误，设置不动
        var badEmail = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss(at)example.com"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status200OK, badEmail.StatusCode);
        Assert.Contains("邮箱不合法。", badEmail.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"boss(at)example.com\"", badEmail.Body, StringComparison.Ordinal);
        Assert.Equal("boss@shanhai.example.com", await AdminEmailAsync(site));

        // 留空就是不单独指定：设置里去掉这个属性，页面回到第一个管理员的邮箱
        var cleared = await PostAsync(site, ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", ""), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status302Found, cleared.StatusCode);
        Assert.Null(await AdminEmailAsync(site));
        Assert.Contains("name=\"adminEmail\" value=\"admin@example.com\"", (await site.GetAsync(Path, site.Admin, Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：成员资格、默认角色与日期 / 时间格式的保存、校验与预览 ——
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        // 夹具的时钟是固定的（2026-01-01 UTC）：预览与页面上的时间都按它算
        var today = TimeZoneInfo.ConvertTime(site.Site.HostServices.GetRequiredService<TimeProvider>().GetUtcNow(), zone);
        var culture = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");

        // 缺省格式下，后台别处的时间就是「yyyy年M月d日」（诊断页的构建时间）
        var before = await site.GetAsync("/admin/diagnostics?tab=debug", site.Admin, Ct);
        Assert.Contains(today.ToString("yyyy年M月d日", culture), before.Body, StringComparison.Ordinal);

        var formats = await PostAsync(
            site,
            ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss@shanhai.example.com"),
            ("membership", "on"), ("defaultRole", "author"),
            ("dateFormat", "yyyy-MM-dd"), ("dateFormatCustom", "yyyy年M月d日"),
            ("timeFormat", SiteSettingsService.Custom), ("timeFormatCustom", "HH时mm分"),
            ("weekStart", "0"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status302Found, formats.StatusCode);

        var general = await GeneralAsync(site);
        Assert.True(general.Membership);
        Assert.Equal("author", general.DefaultRole);
        // 单选选了预设就用预设（自定义框里的值不算），选了「自定义」才取输入框
        Assert.Equal("yyyy-MM-dd", general.DateFormat);
        Assert.Equal("HH时mm分", general.TimeFormat);
        Assert.Equal(DayOfWeek.Sunday, general.WeekStart);

        // 回到页面：预设选中、自定义框回填、一周开始于跟着变
        var again = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains("name=\"dateFormat\" value=\"yyyy-MM-dd\" checked", again.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"timeFormat\" value=\"custom\" checked", again.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"timeFormatCustom\" value=\"HH时mm分\"", again.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"0\"[^>]*selected[^>]*>星期日</option>", again.Body);
        Assert.Contains("name=\"membership\" checked", again.Body, StringComparison.Ordinal);

        // 格式真的生效了：诊断页的时间换成了新格式
        var after = await site.GetAsync("/admin/diagnostics?tab=debug", site.Admin, Ct);
        Assert.Contains(today.ToString("yyyy-MM-dd", culture), after.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(today.ToString("yyyy年M月d日", culture), after.Body, StringComparison.Ordinal);
        // 一周开始于给日期选择器（npui 读这个 meta）
        Assert.Contains("<meta name=\"np-week-start\" content=\"0\"", after.Body, StringComparison.Ordinal);

        // 校验：角色要存在、格式串要能用；一处不对就全都不保存
        var bad = await PostAsync(
            site,
            ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss@shanhai.example.com"),
            ("defaultRole", "nope"),
            ("dateFormat", SiteSettingsService.Custom), ("dateFormatCustom", "yyyy年%"),
            ("timeFormat", SiteSettingsService.Custom), ("timeFormatCustom", " "),
            ("weekStart", "0"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("角色 nope 不存在。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("日期格式不对。", bad.Body, StringComparison.Ordinal);
        Assert.Contains("时间格式不对。", bad.Body, StringComparison.Ordinal);
        Assert.Equal("author", (await GeneralAsync(site)).DefaultRole);
        Assert.Equal("yyyy-MM-dd", (await GeneralAsync(site)).DateFormat);

        // 实时预览按站点的时区和语言返回纯文本，编辑者无权调用，错误输入返回 400。
        const string previewUrl = Path + "/format-preview?format=";
        const string sampleFormat = "yyyy年M月d日 HH:mm";
        var live = await site.GetAsync(previewUrl + Uri.EscapeDataString(sampleFormat), site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, live.StatusCode);
        Assert.StartsWith("text/plain", live.Headers.ContentType.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(today.ToString(sampleFormat, culture), live.Body);
        var deniedPreview = await site.GetAsync(previewUrl + "yyyy", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedPreview.StatusCode);
        foreach (var invalid in new[] { "", "yyyy年%", new string('d', 101) })
        {
            var invalidPreview = await site.GetAsync(previewUrl + Uri.EscapeDataString(invalid), site.Admin, Ct);
            Assert.Equal(StatusCodes.Status400BadRequest, invalidPreview.StatusCode);
        }

        // 关闭脚本时，表单上的「预览」重新渲染页面，两种预览都不更改保存的设置。
        var preview = await PostAsync(
            site,
            ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss@shanhai.example.com"),
            ("membership", "on"), ("defaultRole", "author"),
            ("dateFormat", SiteSettingsService.Custom), ("dateFormatCustom", "yyyy/MM/dd"),
            ("timeFormat", "HH:mm"), ("weekStart", "0"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"),
            ("action", "preview"));
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.Matches(@"<span\b[^>]*data-np-format-output[^>]*>" + Regex.Escape(today.ToString("yyyy/MM/dd", culture)) + "</span>", preview.Body);
        Assert.Equal("yyyy-MM-dd", (await GeneralAsync(site)).DateFormat);

        // 仅有 site:settings 而无 users:promote 的角色不得修改新用户默认角色
        await using (var roleScope = site.Site.CreateScope())
        {
            var roleDir = roleScope.ServiceProvider.GetRequiredService<NetPress.Users.IRoleDirectory>();
            var userDir = roleScope.ServiceProvider.GetRequiredService<NetPress.Users.IUserDirectory>();
            await roleDir.CreateAsync("settings-only", "仅设置", [NetPress.Users.Capabilities.SiteSettings], Ct);
            var settingsUser = await userDir.SaveAsync(new NetPress.Users.UserDraft { UserName = "settings_only", Email = "settings-only@example.com", Roles = ["settings-only"] }, AdminSite.Password, Ct);
            Assert.False(settingsUser.Vetoed);
            var principal = NetPress.Users.NetPressClaims.ForUser(settingsUser.User!.Id, settingsUser.User.UserName);
            var deniedRoleChange = await PostAsAsync(
                site,
                principal,
                ("name", "山海笔记"), ("description", ""), ("url", "https://shanhai.example.com"), ("adminEmail", "boss@shanhai.example.com"),
                ("membership", "on"), ("defaultRole", NetPress.Users.CoreRoles.Administrator),
                ("dateFormat", "yyyy-MM-dd"), ("timeFormat", "HH:mm"),
                ("weekStart", "0"), ("locale", "zh-CN"), ("timeZone", "Asia/Shanghai"));
            Assert.Equal(StatusCodes.Status200OK, deniedRoleChange.StatusCode);
            Assert.Contains("users:promote", deniedRoleChange.Body, StringComparison.Ordinal);
            Assert.Equal("author", (await GeneralAsync(site)).DefaultRole);
        }

        // —— 步骤：固定链接设置拒绝裸 /%post_id%/（与年份归档冲突），接受带前缀的数字型 ——
        await using (var permalinkScope = site.Site.CreateScope())
        {
            var permalinks = permalinkScope.ServiceProvider.GetRequiredService<PermalinkSettingsService>();
            var bareErrors = await permalinks.SaveAsync(new PermalinkSettingsInput(PermalinkSettingsService.Custom, "/%post_id%/", "", ""), Ct);
            Assert.True(bareErrors.ContainsKey("permalink_structure"));
            var bareNoSlash = await permalinks.SaveAsync(new PermalinkSettingsInput(PermalinkSettingsService.Custom, "/%post_id%", "", ""), Ct);
            Assert.True(bareNoSlash.ContainsKey("permalink_structure"));
            var validNumeric = await permalinks.SaveAsync(new PermalinkSettingsInput(PermalinkSettingsService.Custom, "/archives/%post_id%", "", ""), Ct);
            Assert.Empty(validNumeric);
        }
    }

    /// <summary>设置表 netpress.general 里存着的常规设置（通知模块、后台时钟读的就是它）。</summary>
    private static async Task<GeneralSettings> GeneralAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IGeneralSettings>().GetAsync(Ct);
    }

    /// <summary>存着的管理员邮箱（没存过为 <see langword="null"/>）。</summary>
    private static async Task<string?> AdminEmailAsync(AdminSite site) => (await GeneralAsync(site)).AdminEmail;

    /// <summary>先 GET 取防伪令牌与表单处理器名，再把字段 POST 回同一个地址。</summary>
    private static Task<Testing.TestResponse> PostAsync(AdminSite site, params (string Name, string Value)[] fields) =>
        PostAsAsync(site, site.Admin, fields);

    private static async Task<Testing.TestResponse> PostAsAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path, user, Ct);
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
        return await site.FormAsync(Path, form, user, headers, Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();
}
