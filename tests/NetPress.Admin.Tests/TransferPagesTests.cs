using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Audit;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>
/// 核心功能补齐第 6 周：工具 → 导入 / 导出两页（照 WordPress import.php、wordpress-importer、export.php）。一条场景——
/// 导入器列表页与「运行导入器」链接；WordPress 导入器三步（上传 → 分配作者 → 结果），把作者分配给已有用户、建一个新用户、报跳过的菜单项；
/// 导出页的单选与筛选组、提交到 REST 拿回 .xml；侧栏「工具」下有导入 / 导出；编辑没有 site:import / site:export，两页 403。
/// </summary>
public sealed partial class TransferPagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 导入器三步走完导出页能下载编辑没权限()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(AuditPlugin)], Ct);

        // —— 步骤：导入器列表 ——
        var list = await site.GetAsync(AdminPaths.Import, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, list.StatusCode);
        Assert.Contains("运行导入器", list.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"{AdminPaths.ImportWordPress}\"", list.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"{AdminPaths.Export}\"", list.Body, StringComparison.Ordinal);   // 侧栏「工具」下的导出
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(AdminPaths.Import, site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(AdminPaths.Export, site.Editor, Ct)).StatusCode);

        // —— 步骤：第 0 步上传 ——
        var start = await site.GetAsync(AdminPaths.ImportWordPress, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, start.StatusCode);
        Assert.Contains("上传文件并导入", start.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"import\"", start.Body, StringComparison.Ordinal);

        var (token, cookie) = Antiforgery(start);
        var uploaded = await site.MultipartAsync(
            AdminPaths.ImportWordPress,
            [("import", "old-site.xml", Encoding.UTF8.GetBytes(Wxr), "text/xml")],
            [new("__RequestVerificationToken", token), new("_handler", Handler(start.Body, "upload"))],
            site.Admin,
            cookie,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, uploaded.StatusCode);
        Assert.Contains("分配作者", uploaded.Body, StringComparison.Ordinal);
        Assert.Contains("<strong>站长 (wpadmin)</strong>", uploaded.Body, StringComparison.Ordinal);
        Assert.Contains("<strong>客座 (guest)</strong>", uploaded.Body, StringComparison.Ordinal);
        Assert.Contains("下载并导入文件附件", uploaded.Body, StringComparison.Ordinal);
        var importId = Regex.Match(uploaded.Body, "name=\"import_id\"[^>]*value=\"([0-9a-f]{32})\"").Groups[1].Value;
        Assert.NotEmpty(importId);

        // 不是 WXR 的文件：回到第 0 步并提示
        var bad = await site.MultipartAsync(AdminPaths.ImportWordPress, [("import", "x.xml", "<html/>"u8.ToArray(), "text/xml")], [new("__RequestVerificationToken", token), new("_handler", Handler(start.Body, "upload"))], site.Admin, cookie, Ct);
        Assert.Contains("文件不是合法的 WXR 文件", bad.Body, StringComparison.Ordinal);

        // —— 步骤：第 1 步分配作者并提交——wpadmin 归到编辑，guest 建成新用户 guest-writer ——
        var editorId = site.Editor.GetUserId()!.Value;
        var run = await site.FormAsync(
            AdminPaths.ImportWordPress,
            [
                new("__RequestVerificationToken", token),
                new("_handler", Handler(uploaded.Body, "run")),
                new("import_id", importId),
                new("imported_authors[0]", "wpadmin"),
                new("user_new[0]", "wpadmin"),
                new("user_map[0]", editorId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("imported_authors[1]", "guest"),
                new("user_new[1]", "guest-writer"),
                new("user_map[1]", "0"),
            ],
            site.Admin,
            cookie,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, run.StatusCode);
        Assert.Contains("导入完毕。", run.Body, StringComparison.Ordinal);
        Assert.Contains("已导入 2 条内容、0 个媒体、1 条评论、1 个术语，新建 1 个用户。", run.Body, StringComparison.Ordinal);
        Assert.Contains("跳过 1 个导航菜单项", run.Body, StringComparison.Ordinal);
        Assert.Contains("记得更新您所导入用户的密码和角色。", run.Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.Equal(editorId, (await contents.FindAsync("post", "block-post", Ct))!.AuthorId);
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync("guest-writer", Ct));
        }

        // 令牌用过就没了：再提交回到第 0 步
        var expired = await site.FormAsync(AdminPaths.ImportWordPress, [new("__RequestVerificationToken", token), new("_handler", Handler(uploaded.Body, "run")), new("import_id", importId)], site.Admin, cookie, Ct);
        Assert.Contains("上传的文件已过期，请返回重新上传。", expired.Body, StringComparison.Ordinal);

        // —— 步骤：导出页与下载 ——
        var export = await site.GetAsync(AdminPaths.Export, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, export.StatusCode);
        Assert.Contains("选择要导出的内容", export.Body, StringComparison.Ordinal);
        Assert.Contains("action=\"/api/v1/admin/export\"", export.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"content\" value=\"post\"", export.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"post_start_date\"", export.Body, StringComparison.Ordinal);
        Assert.Contains("下载导出的文件", export.Body, StringComparison.Ordinal);

        var download = await site.GetAsync("/api/v1/admin/export?content=post&post_author=&post_start_date=&post_end_date=&post_status=&cat=", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, download.StatusCode);
        Assert.StartsWith("application/xml", download.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<title>区块文章</title>", download.Body, StringComparison.Ordinal);
        Assert.Contains("<title>经典文章</title>", download.Body, StringComparison.Ordinal);
        Assert.Contains("<dc:creator><![CDATA[editor]]></dc:creator>", download.Body, StringComparison.Ordinal);
    }

    /// <summary>页面里的防伪令牌与 cookie（命名表单的 POST 两样都要）。</summary>
    private static (string Token, Dictionary<string, string> Headers) Antiforgery(Testing.TestResponse page)
    {
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    /// <summary>页面上某张命名表单的 <c>_handler</c> 值。</summary>
    private static string Handler(string html, string form)
    {
        foreach (Match match in HandlerPattern().Matches(html))
        {
            var value = match.Groups[1].Value;
            if (string.Equals(value, form, StringComparison.Ordinal) || value.EndsWith("." + form, StringComparison.Ordinal))
            {
                return value;
            }
        }

        Assert.Fail($"页面上没有名为「{form}」的表单");
        return "";
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    /// <summary>最小的 WordPress 导出：两位作者、一个分类、一篇注释块文章、一篇带评论的经典文章、一个菜单项。</summary>
    private const string Wxr = """
        <?xml version="1.0" encoding="UTF-8" ?>
        <rss version="2.0" xmlns:excerpt="http://wordpress.org/export/1.2/excerpt/" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:wp="http://wordpress.org/export/1.2/">
        <channel>
          <title>旧站</title>
          <wp:wxr_version>1.2</wp:wxr_version>
          <wp:base_site_url>https://old.example.com</wp:base_site_url>
          <wp:author><wp:author_id>1</wp:author_id><wp:author_login><![CDATA[wpadmin]]></wp:author_login><wp:author_email><![CDATA[wp@example.com]]></wp:author_email><wp:author_display_name><![CDATA[站长]]></wp:author_display_name></wp:author>
          <wp:author><wp:author_id>2</wp:author_id><wp:author_login><![CDATA[guest]]></wp:author_login><wp:author_email><![CDATA[guest@example.com]]></wp:author_email><wp:author_display_name><![CDATA[客座]]></wp:author_display_name></wp:author>
          <wp:category><wp:term_id>3</wp:term_id><wp:category_nicename><![CDATA[wordpress]]></wp:category_nicename><wp:category_parent><![CDATA[]]></wp:category_parent><wp:cat_name><![CDATA[WordPress]]></wp:cat_name></wp:category>
          <item>
            <title>区块文章</title>
            <dc:creator><![CDATA[wpadmin]]></dc:creator>
            <content:encoded><![CDATA[<!-- wp:paragraph --><p>正文</p><!-- /wp:paragraph -->]]></content:encoded>
            <wp:post_id>10</wp:post_id>
            <wp:post_date_gmt><![CDATA[2024-01-15 02:30:00]]></wp:post_date_gmt>
            <wp:post_name><![CDATA[block-post]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[post]]></wp:post_type>
            <category domain="category" nicename="wordpress"><![CDATA[WordPress]]></category>
          </item>
          <item>
            <title>经典文章</title>
            <dc:creator><![CDATA[guest]]></dc:creator>
            <content:encoded><![CDATA[第一段

        第二段]]></content:encoded>
            <wp:post_id>11</wp:post_id>
            <wp:post_date_gmt><![CDATA[2024-01-16 00:00:00]]></wp:post_date_gmt>
            <wp:post_name><![CDATA[classic-post]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[post]]></wp:post_type>
            <wp:comment>
              <wp:comment_id>5</wp:comment_id>
              <wp:comment_author><![CDATA[老读者]]></wp:comment_author>
              <wp:comment_date_gmt><![CDATA[2024-01-16 01:00:00]]></wp:comment_date_gmt>
              <wp:comment_content><![CDATA[写得好]]></wp:comment_content>
              <wp:comment_approved><![CDATA[1]]></wp:comment_approved>
              <wp:comment_parent>0</wp:comment_parent>
            </wp:comment>
          </item>
          <item>
            <title>首页</title>
            <wp:post_id>20</wp:post_id>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[nav_menu_item]]></wp:post_type>
          </item>
        </channel>
        </rss>
        """;
}
