using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个站点贯通独立公式安全投影、原生新旧保存及公开和私有迁移。</summary>
public sealed class MathBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 独立公式安全显示且新旧保存与两种迁移均保留可编辑源码()
    {
        const string latex = @"\frac{α}{β}+\begin{matrix}1&2\\3&4\end{matrix}";
        const string inner = """
            <semantics><mrow><mfrac><mi>α</mi><mi>β</mi></mfrac><mo>+</mo><mtable columnalign="center"><mtr><mtd><mn>1</mn></mtd><mtd><mn>2</mn></mtd></mtr><mtr><mtd><mn>3</mn></mtd><mtd><mn>4</mn></mtd></mtr></mtable></mrow><annotation encoding="application/x-tex">\frac{α}{β}</annotation></semantics>
            """;
        const string hostile = """
            <mrow><mi onload="alert(1)" href="javascript:alert(1)" xmlns:xlink="http://www.w3.org/1999/xlink" xlink:href="https://evil.example/" mathcolor="url(https://evil.example/)" mathsize="22px">safe</mi><script>alert(1)</script><mi xmlns="urn:foreign">foreign</mi><annotation-xml encoding="text/html"><script>alert(2)</script></annotation-xml><annotation encoding="text/html">bad annotation</annotation><mtext style="background:url(https://evil.example/)">text</mtext></mrow>
            """;

        // SDK 边界独立于编辑器；块级不泄漏源码属性，行内既有模式保持不变。
        var safe = XElement.Parse(BlockMath.Markup(latex, inner)!);
        Assert.Equal("block", (string?)safe.Attribute("display"));
        Assert.Null(safe.Attribute("data-latex"));
        Assert.Equal(2, safe.Descendants("mtr").Count());
        Assert.Equal("α", safe.Descendants("mi").First().Value);
        Assert.Equal(@"\frac{α}{β}", safe.Descendants("annotation").Single().Value);
        var inline = XElement.Parse(InlineMath.Markup("<math data-latex=\"x\" display=\"block\"><mi>x</mi></math>")!);
        Assert.Equal("x", (string?)inline.Attribute("data-latex"));
        Assert.Null(inline.Attribute("display"));
        AssertSafe(BlockMath.Markup("x", hostile)!);
        Assert.NotNull(BlockMath.Markup(new string('x', 4096), "<mi>x</mi>"));
        Assert.NotNull(BlockMath.Markup("x", ""));
        Assert.NotNull(BlockMath.Markup("x", "<mi xmlns=\"http://www.w3.org/1998/Math/MathML\">x</mi>"));
        foreach (var missing in new string?[] { null, "" })
        {
            Assert.Null(BlockMath.Markup(missing, inner));
        }
        Assert.Null(BlockMath.Markup(new string('x', 4097), inner));
        foreach (var rejected in new[]
        {
            new string('x', 65537), "<mi>", "<!DOCTYPE math [<!ENTITY attack SYSTEM 'file:///never-read'>]><mi>&attack;</mi>",
            "</math><script>alert(1)</script><math>",
            string.Concat(Enumerable.Repeat("<mrow>", 34)) + "<mi>x</mi>" + string.Concat(Enumerable.Repeat("</mrow>", 34)),
            string.Concat(Enumerable.Repeat("<mi>x</mi>", 1025)),
        })
        {
            Assert.Null(BlockMath.Markup("x", rejected));
        }
        foreach (var unsafeStyle in new[] { "background:url(https://evil.example/)", "color:expression(alert(1))", "position:fixed;top:0", "color:red;position:fixed" })
        {
            var projected = XElement.Parse(BlockMath.Markup("x", "<mi style=\"" + unsafeStyle + "\">x</mi>")!);
            Assert.Null(projected.Element("mi")!.Attribute("style"));
        }
        using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wordpress-block-math.json"), Ct));
        var nativeCases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(10, nativeCases.Length);
        foreach (var sample in nativeCases)
        {
            var source = sample.GetProperty("latex").GetString()!;
            if (!sample.TryGetProperty("mathML", out var mathML))
            {
                Assert.NotEmpty(sample.GetProperty("error").GetString()!);
                Assert.Empty(XElement.Parse(BlockMath.Markup(source, "")!).Elements());
                continue;
            }
            var expected = XElement.Parse("<math>" + mathML.GetString() + "</math>");
            var actual = XElement.Parse(BlockMath.Markup(source, mathML.GetString())!);
            Assert.Equal(expected.Value, actual.Value);
            Assert.Equal(expected.Descendants().Select(static element => element.Name), actual.Descendants().Select(static element => element.Name));
            Assert.Equal(source, actual.Descendants("annotation").Single().Value);
            var expectedElements = expected.Descendants().ToArray();
            var actualElements = actual.Descendants().ToArray();
            for (var index = 0; index < expectedElements.Length; index++)
            {
                foreach (var attribute in expectedElements[index].Attributes())
                {
                    Assert.Equal(attribute.Value.TrimEnd(';'), ((string?)actualElements[index].Attribute(attribute.Name))?.TrimEnd(';'));
                }
            }
        }

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var contents = services.GetRequiredService<IContentStore>();
        var definition = Assert.Single(services.GetRequiredService<IBlockRegistry>().All, static item => item.Name == "core/math");
        Assert.True(definition.Supports.Anchor && definition.Supports.FontSize && definition.Supports.TextColor && definition.Supports.BackgroundColor);
        Assert.Empty(definition.Supports.Align);
        Assert.False(definition.Supports.FontFamily || definition.Supports.FontWeight || definition.Supports.LineHeight);
        Assert.Empty(definition.UsesContext);

        var nativeAttrs = JsonSerializer.Serialize(new
        {
            latex,
            customCss = "letter-spacing:2px",
            metadata = new { name = "矩阵与分数", future = new { keep = 7 } },
            future = new { keep = true },
            style = new
            {
                color = new { text = "#123456", background = "#abcdef", future = "color-kept" },
                typography = new { fontSize = "27px" },
                border = new { color = "#654321", width = "2px", style = "solid", radius = "8px" },
                spacing = new { padding = new { top = "12px" }, margin = new { bottom = "14px" } },
                future = new { keep = 8 },
            },
        });
        var converter = new HtmlBlockConverter();
        var tree = converter.Convert("<!-- wp:math " + nativeAttrs + " --><div class=\"wp-block-math native-scene\" id=\"native-math\" style=\"font-size:27px;letter-spacing:2px\"><math display=\"block\">" + inner + "</math></div><!-- /wp:math -->" +
            "<!-- wp:math {\"latex\":\"x^2\",\"metadata\":{\"name\":\"旧公式\"}} --><math class=\"wp-block-math legacy-scene\" id=\"legacy-math\" display=\"block\"><msup><mi>x</mi><mn>2</mn></msup></math><!-- /wp:math -->");
        Assert.Equal(2, tree.Blocks.Count);
        var native = tree.Blocks[0];
        var legacy = tree.Blocks[1];
        Assert.Equal("core/math", native.Type);
        Assert.Equal(latex, native.GetString("latex"));
        Assert.Equal("native-math", native.GetString("anchor"));
        Assert.Contains("native-scene", native.GetString("className"), StringComparison.Ordinal);
        Assert.Contains("letter-spacing:2px", native.GetString("customCss"), StringComparison.Ordinal);
        Assert.Equal("legacy-math", legacy.GetString("anchor"));
        Assert.Contains("legacy-scene", legacy.GetString("className"), StringComparison.Ordinal);
        Assert.Contains("<msup>", legacy.GetString("mathML"), StringComparison.Ordinal);
        var attack = Math(new { latex = "safe", mathML = hostile, anchor = "hostile-math" });
        var invalid = Math(new { latex = @"\frac{", mathML = "", anchor = "invalid-math" });
        var empty = Math(new { latex = "", mathML = "", anchor = "empty-math", metadata = new { name = "待编辑" }, future = new { keep = 9 } });
        tree = new BlockTree { Blocks = [native, legacy, attack, invalid, empty] };
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "独立公式场景", Slug = "math-scene", AuthorId = users.Admin.GetUserId(), Status = ContentStatus.Published, Body = tree, AllowCustomCss = true }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var original = saved.Content!;
        Assert.Equal("", (await renderer.RenderBlockAsync(empty, cancellationToken: Ct)).Html.Value);
        var response = await site.SendAsync("/math-scene", Ct);
        Assert.Equal(200, response.StatusCode);
        using (var page = Parse(response.Body))
        {
            Assert.Equal(4, page.QuerySelectorAll("div.np-block-math.wp-block-math > math[display=block]").Length);
            Assert.Null(page.QuerySelector("#empty-math"));
            var root = page.QuerySelector("#native-math")!;
            Assert.Contains("font-size:27px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("color:#123456", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("border-width:2px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("padding-top:12px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("margin-bottom:14px", root.GetAttribute("style"), StringComparison.Ordinal);
            AssertSafe(page.QuerySelector("#hostile-math math")!.OuterHtml);
            Assert.Empty(page.QuerySelector("#invalid-math math")!.Children);
            Assert.Null(page.QuerySelector("math[data-latex]"));
        }
        foreach (var block in tree.Blocks)
        {
            var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = new { postId = original.Id, postType = "post" } }, users.Admin, cancellationToken: Ct);
            Assert.Equal(200, preview.StatusCode);
            var html = ApiClient.Json(preview).GetProperty("html").GetString()!;
            using var document = Parse(html);
            Assert.Equal(block == empty ? 0 : 1, document.QuerySelectorAll("math[display=block]").Length);
            if (block == attack)
                AssertSafe(html);
        }
        Assert.Equal(original.Body.ToJson(), (await contents.GetAsync(original.Id, Ct))!.Body.ToJson());

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var exported = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == original.Slug);
        xml.Descendants("item").Where(item => item != exported).Remove();
        var markup = exported.Element(content + "encoded")!.Value;
        Assert.Equal(5, markup.Split("<!-- wp:math", StringSplitOptions.None).Length - 1);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        foreach (var runtime in new[] { "np-block-math", "data-latex", "\"mathML\"", "<script", "onload", "xlink:href", "evil.example", "annotation-xml" })
            Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
        using (var document = Parse(markup))
        {
            Assert.Equal(4, document.QuerySelectorAll("div.wp-block-math > math[display=block]").Length);
            Assert.Equal(2, document.QuerySelectorAll("#native-math mtr").Length);
            AssertSafe(document.QuerySelector("#hostile-math math")!.OuterHtml);
        }
        foreach (var keepPrivate in new[] { true, false })
        {
            var incoming = new XDocument(xml);
            var item = Assert.Single(incoming.Descendants("item"));
            if (!keepPrivate)
            {
                item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            }
            var slug = keepPrivate ? "math-private-restored" : "math-public-restored";
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value, AllowCustomCss = true }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            var restored = (await contents.FindAsync("post", slug, Ct))!;
            Assert.Equal(tree.Blocks.Count, restored.Body.Blocks.Count);
            for (var index = 0; index < tree.Blocks.Count; index++)
            {
                var before = tree.Blocks[index];
                var after = restored.Body.Blocks[index];
                Assert.Equal("core/math", after.Type);
                Assert.Equal(before.GetString("latex"), after.GetString("latex"));
                foreach (var key in new[] { "anchor", "metadata", "future" })
                {
                    if (before.Attrs!.Value.TryGetProperty(key, out var value))
                        Assert.True(after.Attrs!.Value.TryGetProperty(key, out var actual) && JsonElement.DeepEquals(value, actual), slug + ": " + key);
                }
            }
            var restoredNative = restored.Body.Blocks[0];
            Assert.Contains("native-scene", restoredNative.GetString("className"), StringComparison.Ordinal);
            Assert.True(restoredNative.GetString("customCss")?.Contains("letter-spacing:2px", StringComparison.Ordinal) == true, slug + ": " + restoredNative.Attrs!.Value.GetRawText());
            Assert.Equal("color-kept", restoredNative.Attrs!.Value.GetProperty("style").GetProperty("color").GetProperty("future").GetString());
            Assert.Equal(8, restoredNative.Attrs.Value.GetProperty("style").GetProperty("future").GetProperty("keep").GetInt32());
            Assert.Equal(2, XElement.Parse(BlockMath.Markup(latex, restoredNative.GetString("mathML"))!).Descendants("mtr").Count());
            Assert.Equal("", restored.Body.Blocks[3].GetString("mathML"));
            var restoredPage = await site.SendAsync("/" + slug, Ct);
            Assert.Equal(200, restoredPage.StatusCode);
            using (var document = Parse(restoredPage.Body))
                AssertSafe(document.QuerySelector("#hostile-math math")!.OuterHtml);

            // 回导后直接修改源码及公式，再保存，证明不是不可编辑的 HTML 回退块。
            var edited = Math(new { latex = "y+1", mathML = "<mrow><mi>y</mi><mo>+</mo><mn>1</mn></mrow>" });
            var updated = await contents.SaveAsync(restored.ToDraft() with { Body = new BlockTree { Blocks = [edited, .. restored.Body.Blocks.Skip(1)] }, AllowCustomCss = true }, Ct);
            Assert.False(updated.Vetoed, string.Join("；", updated.Messages));
            Assert.Equal("y+1", (await contents.GetAsync(restored.Id, Ct))!.Body.Blocks[0].GetString("latex"));
            using var editedDocument = Parse((await renderer.RenderBlockAsync(edited, cancellationToken: Ct)).Html.Value);
            Assert.Equal("y+1", editedDocument.QuerySelector("math")!.TextContent);
        }
    }

    private static Block Math(object attrs) => new() { Type = "core/math", Attrs = JsonSerializer.SerializeToElement(attrs) };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private static void AssertSafe(string html)
    {
        using var document = Parse(html);
        Assert.Null(document.QuerySelector("script, annotation-xml, [onload], [href], [style], [data-latex]"));
        Assert.Equal("safe", document.QuerySelector("mi")!.TextContent);
        Assert.Equal("22px", document.QuerySelector("mi")!.GetAttribute("mathsize"));
        foreach (var forbidden in new[] { "evil.example", "xlink:href", "foreign", "bad annotation", "url(" })
            Assert.DoesNotContain(forbidden, html, StringComparison.Ordinal);
    }
}
