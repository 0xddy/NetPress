using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Transfer;

namespace NetPress.Contents.Tests;

/// <summary>注册字段的公开元数据与备份往返，跨站引用只能由本次导入映射恢复。</summary>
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
        Assert.Contains(report.Problems, problem => problem.Contains("speakers", StringComparison.Ordinal));
        Assert.Contains(report.Problems, problem => problem.Contains("poster", StringComparison.Ordinal));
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
        Assert.False(fields.ContainsKey("speakers"));
        Assert.False(fields.ContainsKey("poster"));

        var exported = await Export(imported.Slug);
        Assert.Equal("", MetaElement(exported, "featured").Value);
        Assert.Equal("120", MetaElement(exported, "capacity").Value);
        Assert.Equal("备份地点", MetaElement(exported, "venue").Value);
        var keys = Item(exported).Elements(wp + "postmeta").Select(meta => meta.Element(wp + "meta_key")!.Value).ToArray();
        Assert.Equal(2, keys.Count(key => key == "tags"));
        Assert.DoesNotContain("speakers", keys);
        Assert.DoesNotContain("poster", keys);
        Assert.DoesNotContain("unknown", keys);
        Assert.DoesNotContain("_private", keys);
        var backup = JsonNode.Parse(MetaElement(exported, "_netpress_fields").Value)!;
        foreach (var key in new[] { "tags" })
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(fields[key].GetRawText()), backup[key]));

        // 公开多选既可按行保存，也可用一行 PHP 数组；重复选项保留原始顺序。
        Item(exported).Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")!.Value.StartsWith('_')).Remove();
        Meta(exported, "tags", """a:2:{i:0;s:1:"b";i:1;s:1:"a";}""");
        Meta(exported, "speakers", "71");
        Meta(exported, "poster", "81");
        report = await Import(exported, "scalar-public");
        Assert.Equal(1, report.Contents);
        Assert.Contains(report.Problems, problem => problem.Contains("speakers", StringComparison.Ordinal));
        Assert.Contains(report.Problems, problem => problem.Contains("poster", StringComparison.Ordinal));
        var restored = (await contents.FindAsync("event", "scalar-public", Ct))!;
        foreach (var (key, value) in fields.Where(pair => pair.Key is not ("tags" or "speakers" or "poster")))
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(value.GetRawText()), JsonNode.Parse(restored.Fields[key].GetRawText())), key);
        Assert.Equal(["a", "c", "b", "a"], restored.Fields["tags"].EnumerateArray().Select(value => value.GetString()));
        Assert.False(restored.Fields.ContainsKey("speakers"));
        Assert.False(restored.Fields.ContainsKey("poster"));

        MetaElement(exported, "featured").Value = "1";
        report = await Import(exported, "scalar-true");
        Assert.Equal(1, report.Contents);
        Assert.Contains(report.Problems, problem => problem.Contains("speakers", StringComparison.Ordinal));
        Assert.Contains(report.Problems, problem => problem.Contains("poster", StringComparison.Ordinal));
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

    [Fact]
    public async Task 跨站公开及备份字段按源映射恢复引用且前向环重复导入不污染本地内容()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin), typeof(WxrReferenceFieldsPlugin)],
            configure: null, theme: null, themesPath: null, install: true, Ct,
            hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<IAttachmentFetcher>(new FieldFetcher()))));
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var local = (await contents.SaveAsync(new ContentDraft("post") { Title = "本地同号内容", Slug = "local-collision" }, Ct)).Content!;
        var localOnly = (await contents.SaveAsync(new ContentDraft("post") { Title = "仅本地存在", Slug = "local-only" }, Ct)).Content!;
        var sourcePost = local.Id;
        const long sourceMedia = 81001;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XElement Meta(string key, string value) => new(wp + "postmeta", new XElement(wp + "meta_key", key), new XElement(wp + "meta_value", value));
        XElement Item(long id, string type, string slug, params XElement[] meta) => new("item",
            new XElement("title", slug), new XElement(wp + "post_id", id), new XElement(wp + "post_name", slug),
            new XElement(wp + "post_type", type), new XElement(wp + "status", "draft"), meta);
        string Php(string text) => $"s:{Encoding.UTF8.GetByteCount(text)}:\"{text}\";";
        const string serializedText = """a:1:{i:0;s:4:"😀";}""";
        var publicItem = Item(50001, "event", "public-references",
            Meta("starts_at", "2026-11-01T19:00:00+08:00"), Meta("capacity", sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Meta("speakers", $"a:4:{{i:0;i:{sourcePost};i:1;i:999999;i:2;i:50001;i:3;i:{sourcePost};}}"),
            Meta("poster", sourceMedia.ToString(System.Globalization.CultureInfo.InvariantCulture)), Meta("plain", Php(serializedText)));
        var backupItem = Item(50002, "wxr-reference", "backup-references",
            Meta("single", localOnly.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Meta("many", "999999"), Meta("picture", "999999"),
            Meta("_netpress_fields", JsonSerializer.Serialize(new
            {
                single = new { type = "post", id = sourcePost },
                many = new[] { new { type = "post", id = sourcePost }, new { type = "event", id = sourcePost } },
                picture = sourceMedia,
                pictures = new[] { new { type = "media", id = sourceMedia } },
                number = sourcePost,
            })));
        var textValue = Php("😀");
        var plainItem = Item(50003, "wxr-reference", "public-native-values",
            Meta("single", Php(sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            Meta("many", sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture)), Meta("many", Php(sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            Meta("picture", sourceMedia.ToString(System.Globalization.CultureInfo.InvariantCulture)), Meta("pictures", $"a:2:{{i:0;i:{sourceMedia};i:1;i:{sourcePost};}}"),
            Meta("labels", """a:3:{i:0;s:4:"😀";i:1;s:1:"a";i:2;s:4:"😀";}"""), Meta("labels", "a"),
            Meta("text", Php(textValue)), Meta("number", sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var missing = Item(50004, "wxr-reference", "missing-and-wrong-type",
            Meta("single", localOnly.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), Meta("many", "50001"), Meta("picture", sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var sourceIdText = sourcePost.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var required = Item(50005, "wxr-required", "required-forward", Meta("required_post", sourceIdText), Meta("required_many", sourceIdText));
        var requiredMissing = Item(50006, "wxr-required", "required-missing", Meta("required_post", sourceIdText),
            Meta("required_many", sourceIdText), Meta("required_many", localOnly.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var cycleA = Item(50007, "wxr-reference", "optional-cycle-a", Meta("peer", "50008"));
        var cycleB = Item(50008, "wxr-reference", "optional-cycle-b", Meta("peer", "50007"));
        var target = Item(sourcePost, "post", "source-post");
        var attachment = Item(sourceMedia, "attachment", "source-picture", new XElement(wp + "attachment_url", "https://source.invalid/picture.png"));
        var feed = new XDocument(new XElement("rss", new XAttribute("version", "2.0"), new XAttribute(XNamespace.Xmlns + "wp", wp),
            new XElement("channel", new XElement(wp + "wxr_version", "1.2"), new XElement(wp + "base_site_url", "https://source.invalid"),
                publicItem, backupItem, plainItem, missing, required, requiredMissing, cycleA, cycleB, target, attachment)));
        async Task<WxrImportReport> Import(XDocument document, bool media = true)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            return await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FetchAttachments = media }, Ct);
        }
        async Task<Content> Find(string type, string slug) => (await contents.FindAsync(type, slug, Ct))!;
        var report = await Import(feed);
        Assert.Equal(8, report.Contents);
        Assert.Equal(1, report.Media);
        Assert.Contains(report.Problems, problem => problem.Contains("required_many", StringComparison.Ordinal));
        Assert.Null(await contents.FindAsync("wxr-required", "required-missing", Ct));
        var mappedPost = await Find("post", "source-post");
        var mappedMedia = await Find("media", "source-picture");
        Assert.NotEqual(sourcePost, mappedPost.Id);
        Assert.NotEqual(sourceMedia, mappedMedia.Id);
        var actual = await Find("event", "public-references");
        Assert.Equal([mappedPost.Id, mappedPost.Id], actual.Fields["speakers"].EnumerateArray().Select(value => value.GetProperty("id").GetInt64()));
        Assert.Equal(mappedMedia.Id, actual.Fields["poster"].GetInt64());
        Assert.Equal(sourcePost, actual.Fields["capacity"].GetInt64());
        Assert.Equal(serializedText, actual.Fields["plain"].GetString());
        var backup = await Find("wxr-reference", "backup-references");
        Assert.Equal(mappedPost.Id, backup.Fields["single"].GetProperty("id").GetInt64());
        Assert.Equal([mappedPost.Id], backup.Fields["many"].EnumerateArray().Select(value => value.GetProperty("id").GetInt64()));
        Assert.Equal(mappedMedia.Id, backup.Fields["picture"].GetInt64());
        Assert.Equal(mappedMedia.Id, backup.Fields["pictures"][0].GetProperty("id").GetInt64());
        Assert.Equal(sourcePost, backup.Fields["number"].GetInt64());
        var native = await Find("wxr-reference", "public-native-values");
        Assert.Equal(mappedPost.Id, native.Fields["single"].GetProperty("id").GetInt64());
        Assert.Equal([mappedPost.Id, mappedPost.Id], native.Fields["many"].EnumerateArray().Select(value => value.GetProperty("id").GetInt64()));
        Assert.Equal(mappedMedia.Id, native.Fields["picture"].GetInt64());
        Assert.Equal([mappedMedia.Id], native.Fields["pictures"].EnumerateArray().Select(value => value.GetProperty("id").GetInt64()));
        Assert.Equal(["😀", "a", "😀", "a"], native.Fields["labels"].EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(textValue, native.Fields["text"].GetString());
        using (var nativeExport = new MemoryStream())
        {
            await services.GetRequiredService<IWxrExporter>().ExportAsync(nativeExport, new WxrExportOptions(), Ct);
            var xml = XDocument.Parse(Encoding.UTF8.GetString(nativeExport.ToArray()));
            var values = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == native.Slug);
            Assert.Equal(Php(textValue), values.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "text").Element(wp + "meta_value")!.Value);
        }
        var skipped = await Find("wxr-reference", "missing-and-wrong-type");
        foreach (var name in new[] { "single", "many", "picture" })
            Assert.False(skipped.Fields.ContainsKey(name));
        Assert.Equal(mappedPost.Id, (await Find("wxr-required", "required-forward")).Fields["required_post"].GetProperty("id").GetInt64());
        var a = await Find("wxr-reference", "optional-cycle-a");
        var b = await Find("wxr-reference", "optional-cycle-b");
        Assert.Equal(b.Id, a.Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(a.Id, b.Fields["peer"].GetProperty("id").GetInt64());

        // 重复导入不重写作者已改过的字段，也不把本地同号记录当作源映射。
        var edited = native.ToDraft() with { Fields = FieldTypeTests.Fields(("text", "\"作者保留\"")) };
        Assert.False((await contents.SaveAsync(edited, Ct)).Vetoed);
        var again = await Import(feed);
        Assert.Equal(0, again.Contents);
        Assert.Equal("作者保留", (await Find("wxr-reference", "public-native-values")).Fields["text"].GetString());
        Assert.False((await Find("wxr-reference", "public-native-values")).Fields.ContainsKey("single"));
        Assert.Equal(b.Id, (await Find("wxr-reference", "optional-cycle-a")).Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal("本地同号内容", (await contents.GetAsync(local.Id, Ct))!.Title);
        Assert.Equal("仅本地存在", (await contents.GetAsync(localOnly.Id, Ct))!.Title);

        // 目标站恰有同号且类型正确的文章及媒体，缺少本批源项时仍不能套用。
        var collisions = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp),
            new XElement("channel", new XElement(wp + "wxr_version", "1.2"),
                Item(90001, "wxr-reference", "local-id-only", Meta("single", mappedPost.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    Meta("picture", mappedMedia.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))))));
        var collisionsReport = await Import(collisions);
        Assert.Equal(1, collisionsReport.Contents);
        var collisionsContent = await Find("wxr-reference", "local-id-only");
        Assert.False(collisionsContent.Fields.ContainsKey("single"));
        Assert.False(collisionsContent.Fields.ContainsKey("picture"));
        Assert.Contains(collisionsReport.Problems, problem => problem.Contains("single", StringComparison.Ordinal));
        Assert.Contains(collisionsReport.Problems, problem => problem.Contains("picture", StringComparison.Ordinal));

        // 重新导出仅靠公开 meta 往返：引用映射到本批目标，普通整数保持数值而不误重映射。
        using var exportedStream = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(exportedStream, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(exportedStream.ToArray()));
        var publicSource = exported.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == "public-native-values");
        Assert.Equal("作者保留", publicSource.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "text").Element(wp + "meta_value")!.Value);
        exported.Descendants(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")!.Value.StartsWith('_')).Remove();
        foreach (var item in exported.Descendants("item"))
            item.Element(wp + "post_name")!.Value += "-public-copy";
        report = await Import(exported);
        var copied = await Find("wxr-reference", "backup-references-public-copy");
        var copiedPost = await Find("post", "source-post-public-copy");
        var copiedMedia = await contents.GetAsync(copied.Fields["picture"].GetInt64(), Ct);
        Assert.NotNull(copiedMedia);
        Assert.Equal("media", copiedMedia.Type);
        Assert.Equal(1, report.Media);
        Assert.NotEqual(mappedMedia.Id, copiedMedia.Id);
        Assert.Equal(copiedPost.Id, copied.Fields["single"].GetProperty("id").GetInt64());
        Assert.NotEqual(mappedPost.Id, copiedPost.Id);
        Assert.Equal(copiedMedia.Id, copied.Fields["picture"].GetInt64());
        Assert.Equal(sourcePost, copied.Fields["number"].GetInt64());
        Assert.Equal(serializedText, (await Find("event", "public-references-public-copy")).Fields["plain"].GetString());
    }

    /// <summary>本场景只补现有活动没有的单引用、媒体多关联与必填前向字段。</summary>
    public sealed class WxrReferenceFieldsPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.ContentTypes.Add("wxr-reference", type => type.Label("字段引用样本").Supports(ContentFeature.Title | ContentFeature.Body)
                .Fields(fields => fields.Relation("single", "单引用", "post").Relation("many", "多引用", "post", multiple: true)
                    .Media("picture", "图片").Relation("pictures", "图片集合", "media", multiple: true)
                    .Relation("peer", "同类型引用", "wxr-reference").Integer("number", "普通整数")
                    .Select("labels", "选项", ["😀", "a"], multiple: true).Textarea("text", "文本")));
            shell.ContentTypes.Add("wxr-required", type => type.Label("必填引用样本").Supports(ContentFeature.Title)
                .Fields(fields => fields.Relation("required_post", "必填文章", "post", required: true)
                    .Relation("required_many", "必填多个文章", "post", required: true, multiple: true)));
        }
    }

    private sealed class FieldFetcher : IAttachmentFetcher
    {
        public Task<FetchedAttachment?> FetchAsync(Uri url, CancellationToken cancellationToken = default) =>
            Task.FromResult<FetchedAttachment?>(new FetchedAttachment(new MemoryStream(ApiClient.Pixel), url.Segments[^1], "image/png"));
    }

}
