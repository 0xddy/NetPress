using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑭：41 第 6 周的验收——导入一个 WordPress 导出文件后文章、分类、评论、图片都在，前台按年月的日期归档能打开。
/// 先经 REST 传一张图当「原站」的附件（WXR 里的 <c>wp:attachment_url</c> 指向它），再在「工具 → 导入 → WordPress」走三步：
/// 上传文件 → 分配作者并勾「下载并导入文件附件」→「导入完毕。」；之后访客看文章页（正文、换了地址的图、评论）、分类归档、<c>/2024/01</c> 日期归档，
/// 最后打开图片的附件页。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class ImportFlowTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>用后台页面里的防伪 meta 经 REST 传一张 PNG，回它的地址。</summary>
    private const string UploadScript = """
        async (base64) => {
          const meta = document.querySelector("meta[name='np-csrf']");
          const header = meta?.dataset.header ?? 'X-CSRF-Token';
          const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
          const form = new FormData();
          form.append('file', new Blob([bytes], { type: 'image/png' }), 'origin.png');
          const response = await fetch('/api/v1/media', { method: 'POST', credentials: 'same-origin', headers: { [header]: meta?.content ?? '' }, body: form });
          const text = await response.text();
          if (!response.ok) throw new Error('POST /media ' + response.status + ' ' + text.slice(0, 400));
          return JSON.parse(text).url;
        }
        """;

    [Fact]
    public async Task 导入WordPress文件后文章分类评论图片都在()
    {
        Ready();
        var tag = Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);

        // —— 步骤：在站点上放一张图，当作原站的附件 ——
        await page.GotoAsync("/admin/import");
        var origin = await page.EvaluateAsync<string>(UploadScript, Convert.ToBase64String(TestImage.Png(64, 48, (0xD0, 0x5F, 0x2F))));
        var originUrl = Host.Url(origin);

        // —— 步骤：导入器第 0 步，上传 WXR ——
        await page.ClickAsync("a:has-text('运行导入器')");
        await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("导入 WordPress");
        await page.SetInputFilesAsync("#np-import-file", new FilePayload { Name = "old-site.xml", MimeType = "text/xml", Buffer = System.Text.Encoding.UTF8.GetBytes(Wxr(tag, originUrl)) });
        await page.ClickAsync("button:has-text('上传文件并导入')");

        // —— 步骤：第 1 步分配作者（保持缺省：按登录名建新用户），勾下载附件，提交 ——
        await Assertions.Expect(page.Locator("h2:has-text('分配作者')")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".pg-import__author").First).ToContainTextAsync($"旧站长 (wp{tag})");
        await page.CheckAsync("#import-attachments");
        await page.ClickAsync(".pg-import__assign button[type=submit]");
        var result = page.Locator(".pg-import__result");
        await Assertions.Expect(result).ToContainTextAsync("导入完毕。");
        await Assertions.Expect(result).ToContainTextAsync("已导入 1 条内容、1 个媒体、1 条评论、1 个术语，新建 1 个用户");

        // —— 步骤：访客看文章页：正文、换成本站地址的图、评论 ——
        await using var guest = await VisitAsync();
        var front = guest.Page;
        front.SetDefaultTimeout(Timeout);
        var response = await front.GotoAsync($"/imported-{tag}");
        Assert.Equal(200, response!.Status);
        await Assertions.Expect(front.Locator("main h1.np-post-title")).ToHaveTextAsync($"导入的文章 {tag}");
        await Assertions.Expect(front.Locator(".np-post-content")).ToContainTextAsync("从旧站搬过来的正文。");
        await Assertions.Expect(front.Locator(".np-post-content hr.has-custom-css")).ToHaveCSSAsync("opacity", "0.63");
        var image = front.Locator(".np-post-content img").First;
        var src = await image.GetAttributeAsync("src");
        Assert.False(string.IsNullOrEmpty(src), "文章里没有图。");
        Assert.NotEqual(originUrl, src);   // 附件重新下载存了一份，正文里的地址换成了新的
        Assert.Equal(200, (await front.Context.APIRequest.GetAsync(src!)).Status);
        await Assertions.Expect(front.Locator(".np-comment-template")).ToContainTextAsync("搬家顺利");

        // —— 步骤：分类归档与日期归档 ——
        await front.GotoAsync($"/category/move-{tag}");
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync($"导入的文章 {tag}");
        var archive = await front.GotoAsync("/2024/01");
        Assert.Equal(200, archive!.Status);
        await Assertions.Expect(front.Locator("h1.np-block-query-title")).ToContainTextAsync("2024年1月");
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync($"导入的文章 {tag}");
        Assert.Contains("date", await front.Locator("body").GetAttributeAsync("class") ?? "", StringComparison.Ordinal);

        // —— 步骤：图片的附件页 ——
        var media = await page.Context.APIRequest.GetAsync($"/api/v1/media?search=photo-{tag}");
        using var json = JsonDocument.Parse(await media.TextAsync());
        var item = json.RootElement.GetProperty("items")[0];
        var link = item.GetProperty("link").GetString();
        Assert.Equal($"/attachment/photo-{tag}", link);
        var settings = await page.Context.APIRequest.GetAsync("/api/v1/settings/media");
        using var options = JsonDocument.Parse(await settings.TextAsync());
        var attachment = await front.GotoAsync(link!);
        Assert.Equal(200, attachment!.Status);
        if (options.RootElement.GetProperty("attachmentPagesEnabled").GetBoolean())
        {
            await Assertions.Expect(front.Locator("main h1.np-post-title")).ToHaveTextAsync($"photo-{tag}");
            await Assertions.Expect(front.Locator("main a[rel=prev]")).ToHaveTextAsync($"导入的文章 {tag}");
        }
        else
        {
            Assert.Equal(Host.Url(item.GetProperty("url").GetString()!), front.Url);
        }
    }

    /// <summary>一份最小的 WordPress 导出：一位作者、一个分类、一篇带图（注释块）和评论的文章、那张图的附件。</summary>
    private static string Wxr(string tag, string imageUrl) => $$"""
        <?xml version="1.0" encoding="UTF-8" ?>
        <rss version="2.0" xmlns:excerpt="http://wordpress.org/export/1.2/excerpt/" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:wp="http://wordpress.org/export/1.2/">
        <channel>
          <title>旧站</title>
          <wp:wxr_version>1.2</wp:wxr_version>
          <wp:author><wp:author_id>1</wp:author_id><wp:author_login><![CDATA[wp{{tag}}]]></wp:author_login><wp:author_email><![CDATA[wp{{tag}}@example.com]]></wp:author_email><wp:author_display_name><![CDATA[旧站长]]></wp:author_display_name></wp:author>
          <wp:category><wp:term_id>3</wp:term_id><wp:category_nicename><![CDATA[move-{{tag}}]]></wp:category_nicename><wp:category_parent><![CDATA[]]></wp:category_parent><wp:cat_name><![CDATA[搬家 {{tag}}]]></wp:cat_name></wp:category>
          <item>
            <title>导入的文章 {{tag}}</title>
            <dc:creator><![CDATA[wp{{tag}}]]></dc:creator>
            <content:encoded><![CDATA[<!-- wp:paragraph -->
        <p>从旧站搬过来的正文。</p>
        <!-- /wp:paragraph -->

        <!-- wp:separator {"style":{"css":"opacity: 0.63;"} } -->
        <hr class="wp-block-separator has-alpha-channel-opacity has-custom-css"/>
        <!-- /wp:separator -->

        <!-- wp:image {"id":901} -->
        <figure class="wp-block-image"><img src="{{imageUrl}}" alt="旧图" class="wp-image-901"/></figure>
        <!-- /wp:image -->]]></content:encoded>
            <wp:post_id>900</wp:post_id>
            <wp:post_date_gmt><![CDATA[2024-01-15 02:30:00]]></wp:post_date_gmt>
            <wp:comment_status><![CDATA[open]]></wp:comment_status>
            <wp:post_name><![CDATA[imported-{{tag}}]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[post]]></wp:post_type>
            <category domain="category" nicename="move-{{tag}}"><![CDATA[搬家 {{tag}}]]></category>
            <wp:comment>
              <wp:comment_id>1</wp:comment_id>
              <wp:comment_author><![CDATA[老读者]]></wp:comment_author>
              <wp:comment_date_gmt><![CDATA[2024-01-16 01:00:00]]></wp:comment_date_gmt>
              <wp:comment_content><![CDATA[搬家顺利]]></wp:comment_content>
              <wp:comment_approved><![CDATA[1]]></wp:comment_approved>
              <wp:comment_parent>0</wp:comment_parent>
            </wp:comment>
          </item>
          <item>
            <title>photo-{{tag}}</title>
            <dc:creator><![CDATA[wp{{tag}}]]></dc:creator>
            <wp:post_id>901</wp:post_id>
            <wp:post_name><![CDATA[photo-{{tag}}]]></wp:post_name>
            <wp:status><![CDATA[inherit]]></wp:status>
            <wp:post_parent>900</wp:post_parent>
            <wp:post_type><![CDATA[attachment]]></wp:post_type>
            <wp:attachment_url><![CDATA[{{imageUrl}}]]></wp:attachment_url>
          </item>
        </channel>
        </rss>
        """;
}
