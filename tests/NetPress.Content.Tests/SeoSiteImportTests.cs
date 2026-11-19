using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Plugins.SeoTools;
using NetPress.Transfer;

namespace NetPress.Contents.Tests;

public sealed class SeoSiteImportTests
{
    [Fact]
    public async Task 整站导入使用本地术语与已声明SEO字段并保留已有内容()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), new TypePluginSource.Entry(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)], cancellationToken: ct);
        var local = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "Field Guides", Slug = "field-guides" }, ct)).Term!;
        const string input = """
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/">
            <channel><title>Origin</title><wp:wxr_version>1.2</wp:wxr_version><wp:base_site_url>https://origin.example.test</wp:base_site_url>
            <wp:category><wp:term_id>9401</wp:term_id><wp:category_nicename>field-guides</wp:category_nicename><wp:cat_name>Field Guides</wp:cat_name></wp:category>
            <wp:category><wp:term_id>9402</wp:term_id><wp:category_nicename>other-guides</wp:category_nicename><wp:cat_name>Other Guides</wp:cat_name></wp:category>
            <item><title>Guide</title><wp:post_id>100</wp:post_id><wp:post_type>post</wp:post_type><wp:post_name>field-guide</wp:post_name><wp:status>draft</wp:status>
            <category domain="category" nicename="field-guides">Field Guides</category>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_title</wp:meta_key><wp:meta_value>Imported SEO title</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_focuskw</wp:meta_key><wp:meta_value>guide</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_canonical</wp:meta_key><wp:meta_value>https://origin.example.test/guide</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_primary_category</wp:meta_key><wp:meta_value>9401</wp:meta_value></wp:postmeta>
            </item>
            <item><title>Unmapped</title><wp:post_id>101</wp:post_id><wp:post_type>post</wp:post_type><wp:post_name>unmapped-guide</wp:post_name><wp:status>draft</wp:status>
            <category domain="category" nicename="field-guides">Field Guides</category>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_primary_category</wp:meta_key><wp:meta_value>9402</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_is_cornerstone</wp:meta_key><wp:meta_value>invalid</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_metadesc</wp:meta_key><wp:meta_value>First</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_metadesc</wp:meta_key><wp:meta_value>Second</wp:meta_value></wp:postmeta>
            </item></channel></rss>
            """;

        async Task<WxrImportReport> ImportAsync(string source)
        {
            await using var scope = site.ShellHost.Current.CreateScope();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source));
            return await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), ct);
        }

        var report = await ImportAsync(input);
        Assert.Equal(2, report.Contents);
        Assert.Contains(report.Problems, problem => problem.Contains("category", StringComparison.Ordinal));
        Assert.Contains(report.Problems, problem => problem.Contains("_yoast_wpseo_is_cornerstone", StringComparison.Ordinal));
        Assert.Contains(report.Problems, problem => problem.Contains("_yoast_wpseo_metadesc", StringComparison.Ordinal));
        await using (var scope = site.ShellHost.Current.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var content = (await store.FindAsync("post", "field-guide", ct))!;
            Assert.Equal("Imported SEO title", content.Fields["seo_title"].GetString());
            Assert.Equal("guide", content.Fields["seo_focus_keyphrase"].GetString());
            Assert.Equal("https://origin.example.test/guide", content.Fields["seo_canonical"].GetString());
            Assert.NotEqual(9401, local.Id);
            Assert.Equal(local.Id, content.Fields["seo_primary_category"].GetInt64());
            Assert.Contains(local.Id, content.Terms["category"]);
            Assert.Empty(content.CustomFields);
            var unmapped = (await store.FindAsync("post", "unmapped-guide", ct))!;
            Assert.False(unmapped.Fields.ContainsKey("seo_primary_category"));
            Assert.False(unmapped.Fields.ContainsKey("seo_cornerstone"));
            Assert.False(unmapped.Fields.ContainsKey("seo_description"));
        }

        var retry = await ImportAsync(input.Replace("Imported SEO title", "Unexpected replacement", StringComparison.Ordinal));
        Assert.Equal(0, retry.Contents);
        Assert.Equal(2, retry.Skipped);
        await using var readScope = site.ShellHost.Current.CreateScope();
        var saved = (await readScope.ServiceProvider.GetRequiredService<IContentStore>().FindAsync("post", "field-guide", ct))!;
        Assert.Equal("Imported SEO title", saved.Fields["seo_title"].GetString());
    }
}
