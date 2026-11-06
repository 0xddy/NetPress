using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>注册字段的公开元数据与备份往返，跨站引用只能由本次导入映射恢复。</summary>
public sealed class WxrFieldTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 已声明标量经公开元数据安全往返且专用备份优先()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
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
        Meta(document, "unknown", "");
        Meta(document, "unknown", "<script>文本()</script>😀\n下一行");
        const string serializedCustom = "s:4:\"😀\";";
        Meta(document, "serialized-custom", $"s:{Encoding.UTF8.GetByteCount(serializedCustom)}:\"{serializedCustom}\";");
        Meta(document, "footnotes", "[]");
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
        Assert.Equal(["未声明", "", "<script>文本()</script>😀\n下一行"], imported.CustomFields["unknown"]);
        Assert.Equal([serializedCustom], imported.CustomFields["serialized-custom"]);
        Assert.Equal(["serialized-custom", "unknown"], imported.CustomFields.Keys.Order(StringComparer.Ordinal));

        var exported = await Export(imported.Slug);
        Assert.Equal("", MetaElement(exported, "featured").Value);
        Assert.Equal("120", MetaElement(exported, "capacity").Value);
        Assert.Equal("备份地点", MetaElement(exported, "venue").Value);
        var keys = Item(exported).Elements(wp + "postmeta").Select(meta => meta.Element(wp + "meta_key")!.Value).ToArray();
        Assert.Equal(2, keys.Count(key => key == "tags"));
        Assert.DoesNotContain("speakers", keys);
        Assert.DoesNotContain("poster", keys);
        Assert.Equal(3, keys.Count(key => key == "unknown"));
        Assert.Equal($"s:{Encoding.UTF8.GetByteCount(serializedCustom)}:\"{serializedCustom}\";", MetaElement(exported, "serialized-custom").Value);
        Assert.DoesNotContain("_private", keys);
        var backup = JsonNode.Parse(MetaElement(exported, "_netpress_fields").Value)!;
        Assert.Null(backup["unknown"]);
        Assert.Null(backup["serialized-custom"]);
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
        foreach (var (key, values) in imported.CustomFields)
            Assert.Equal(values, restored.CustomFields[key]);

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
        await VerifyEditorNoteRoundTripsAsync(services, Export);
    }

    /// <summary>复用字段场景的站点，验证私有批注、公开保存标记与异常来源的整站往返。</summary>
    private static async Task VerifyEditorNoteRoundTripsAsync(IServiceProvider services, Func<string, Task<XDocument>> export)
    {
        var contents = services.GetRequiredService<IContentStore>();
        var notes = services.GetRequiredService<IEditorNoteStore>();
        var comments = services.GetRequiredService<ICommentStore>();
        var users = services.GetRequiredService<IUserDirectory>();
        var authorResult = await users.SaveAsync(new UserDraft
        {
            UserName = "wxr-note-author",
            Email = "wxr-note-author@example.com",
            DisplayName = "仅批注作者",
        }, "Note-Author-2026!", Ct);
        Assert.False(authorResult.Vetoed, string.Join("；", authorResult.Messages));
        var author = authorResult.User!;
        var mentionResult = await users.SaveAsync(new UserDraft
        {
            UserName = "wxr-mentioned-user",
            Email = "wxr-mentioned@example.com",
            DisplayName = "仅被提及者",
        }, "Note-Mentioned-2026!", Ct);
        Assert.False(mentionResult.Vetoed);
        var mentioned = mentionResult.User!;
        var replyBody = $"先于根导入的回复<span class=\"wp-note-mention user-{mentioned.Id}\">@仅被提及者</span>";

        var source = (await contents.SaveAsync(new ContentDraft("post") { Title = "批注来源", Slug = "note-source" }, Ct)).Content!;
        var first = await notes.SaveAsync(new CommentDraft(source.Id) { UserId = author.Id, Body = "第一根批注" }, Ct);
        var second = await notes.SaveAsync(new CommentDraft(source.Id) { UserId = author.Id, Body = "第二根批注" }, Ct);
        await notes.SaveAsync(new CommentDraft(source.Id) { UserId = author.Id, ParentId = first.Id, Body = replyBody }, Ct);
        first = await notes.SaveAsync(first.ToDraft() with { Status = CommentStatus.Approved }, Ct);
        first = await notes.SaveAsync(first.ToDraft() with { Status = CommentStatus.Pending }, Ct);
        first = await notes.SaveAsync(first.ToDraft() with { Status = CommentStatus.Approved }, Ct);
        var publicComment = await comments.SaveAsync(new CommentDraft(source.Id)
        {
            Imported = true,
            AuthorName = "公开访客",
            AuthorEmail = "visitor@example.com",
            Body = "普通评论",
            Status = CommentStatus.Approved,
        }, Ct);
        Assert.False(publicComment.Vetoed);
        string Marker(long id, string text) => $"<mark class=\"wp-note\" data-id=\"{id}\"><strong>{text}</strong></mark>";
        var firstHtml = Marker(first.Id, "第一锚点") + Marker(second.Id, "第二锚点") + "<mark>普通高亮</mark>";
        var plainCode = Marker(first.Id, "字面源码");
        var tree = BlockTree.Parse(new JsonObject
        {
            ["v"] = 1,
            ["blocks"] = new JsonArray(
                new JsonObject
                {
                    ["type"] = "core/group",
                    ["children"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "core/paragraph",
                            ["attrs"] = new JsonObject
                            {
                                ["text"] = firstHtml,
                                ["metadata"] = new JsonObject { ["noteId"] = new JsonArray(first.Id, second.Id), ["auditLabel"] = "批注段落", ["custom"] = new JsonObject { ["keep"] = true } },
                            },
                        },
                        new JsonObject
                        {
                            ["type"] = "core/heading",
                            ["attrs"] = new JsonObject { ["text"] = Marker(second.Id, "标题锚点"), ["metadata"] = new JsonObject { ["noteId"] = second.Id } },
                        },
                        new JsonObject
                        {
                            ["type"] = "core/table",
                            ["attrs"] = new JsonObject { ["rows"] = new JsonArray(new JsonObject { ["cells"] = new JsonArray(Marker(first.Id, "单元格锚点")) }) },
                        }),
                },
                new JsonObject { ["type"] = "core/code", ["attrs"] = new JsonObject { ["text"] = plainCode } }),
        }.ToJsonString());
        source = (await contents.SaveAsync(source.ToDraft() with { Body = tree }, Ct)).Content!;
        var originalNotes = (await notes.QueryAsync(source.Id, cancellationToken: Ct)).Items;
        Assert.Equal(6, originalNotes.Count);

        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var exported = await export(source.Slug);
        var item = exported.Descendants("item").Single();
        var exportedNotes = item.Elements(wp + "comment").Where(row => row.Element(wp + "comment_type")!.Value == "note").ToArray();
        var failures = new List<string>();
        void Check(bool success, string message)
        {
            if (!success)
                failures.Add(message);
        }
        Check(exportedNotes.Length == originalNotes.Count, "全部根、回复和状态记录均导出为 note");
        Check(exported.Descendants(wp + "author_login").Any(row => row.Value == author.UserName), "仅被批注引用的作者也应导出");
        Check(exportedNotes.Count(row => row.Elements(wp + "commentmeta").Any(meta => meta.Element(wp + "meta_value")?.Value == "resolved") && row.Element(wp + "comment_content")?.Value == "") == 2, "空正文 resolved 事件应保留");
        Check(item.Element(content + "encoded")!.Value.Contains("noteId", StringComparison.Ordinal), "公开区块保存注释包含批注引用");

        // 把回复来源 ID 改成小于根 ID，并把 XML 中的回复移到根之前，不能依赖数字或文档顺序。
        var reply = exportedNotes.Single(row => row.Element(wp + "comment_content")!.Value == replyBody);
        reply.Element(wp + "comment_id")!.Value = "900001";
        Check(exported.Descendants(wp + "author_login").Any(row => row.Value == mentioned.UserName), "仅被提及且未发批注的账户也应导出");
        exported.Descendants(wp + "author").Single(row => row.Element(wp + "author_login")!.Value == mentioned.UserName).Element(wp + "author_id")!.Value = "987650";
        reply.Element(wp + "comment_content")!.Value = replyBody.Replace("user-" + mentioned.Id, "user-987650", StringComparison.Ordinal);

        foreach (var row in exportedNotes.Where(row => row != reply))
        {
            var old = row.Element(wp + "comment_id")!.Value;
            row.Element(wp + "comment_id")!.Value = (900010 + long.Parse(old, System.Globalization.CultureInfo.InvariantCulture)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        var sourceIds = new Dictionary<long, long> { [first.Id] = 900010 + first.Id, [second.Id] = 900010 + second.Id };
        foreach (var row in exportedNotes.Where(row => row.Element(wp + "comment_parent")!.Value != "0"))
            row.Element(wp + "comment_parent")!.Value = sourceIds[long.Parse(row.Element(wp + "comment_parent")!.Value, System.Globalization.CultureInfo.InvariantCulture)].ToString(System.Globalization.CultureInfo.InvariantCulture);
        // 用结构化 JSON 同步 metadata，且让纯代码中的旧 ID 始终保持字面原文。
        JsonNode? ReplaceMarkers(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var html))
            {
                foreach (var (old, replacement) in sourceIds)
                    html = html.Replace($"data-id=\"{old}\"", $"data-id=\"{replacement}\"", StringComparison.Ordinal);
                return JsonValue.Create(html);
            }
            if (node is JsonArray array)
                return new JsonArray(array.Select(ReplaceMarkers).ToArray());
            if (node is JsonObject obj)
            {
                var result = new JsonObject();
                foreach (var (key, valueNode) in obj)
                    result[key] = ReplaceMarkers(valueNode);
                return result;
            }
            return node?.DeepClone();
        }
        var backupValue = item.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Element(wp + "meta_value")!;
        var backupTree = BlockTree.Parse(backupValue.Value);
        foreach (var block in backupTree.Flatten().Where(block => block.Type != "core/code"))
        {
            if (block.Attrs is not { } attrs)
                continue;
            var node = ReplaceMarkers(JsonNode.Parse(attrs.GetRawText()))!.AsObject();
            if (node["metadata"] is JsonObject metadata && metadata["noteId"] is { } ids)
            {
                metadata["noteId"] = ids is JsonArray array
                    ? new JsonArray(array.Select(id => JsonValue.Create(sourceIds[id!.GetValue<long>()])).ToArray<JsonNode?>())
                    : JsonValue.Create(sourceIds[ids.GetValue<long>()]);
            }
            block.Attrs = JsonSerializer.SerializeToElement(node);
        }
        backupValue.Value = backupTree.ToJson();
        var encoded = item.Element(content + "encoded")!;
        foreach (var (old, replacement) in sourceIds)
        {
            encoded.Value = encoded.Value.Replace($"data-id=\"{old}\"", $"data-id=\"{replacement}\"", StringComparison.Ordinal)
                .Replace($"\"noteId\":[{first.Id},{second.Id}]", $"\"noteId\":[{sourceIds[first.Id]},{sourceIds[second.Id]}]", StringComparison.Ordinal)
                .Replace($"\"noteId\":{second.Id}", $"\"noteId\":{sourceIds[second.Id]}", StringComparison.Ordinal);
        }
        reply.Remove();
        item.AddFirst(reply);

        async Task<WxrImportReport> Import(XDocument document)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            return await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), Ct);
        }
        XDocument Copy(string slug, long postId, bool publicOnly)
        {
            var document = new XDocument(exported);
            var copied = document.Descendants("item").Single();
            copied.Element(wp + "post_name")!.Value = slug;
            copied.Element(wp + "post_id")!.Value = postId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (publicOnly)
                copied.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")!.Value.StartsWith("_netpress_", StringComparison.Ordinal)).Remove();
            return document;
        }
        foreach (var publicOnly in new[] { false, true })
        {
            var slug = publicOnly ? "notes-public" : "notes-private";
            var document = Copy(slug, publicOnly ? 950002 : 950001, publicOnly);
            // 第二篇复用来源批注 ID，映射必须按文章隔离。
            var sibling = new XElement(document.Descendants("item").Single());
            sibling.Element(wp + "post_name")!.Value = slug + "-sibling";
            sibling.Element(wp + "post_id")!.Value = (publicOnly ? 950004 : 950003).ToString(System.Globalization.CultureInfo.InvariantCulture);
            document.Root!.Element("channel")!.Add(sibling);
            var report = await Import(document);
            Check(report.Contents == 2, slug + "：两篇正文均应创建：" + string.Join("；", report.Problems));
            foreach (var targetSlug in new[] { slug, slug + "-sibling" })
            {
                var restored = await contents.FindAsync("post", targetSlug, Ct);
                Check(restored is not null, targetSlug + "：正文存在");
                if (restored is null)
                    continue;
                var restoredNotes = (await notes.QueryAsync(restored.Id, cancellationToken: Ct)).Items;
                Check(restoredNotes.Count == 6, targetSlug + "：导入不应增加或丢失状态事件");
                var root = restoredNotes.SingleOrDefault(note => note.ParentId is null && note.Body == "第一根批注");
                var otherRoot = restoredNotes.SingleOrDefault(note => note.ParentId is null && note.Body == "第二根批注");
                Check(root is not null && otherRoot is not null, targetSlug + "：两个根批注存在");
                if (root is null || otherRoot is null)
                    continue;
                Check(root.Id != first.Id && otherRoot.Id != second.Id && root.Id != sourceIds[first.Id], targetSlug + "：批注 ID 重新分配");
                Check(root.Status == CommentStatus.Approved && otherRoot.Status == CommentStatus.Pending, targetSlug + "：解决状态保留");
                Check(restoredNotes.All(note => note.ContentId == restored.Id && note.UserId == author.Id && note.AuthorName == author.DisplayName), targetSlug + "：文章和作者归属保留");
                Check(restoredNotes.Any(note => note.Body == replyBody), targetSlug + "：提及的来源账户按用户映射恢复，不指向本站同号账户");
                Check(restoredNotes.Where(note => note.ParentId is not null).All(note => note.ParentId == root.Id), targetSlug + "：回复和事件按拓扑归属根");
                Check(restoredNotes.Count(note => note.Fields.TryGetValue("_wp_note_status", out var action) && action.GetString() == "resolved" && note.Body == "") == 2, targetSlug + "：空解决事件保留");
                Check(restoredNotes.Count(note => note.Fields.TryGetValue("_wp_note_status", out var action) && action.GetString() == "reopen") == 1, targetSlug + "：重开事件保留");
                Check(restoredNotes.Select(note => note.Id).SequenceEqual(restoredNotes.OrderBy(note => note.CreatedAt).ThenBy(note => note.Id).Select(note => note.Id)), targetSlug + "：查询顺序稳定");
                var visible = await comments.QueryAsync(CommentQuery.For(restored.Id), Ct);
                Check(visible.Total == 1 && visible.Items.SingleOrDefault()?.Body == "普通评论", targetSlug + "：普通评论查询排除全部批注");
                Check(await comments.GetAsync(root.Id, Ct) is null, targetSlug + "：已解决批注不能按公开评论读取");
                var paragraph = restored.Body.Flatten().SingleOrDefault(block => block.Type == "core/paragraph");
                var heading = restored.Body.Flatten().SingleOrDefault(block => block.Type == "core/heading");
                var table = restored.Body.Flatten().SingleOrDefault(block => block.Type == "core/table");
                Check(paragraph is not null && heading is not null && table is not null, targetSlug + "：嵌套已知区块保留");
                if (paragraph?.Attrs is { } paragraphAttrs)
                {
                    var metadata = JsonNode.Parse(paragraphAttrs.GetRawText())!["metadata"];
                    Check(JsonNode.DeepEquals(metadata?["noteId"], new JsonArray(root.Id, otherRoot.Id)), targetSlug + "：多个根引用映射到本篇新 ID");
                    Check(metadata?["auditLabel"]?.GetValue<string>() == "批注段落" && metadata?["custom"]?["keep"]?.GetValue<bool>() == true, targetSlug + "：其他 metadata 保留");
                    var html = paragraph.GetString("text") ?? "";
                    Check(html.Contains(Marker(root.Id, "第一锚点"), StringComparison.Ordinal) && html.Contains(Marker(otherRoot.Id, "第二锚点"), StringComparison.Ordinal) && html.Contains("<mark>普通高亮</mark>", StringComparison.Ordinal), targetSlug + "：行内锚点、strong 和普通高亮保留");
                }
                if (heading?.Attrs is { } headingAttrs)
                    Check(JsonNode.DeepEquals(JsonNode.Parse(headingAttrs.GetRawText())!["metadata"]?["noteId"], new JsonArray(otherRoot.Id)), targetSlug + "：标量引用规范为数组");
                Check(table?.Attrs is { } tableAttrs && tableAttrs.GetProperty("rows")[0].GetProperty("cells")[0].GetString() == Marker(root.Id, "单元格锚点"), targetSlug + "：表格递归改写锚点");
                Check(restored.Body.Flatten().Single(block => block.Type == "core/code").GetString("text") == plainCode, targetSlug + "：纯代码不改源码");
                var edited = (await contents.SaveAsync(restored.ToDraft() with { Body = BlockTree.FromText("作者本地保留正文") }, Ct)).Content!;
                await Import(document);
                Check((await contents.GetAsync(restored.Id, Ct))!.Body.ToJson() == edited.Body.ToJson(), targetSlug + "：重复导入不覆盖本地正文");
                Check((await notes.QueryAsync(restored.Id, cancellationToken: Ct)).Total == restoredNotes.Count, targetSlug + "：重复导入不重复批注");
            }
        }

        var broken = Copy("notes-broken", 950005, false);
        var brokenItem = broken.Descendants("item").Single();
        var brokenRows = brokenItem.Elements(wp + "comment").Where(row => row.Element(wp + "comment_type")!.Value == "note").ToArray();
        var duplicateRoot = brokenRows.Single(row => row.Element(wp + "comment_id")!.Value == sourceIds[first.Id].ToString(System.Globalization.CultureInfo.InvariantCulture));
        brokenItem.Add(new XElement(duplicateRoot));
        brokenRows.Single(row => row.Element(wp + "comment_id")!.Value == sourceIds[second.Id].ToString(System.Globalization.CultureInfo.InvariantCulture)).Remove();
        var invalid = new XElement(duplicateRoot);
        invalid.Element(wp + "comment_id")!.Value = "0";
        brokenItem.Add(invalid);
        foreach (var (id, parent) in new[] { (900101L, 900102L), (900102L, 900101L) })
        {
            var cycle = new XElement(duplicateRoot);
            cycle.Element(wp + "comment_id")!.Value = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            cycle.Element(wp + "comment_parent")!.Value = parent.ToString(System.Globalization.CultureInfo.InvariantCulture);
            brokenItem.Add(cycle);
        }
        // 引用本机真实存在的同号根批注，却不提供可成功导入的来源根；不得回退成本站引用。
        var brokenBackup = brokenItem.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Element(wp + "meta_value")!;
        var brokenTree = BlockTree.Parse(brokenBackup.Value);
        var brokenSourceParagraph = brokenTree.Flatten().Single(block => block.Type == "core/paragraph");
        var brokenSourceAttrs = JsonNode.Parse(brokenSourceParagraph.Attrs!.Value.GetRawText())!.AsObject();
        brokenSourceAttrs["text"] = firstHtml;
        brokenSourceAttrs["metadata"]!["noteId"] = new JsonArray(first.Id, second.Id);
        brokenSourceParagraph.Attrs = JsonSerializer.SerializeToElement(brokenSourceAttrs);
        brokenBackup.Value = brokenTree.ToJson();
        var brokenReport = await Import(broken);
        Check(brokenReport.Problems.Any(problem => problem.Contains("重复或无效", StringComparison.Ordinal)) && brokenReport.Problems.Any(problem => problem.Contains("根引用缺失或成环", StringComparison.Ordinal)), "异常来源 ID 和缺失父记录必须报告");
        var brokenPost = (await contents.FindAsync("post", "notes-broken", Ct))!;
        Check((await notes.QueryAsync(brokenPost.Id, cancellationToken: Ct)).Total == 0, "歧义及缺根批注不能导入");
        Check((await comments.QueryAsync(CommentQuery.For(brokenPost.Id), Ct)).Total == 1, "异常批注绝不转成公开评论");
        var brokenParagraph = brokenPost.Body.Flatten().Single(block => block.Type == "core/paragraph");
        var brokenMetadata = JsonNode.Parse(brokenParagraph.Attrs!.Value.GetRawText())!["metadata"];
        Check(brokenMetadata?["noteId"] is null && brokenMetadata?["custom"]?["keep"]?.GetValue<bool>() == true, "失去根引用时只移除 noteId");
        var brokenHtml = brokenParagraph.GetString("text") ?? "";
        Check(!brokenHtml.Contains("wp-note", StringComparison.Ordinal) && brokenHtml.Contains("<strong>第一锚点</strong>", StringComparison.Ordinal) && brokenHtml.Contains("<mark>普通高亮</mark>", StringComparison.Ordinal), "缺失批注只剥包装并保留普通格式");
        Check((await notes.GetAsync(source.Id, first.Id, Ct))?.Body == "第一根批注", "异常来源不能误改本站同号批注");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task 跨站公开及备份字段按源映射恢复引用且前向环重复导入不污染本地内容()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin), typeof(WxrReferenceFieldsPlugin)],
            configure: null, theme: null, themesPath: null, install: true, Ct,
            hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
                shell.AddSingleton<IAttachmentFetcher>(new FieldFetcher()).AddSingleton<CycleObserver>())));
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
        var edited = native.ToDraft() with
        {
            Fields = FieldTypeTests.Fields(("text", "\"作者保留\"")),
            CustomFields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["本地备注"] = ["作者保留", "", "😀"] },
        };
        Assert.False((await contents.SaveAsync(edited, Ct)).Vetoed);
        Assert.False((await contents.SaveAsync(mappedMedia.ToDraft() with { Title = "附件已改名", Slug = "renamed-picture" }, Ct)).Vetoed);
        var again = await Import(feed);
        Assert.Equal(0, again.Media);
        Assert.Equal(mappedMedia.Id, (await Find("media", "renamed-picture")).Id);
        Assert.Equal(0, again.Contents);
        Assert.Equal("作者保留", (await Find("wxr-reference", "public-native-values")).Fields["text"].GetString());
        Assert.Equal(["作者保留", "", "😀"], (await Find("wxr-reference", "public-native-values")).CustomFields["本地备注"]);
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

        // 组创建只准备新草稿；目标站真实 ID 可用于 A↔B 与 self，索引与普通保存共用主键序列。
        var groups = services.GetRequiredService<IContentGroupCreator>();
        var observer = services.GetRequiredService<CycleObserver>();
        ContentDraft CycleDraft(string slug, long peer, string type = "wxr-cycle") => new("wxr-cycle")
        {
            Title = slug,
            Slug = slug,
            Status = ContentStatus.Published,
            Fields = FieldTypeTests.Fields(("peer", $$"""{"type":"{{type}}","id":{{peer}}}""")),
        };
        observer.Expect("service-pair-a", "service-pair-b");
        var pair = await groups.CreateGroupAsync(2, ids => [CycleDraft("service-pair-a", ids[1]), CycleDraft("service-pair-b", ids[0])], Ct);
        Assert.All(pair, content => Assert.Equal("wxr-cycle", content.Type));
        Assert.Equal(pair[1].Id, pair[0].Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(pair[0].Id, pair[1].Fields["peer"].GetProperty("id").GetInt64());
        observer.Expect("service-self");
        var self = Assert.Single(await groups.CreateGroupAsync(1, ids => [CycleDraft("service-self", ids[0])], Ct));
        Assert.Equal(self.Id, self.Fields["peer"].GetProperty("id").GetInt64());
        var indexed = await contents.QueryAsync(ContentQuery.For("wxr-cycle").WhereField("peer", FieldOp.Equal, pair[1].Id), Ct);
        Assert.Equal(pair[0].Id, Assert.Single(indexed.Items).Id);
        Assert.Equal(6, observer.Notices.Count);
        Assert.All(observer.Notices, notice => Assert.True(notice.CompleteGroupVisible, notice.Slug));
        Assert.Equal(3, observer.Notices.Count(notice => notice.Event == "Saved"));
        Assert.Equal(3, observer.Notices.Count(notice => notice.Event == "Published"));

        // 后一条字段类型不符或 Saving 否决，都回滚先前写入和字段索引，不发保存/发布通知。
        observer.Notices.Clear();
        await Assert.ThrowsAsync<ContentException>(() => groups.CreateGroupAsync(2,
            ids => [CycleDraft("service-invalid-a", ids[1]), CycleDraft("service-invalid-b", local.Id, "post")], Ct));
        observer.VetoSlugs.Add("service-veto-b");
        long vetoTarget = 0;
        await Assert.ThrowsAsync<ContentException>(() => groups.CreateGroupAsync(2, ids =>
        {
            vetoTarget = ids[1];
            return [CycleDraft("service-veto-a", ids[1]), CycleDraft("service-veto-b", ids[0])];
        }, Ct));
        Assert.Contains("service-veto-b", observer.Saving);
        foreach (var slug in new[] { "service-invalid-a", "service-invalid-b", "service-veto-a", "service-veto-b" })
            Assert.Null(await contents.FindAsync("wxr-cycle", slug, Ct));
        Assert.Empty((await contents.QueryAsync(ContentQuery.For("wxr-cycle").WhereField("peer", FieldOp.Equal, vetoTarget), Ct)).Items);
        Assert.Empty(observer.Notices);
        var afterRollback = (await contents.SaveAsync(new ContentDraft("post") { Title = "回滚后普通保存", Slug = "service-after" }, Ct)).Content!;
        Assert.True(afterRollback.Id > pair.Append(self).Max(content => content.Id));
        Assert.Equal(afterRollback, await contents.GetAsync(afterRollback.Id, Ct));

        // 真实导入按必填引用分组：有效环及其下游独立提交，否决环和缺失目标不会借用本地同号记录。
        XElement CycleItem(long id, string slug, long peer)
        {
            var item = Item(id, "wxr-cycle", slug, Meta("peer", peer.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            item.Element(wp + "status")!.Value = "publish";
            return item;
        }
        observer.Expect("import-pair-a", "import-pair-b");
        observer.Expect("import-self");
        observer.Expect("import-downstream");
        observer.Expect("import-veto-a", "import-veto-b");
        observer.Expect("import-veto-downstream");
        observer.VetoSlugs.Add("import-veto-b");
        var cycles = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp),
            new XElement("channel", new XElement(wp + "wxr_version", "1.2"), new XElement(wp + "base_site_url", "https://cycles.invalid"),
                CycleItem(92004, "import-downstream", sourcePost), CycleItem(92008, "import-veto-downstream", 92005),
                CycleItem(sourcePost, "import-pair-a", 92002), CycleItem(92002, "import-pair-b", sourcePost),
                CycleItem(92003, "import-self", 92003), CycleItem(92005, "import-veto-a", 92006),
                CycleItem(92006, "import-veto-b", 92005), CycleItem(92007, "import-missing", localOnly.Id))));
        var cycleReport = await Import(cycles, media: false);
        Assert.Equal(4, cycleReport.Contents);
        var importedA = await Find("wxr-cycle", "import-pair-a");
        var importedB = await Find("wxr-cycle", "import-pair-b");
        var importedSelf = await Find("wxr-cycle", "import-self");
        Assert.NotEqual(local.Id, importedA.Id);
        Assert.Equal(importedB.Id, importedA.Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(importedA.Id, importedB.Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(importedSelf.Id, importedSelf.Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(importedA.Id, (await Find("wxr-cycle", "import-downstream")).Fields["peer"].GetProperty("id").GetInt64());
        foreach (var slug in new[] { "import-veto-a", "import-veto-b", "import-veto-downstream", "import-missing" })
            Assert.Null(await contents.FindAsync("wxr-cycle", slug, Ct));
        Assert.Contains("import-veto-b", observer.Saving);
        Assert.Contains(cycleReport.Problems, problem => problem.Contains("import-veto", StringComparison.Ordinal));
        Assert.Contains(cycleReport.Problems, problem => problem.Contains("import-missing", StringComparison.Ordinal));
        Assert.Equal(8, observer.Notices.Count);
        Assert.All(observer.Notices, notice => Assert.True(notice.CompleteGroupVisible, notice.Slug));

        // 清除否决后重试只补原先失败的分量，已存在环上的作者修改保留；再次导入完全幂等。
        var authorEdit = (await contents.SaveAsync(importedA.ToDraft() with { Title = "作者保留的环标题", Body = BlockTree.FromText("作者保留的环正文") }, Ct)).Content!;
        observer.Notices.Clear();
        observer.VetoSlugs.Remove("import-veto-b");
        var retry = await Import(cycles, media: false);
        Assert.Equal(3, retry.Contents);
        Assert.Equal(authorEdit, await Find("wxr-cycle", "import-pair-a"));
        var retriedA = await Find("wxr-cycle", "import-veto-a");
        var retriedB = await Find("wxr-cycle", "import-veto-b");
        Assert.Equal(retriedB.Id, retriedA.Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(retriedA.Id, retriedB.Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(retriedA.Id, (await Find("wxr-cycle", "import-veto-downstream")).Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(6, observer.Notices.Count);
        Assert.All(observer.Notices, notice => Assert.True(notice.CompleteGroupVisible, notice.Slug));
        observer.Notices.Clear();
        Assert.Equal(0, (await Import(cycles, media: false)).Contents);
        Assert.Empty(observer.Notices);
        Assert.Null(await contents.FindAsync("wxr-cycle", "import-missing", Ct));
        Assert.Equal("本地同号内容", (await contents.GetAsync(local.Id, Ct))!.Title);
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
            shell.ContentTypes.Add("wxr-cycle", type => type.Label("必填引用环样本").Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Revisions)
                .Fields(fields => fields.Relation("peer", "必填同类型引用", "wxr-cycle", required: true, indexed: true)));
            shell.Hooks.On(ContentHooks.Saving.For("wxr-cycle"), static (saving, context) =>
            {
                var observer = context.Services.GetRequiredService<CycleObserver>();
                observer.Saving.Add(saving.Draft.Slug!);
                if (observer.VetoSlugs.Contains(saving.Draft.Slug!))
                    saving.Veto("必填环场景中的 Saving 否决");
                return ValueTask.CompletedTask;
            }, id: "cycle-veto");
            shell.Hooks.On(ContentHooks.Saved.For("wxr-cycle"), static (saved, context) => ObserveCycle("Saved", saved.Content, context), id: "cycle-saved");
            shell.Hooks.On(ContentHooks.Published.For("wxr-cycle"), static (published, context) => ObserveCycle("Published", published.Content, context), id: "cycle-published");
        }
    }

    private static async ValueTask ObserveCycle(string kind, Content content, HookContext context)
    {
        var observer = context.Services.GetRequiredService<CycleObserver>();
        await using var readScope = context.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var reader = readScope.ServiceProvider.GetRequiredService<IContentStore>();
        var complete = true;
        foreach (var slug in observer.Groups[content.Slug])
        {
            var member = await reader.FindAsync("wxr-cycle", slug, context.CancellationToken);
            if (member is not { Status: ContentStatus.Published } || !member.Fields.TryGetValue("peer", out var peer)
                || peer.GetProperty("type").GetString() != "wxr-cycle")
            {
                complete = false;
                continue;
            }
            var target = await reader.GetAsync(peer.GetProperty("id").GetInt64(), context.CancellationToken);
            complete &= target is { Type: "wxr-cycle", Status: ContentStatus.Published } && target.Fields.ContainsKey("peer");
        }
        observer.Notices.Add(new CycleNotice(kind, content.Slug, complete));
    }

    private sealed record CycleNotice(string Event, string Slug, bool CompleteGroupVisible);

    private sealed class CycleObserver
    {
        public Dictionary<string, string[]> Groups { get; } = new(StringComparer.Ordinal);
        public HashSet<string> VetoSlugs { get; } = new(StringComparer.Ordinal);
        public List<string> Saving { get; } = [];
        public List<CycleNotice> Notices { get; } = [];

        public void Expect(params string[] slugs)
        {
            foreach (var slug in slugs)
                Groups.Add(slug, slugs);
        }
    }

    private sealed class FieldFetcher : IAttachmentFetcher
    {
        public Task<FetchedAttachment?> FetchAsync(Uri url, CancellationToken cancellationToken = default) =>
            Task.FromResult<FetchedAttachment?>(new FetchedAttachment(new MemoryStream(ApiClient.Pixel), url.Segments[^1], "image/png"));
    }

}
