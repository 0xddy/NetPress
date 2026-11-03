using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Transfer;

namespace NetPress.Contents.Tests;

/// <summary>注册字段通过公开 WordPress postmeta 导入、校验及往返；复杂字段继续只走本站备份。</summary>
public sealed class WxrFieldTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 已声明标量经公开元数据安全往返且专用备份优先()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        XNamespace wp = "http://wordpress.org/export/1.2/";
        var document = XDocument.Parse("""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/"><channel>
            <title>字段迁移</title><link>https://example.invalid</link><wp:wxr_version>1.2</wp:wxr_version>
            <item><title>公开字段</title><wp:post_id>0</wp:post_id><wp:post_type>event</wp:post_type>
            <wp:post_name>scalar-native</wp:post_name><wp:status>draft</wp:status></item>
            </channel></rss>
            """);
        XElement Item(XDocument input) => input.Descendants("item").Single();
        void Meta(XDocument input, string key, string value) => Item(input).Add(new XElement(wp + "postmeta",
            new XElement(wp + "meta_key", key), new XElement(wp + "meta_value", value)));
        XElement MetaElement(XDocument input, string key) => Item(input).Elements(wp + "postmeta")
            .Single(meta => meta.Element(wp + "meta_key")!.Value == key).Element(wp + "meta_value")!;
        async Task<WxrImportReport> Import(XDocument input, string slug)
        {
            Item(input).Element(wp + "post_name")!.Value = slug;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input.ToString()));
            return await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), Ct);
        }
        async Task<XDocument> Export(string slug)
        {
            using var stream = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(stream, new WxrExportOptions(), Ct);
            var output = XDocument.Parse(Encoding.UTF8.GetString(stream.ToArray()));
            output.Descendants("item").Where(item => item.Element(wp + "post_name")?.Value != slug).Remove();
            Item(output).Element(wp + "post_id")!.Value = "0";
            return output;
        }

        Meta(document, "starts_at", "2026-11-01T19:00:00+08:00");
        Meta(document, "on_date", "2026-11-01");
        Meta(document, "venue", "公开地点");
        Meta(document, "capacity", "120");
        Meta(document, "price", "99.50");
        Meta(document, "featured", "0");
        Meta(document, "kind", "talk");
        Meta(document, "contact", " Host@Example.com ");
        Meta(document, "site", "https://example.invalid/event");
        Meta(document, "color", "#ABCDEF");
        Meta(document, "notes", "<p>备注 <strong>加粗</strong></p><script>bad()</script>");
        Meta(document, "plain", "第一行\n第二行");
        Meta(document, "plain", "重复值不能覆盖首项");
        Meta(document, "unknown", "未声明");
        Meta(document, "_private", "私有值");
        Meta(document, "_netpress_fields", """
            {"venue":"备份地点","tags":["a","c"],"speakers":[{"type":"post","id":71}],"poster":81,"unknown":"备份未知","_private":"备份私有"}
            """);
        var report = await Import(document, "scalar-native");
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var imported = (await contents.FindAsync("event", "scalar-native", Ct))!;
        var fields = imported.Fields;
        Assert.Equal("备份地点", fields["venue"].GetString());
        Assert.Equal("第一行\n第二行", fields["plain"].GetString());
        Assert.Equal(120, fields["capacity"].GetInt32());
        Assert.Equal(99.5m, fields["price"].GetDecimal());
        Assert.False(fields["featured"].GetBoolean());
        Assert.Equal("2026-11-01T19:00:00.0000000+08:00", fields["starts_at"].GetString());
        Assert.Equal("2026-11-01", fields["on_date"].GetString());
        Assert.Equal("talk", fields["kind"].GetString());
        Assert.Equal("Host@Example.com", fields["contact"].GetString());
        Assert.Equal("https://example.invalid/event", fields["site"].GetString());
        Assert.Equal("#abcdef", fields["color"].GetString());
        Assert.Equal("<p>备注 <strong>加粗</strong></p>", fields["notes"].GetString());
        Assert.False(fields.ContainsKey("unknown"));
        Assert.False(fields.ContainsKey("_private"));
        Assert.Equal(71, fields["speakers"][0].GetProperty("id").GetInt32());
        Assert.Equal(81, fields["poster"].GetInt32());

        var exported = await Export(imported.Slug);
        Assert.Equal("", MetaElement(exported, "featured").Value);
        Assert.Equal("120", MetaElement(exported, "capacity").Value);
        Assert.Equal("备份地点", MetaElement(exported, "venue").Value);
        var keys = Item(exported).Elements(wp + "postmeta").Select(meta => meta.Element(wp + "meta_key")!.Value).ToArray();
        Assert.DoesNotContain("tags", keys);
        Assert.DoesNotContain("speakers", keys);
        Assert.DoesNotContain("poster", keys);
        Assert.DoesNotContain("unknown", keys);
        Assert.DoesNotContain("_private", keys);
        var backup = JsonNode.Parse(MetaElement(exported, "_netpress_fields").Value)!;
        foreach (var key in new[] { "tags", "speakers", "poster" })
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(fields[key].GetRawText()), backup[key]));

        // 去除本站备份后，所有普通标量仍可恢复；复杂公开值不进入字段保存管线。
        Item(exported).Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")!.Value.StartsWith('_')).Remove();
        Meta(exported, "tags", "a");
        Meta(exported, "speakers", "71");
        Meta(exported, "poster", "81");
        report = await Import(exported, "scalar-public");
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("event", "scalar-public", Ct))!;
        foreach (var (key, value) in fields.Where(pair => pair.Key is not ("tags" or "speakers" or "poster")))
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(value.GetRawText()), JsonNode.Parse(restored.Fields[key].GetRawText())), key);
        Assert.False(restored.Fields.ContainsKey("tags"));
        Assert.False(restored.Fields.ContainsKey("speakers"));
        Assert.False(restored.Fields.ContainsKey("poster"));

        MetaElement(exported, "featured").Value = "1";
        report = await Import(exported, "scalar-true");
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        Assert.True((await contents.FindAsync("event", "scalar-true", Ct))!.Fields["featured"].GetBoolean());
        Assert.Equal("1", MetaElement(await Export("scalar-true"), "featured").Value);

        // 原生 WP 空字符串与 0 都表示假，超出注册范围的数值仍被拒绝。
        MetaElement(exported, "featured").Value = "";
        MetaElement(exported, "capacity").Value = "-1";
        report = await Import(exported, "scalar-invalid");
        Assert.Equal(0, report.Contents);
        Assert.Contains(report.Problems, problem => problem.Contains("capacity", StringComparison.Ordinal));
        Assert.Null(await contents.FindAsync("event", "scalar-invalid", Ct));
    }
}
