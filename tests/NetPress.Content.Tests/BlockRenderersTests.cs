using System.Globalization;
using System.Net;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Theming.Assets;

namespace NetPress.Contents.Tests;

/// <summary>
/// 38 第 3 周：核心 18 个区块的渲染器（本周补齐的图集、视频、嵌入、表格、按钮组、按钮，以及老渲染器接上的
/// supports 包装与文本对齐），分媒体类与结构 / 文本类两个用例逐字节核对 HTML——区块输出是主题样式的契约。
/// </summary>
public sealed class CoreBlockRendererHtmlTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 媒体类区块图集视频嵌入与图片()
    {
        // —— 步骤：图集按媒体库出图，查不到的跳过，并带媒体缓存标签 ——
        var gallery = await RenderAsync("""{ "type": "core/gallery", "attrs": { "items": [1, 7, 2], "columns": 2, "caption": "图<em>集</em>" } }""");

        Assert.Equal(
            "<figure class=\"np-gallery\" data-columns=\"2\">"
            + "<figure class=\"np-gallery__item\"><img src=\"/media/a.webp\" alt=\"甲图\" loading=\"lazy\" decoding=\"async\"></figure>"
            + "<figure class=\"np-gallery__item\"><img src=\"/media/b.webp\" alt=\"\" loading=\"lazy\" decoding=\"async\"></figure>"
            + "<figcaption>图<em>集</em></figcaption></figure>\n",
            gallery.Html.Value);
        Assert.Equal(["media:1", "media:2", "media:7"], gallery.CacheTags);

        // 一张都没有的图集不输出
        Assert.True((await RenderAsync("""{ "type": "core/gallery", "attrs": { "items": [], "columns": 3 } }""")).Html.IsEmpty);
        Assert.True((await RenderAsync("""{ "type": "core/gallery", "attrs": { "items": [7] } }""")).Html.IsEmpty);
        foreach (var emptyImage in new[]
        {
            """{"type":"core/image","attrs":{"alt":"","width":123,"height":77,"link":"/retained","linkTarget":"_blank"}}""",
            """{"type":"core/image","attrs":{"src":"","media":7,"caption":"保留的编辑说明"}}""",
        })
        {
            Assert.True((await RenderAsync(emptyImage)).Html.IsEmpty);
        }

        // 真实子图优先于旧宿主的 ID 投影，逐张保留重复项、外链和独立说明。
        var nestedGallery = await RenderAsync("""
            {"type":"core/gallery","attrs":{"items":[2],"caption":"整组说明","navigationButtonType":"both"},
             "children":[{"type":"core/image","attrs":{"media":1,"lightbox":{"enabled":true},"caption":"图一"}},
                         {"type":"core/image","attrs":{"media":7}},
                         {"type":"core/image","attrs":{"media":1,"link":"/custom","caption":"同图另一说明"}},
                         {"type":"core/image","attrs":{"src":"/external.png","alt":"外链"}}]}
            """);
        var group = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(nestedGallery.Html.Value).QuerySelector(".np-gallery")!;
        Assert.Equal("both", group.GetAttribute("data-np-gallery-nav"));
        Assert.Equal(new[] { "/media/a.webp", "/media/a.webp", "/external.png" },
            group.QuerySelectorAll(":scope > .np-gallery__item img").Select(static img => img.GetAttribute("src")));
        Assert.Single(group.QuerySelectorAll("button.np-image__enlarge"));
        Assert.Equal("/custom", group.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("整组说明", group.QuerySelector(":scope > figcaption")!.TextContent);
        Assert.Equal(new[] { "图一", "同图另一说明" },
            group.QuerySelectorAll(":scope > figure > figcaption").Select(static el => el.TextContent));

        // —— 步骤：视频的布尔属性只在为真时出现，媒体优先于地址 ——
        Assert.Equal(
            "<figure class=\"np-video\"><video src=\"/media/a.webp\" poster=\"/p.jpg\" autoplay muted playsinline></video></figure>\n",
            (await RenderAsync("""{ "type": "core/video", "attrs": { "media": 1, "src": "/x.mp4", "poster": "/p.jpg", "autoplay": true, "muted": true, "controls": false } }""")).Html.Value);

        // 没有媒体时用 src；controls 的缺省值是真
        Assert.Equal(
            "<figure class=\"np-video\"><video src=\"/x.mp4\" controls playsinline></video></figure>\n",
            (await RenderAsync("""{ "type": "core/video", "attrs": { "src": "/x.mp4" } }""")).Html.Value);

        // 旧记录不强加预加载策略；显式关闭内联与白名单策略都保持到前台。
        Assert.Equal(
            "<figure class=\"np-video\"><video src=\"/x.mp4\" controls preload=\"none\"></video></figure>\n",
            (await RenderAsync("""{ "type": "core/video", "attrs": { "src": "/x.mp4", "playsInline": false, "preload": "none" } }""")).Html.Value);
        foreach (var preload in new[] { "auto", "metadata" })
        {
            var video = await RenderAsync($$"""{ "type": "core/video", "attrs": { "src": "/x.mp4", "preload": "{{preload}}" } }""");
            Assert.Contains($"playsinline preload=\"{preload}\"", video.Html.Value, StringComparison.Ordinal);
        }

        var captioned = await RenderAsync("""{ "type": "core/video", "attrs": { "src": "/v.mp4", "caption": "<em>说明</em>", "tracks": [{"src":"/cc.vtt","kind":"captions","label":"甲 & 乙","srcLang":"zh","default":true},{"src":"javascript:x","default":true},{"src":"/other.vtt","default":true}] } }""");
        Assert.Contains("""<track src="/cc.vtt" kind="captions" label="甲 &amp; 乙" srclang="zh" default><track src="/other.vtt" kind="subtitles"></video><figcaption><em>说明</em></figcaption>""", captioned.Html.Value, StringComparison.Ordinal);

        // 一个地址都没有：不输出
        Assert.True((await RenderAsync("""{ "type": "core/video", "attrs": { "media": 7 } }""")).Html.IsEmpty);

        // —— 步骤：嵌入按白名单重新生成，不认识的地址渲染成链接 ——
        Assert.Equal(
            "<figure class=\"np-embed np-embed--bilibili\"><iframe src=\"https://player.bilibili.com/player.html?bvid=BV1xx411c7mD&amp;autoplay=0\""
            + " width=\"500\" height=\"281\" loading=\"lazy\" allowfullscreen scrolling=\"no\" frameborder=\"0\" title=\"哔哩哔哩视频\"></iframe></figure>\n",
            (await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "https://www.bilibili.com/video/BV1xx411c7mD" } }""")).Html.Value);

        // 存储里的 provider 不作数：白名单之外一律变成链接
        Assert.Equal(
            "<p><a href=\"https://example.com/x?a=1&amp;b=2\" rel=\"noopener noreferrer\" target=\"_blank\">https://example.com/x?a=1&amp;b=2</a></p>\n",
            (await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "https://example.com/x?a=1&b=2", "provider": "youtube" } }""")).Html.Value);

        Assert.True((await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "" } }""")).Html.IsEmpty);

        // 说明作为富文本输出；未知提供者降级为链接后也不能丢失说明。
        foreach (var url in new[] { "https://www.bilibili.com/video/BV1xx411c7mD", "https://unknown.example/article" })
        {
            var withCaption = await RenderAsync(JsonSerializer.Serialize(new
            {
                type = "core/embed",
                attrs = new { url, caption = "说明<strong>加粗</strong><em>斜体</em>", allowResponsive = false, html = "<iframe src=\"https://attacker.example\"></iframe>" },
            }));
            using var captionDocument = new HtmlParser().ParseDocument(withCaption.Html.Value);
            Assert.Equal("说明加粗斜体", captionDocument.QuerySelector("figure > figcaption.wp-element-caption")!.TextContent);
            Assert.Equal("加粗", captionDocument.QuerySelector("figcaption > strong")!.TextContent);
            Assert.Equal("斜体", captionDocument.QuerySelector("figcaption > em")!.TextContent);
            Assert.DoesNotContain("attacker.example", withCaption.Html.Value, StringComparison.Ordinal);
            Assert.Contains("contents", withCaption.CacheTags);
            if (url.Contains("bilibili.com", StringComparison.Ordinal))
            {
                var iframe = captionDocument.QuerySelector("figure.np-embed--fixed > iframe");
                Assert.NotNull(iframe);
                Assert.Equal("500", iframe.GetAttribute("width"));
                Assert.Equal("281", iframe.GetAttribute("height"));
            }
        }

        var portrait = await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "https://vimeo.com/1114019396", "playback": { "url": "https://vimeo.com/1114019396", "width": 422, "height": 750, "kind": "video" } } }""");
        Assert.Contains("np-embed--has-size", portrait.Html.Value, StringComparison.Ordinal);
        Assert.Contains("--np-embed-width:422px;--np-embed-height:750px;--np-embed-ratio:9/16", portrait.Html.Value, StringComparison.Ordinal);
        var changedSource = await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "https://vimeo.com/76979871", "playback": { "url": "https://vimeo.com/1114019396", "width": 422, "height": 750, "kind": "video" } } }""");
        Assert.DoesNotContain("--np-embed-height", changedSource.Html.Value, StringComparison.Ordinal);
        foreach (var responsive in new[] { true, false })
        {
            var tiktok = await RenderAsync(JsonSerializer.Serialize(new
            {
                type = "core/embed",
                attrs = new { url = "https://www.tiktok.com/@scout2015/video/6718335390845095173", allowResponsive = responsive },
            }));
            using var tiktokDocument = new HtmlParser().ParseDocument(tiktok.Html.Value);
            var figure = Assert.Single(tiktokDocument.QuerySelectorAll("figure.np-embed--tiktok.np-embed--has-size"));
            Assert.Equal(!responsive, figure.ClassList.Contains("np-embed--fixed"));
            Assert.Contains("--np-embed-width:325px;--np-embed-height:578px;--np-embed-ratio:9/16", figure.GetAttribute("style"), StringComparison.Ordinal);
            var frame = Assert.Single(figure.QuerySelectorAll("iframe"));
            Assert.Equal("https://www.tiktok.com/player/v1/6718335390845095173?embed_from=oembed&music_info=1&description=1&autoplay=1&muted=1", frame.GetAttribute("src"));
            Assert.Equal("325", frame.GetAttribute("width"));
            Assert.Equal("578", frame.GetAttribute("height"));
        }
        var album = await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy" } }""");
        Assert.Contains("np-embed--spotify-responsive", album.Html.Value, StringComparison.Ordinal);
        Assert.Contains("width=\"100%\" height=\"352\"", album.Html.Value, StringComparison.Ordinal);
        var fixedAlbum = await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy", "allowResponsive": false } }""");
        Assert.Contains("np-embed--rich", fixedAlbum.Html.Value, StringComparison.Ordinal);

        // —— 步骤：图片按媒体补地址与尺寸，并可包链接 ——
        var image = await RenderAsync("""{ "type": "core/image", "attrs": { "media": 1, "link": "/go", "caption": "说明", "align": "wide", "anchor": "pic" } }""");

        Assert.Equal(
            "<figure class=\"np-image alignwide\" id=\"pic\"><a href=\"/go\">"
            + "<img src=\"/media/a.webp\" alt=\"甲图\" width=\"800\" height=\"600\" loading=\"lazy\" decoding=\"async\">"
            + "</a><figcaption>说明</figcaption></figure>\n",
            image.Html.Value);
        Assert.Equal(["media:1"], image.CacheTags);

        // 显式显示框独立于媒体自然尺寸，旧数字和新 px 写法在前台保持一致。
        foreach (var dimensions in new[] { "\"width\":123,\"height\":77", "\"width\":\"123px\",\"height\":\"77px\"" })
        {
            var sized = await RenderAsync("{\"type\":\"core/image\",\"attrs\":{\"media\":1,\"size\":\"thumbnail\",\"link\":\"/go\",\"caption\":\"说明\"," + dimensions + "}}");
            Assert.Equal("<figure class=\"np-image is-resized\"><a href=\"/go\"><img src=\"/media/a-150x150.webp\" alt=\"甲图\" style=\"width:123px;height:77px\" width=\"123\" height=\"77\" loading=\"lazy\" decoding=\"async\"></a><figcaption>说明</figcaption></figure>\n", sized.Html.Value);
            Assert.Equal(["media:1"], sized.CacheTags);
        }
        var customFrame = await RenderAsync("""{"type":"core/image","attrs":{"src":"/frame.png","width":"123.5px","height":"auto","aspectRatio":"123/77","scale":"contain","focalPoint":{"x":0,"y":1},"customMarginTop":"12px","customMarginBottom":"12px","customMarginLeft":"8px","customMarginRight":"8px"}}""");
        var frameStyle = new HtmlParser().ParseDocument(customFrame.Html.Value).QuerySelector("figure")!.GetAttribute("style")!;
        Assert.Contains("margin-top:12px", frameStyle, StringComparison.Ordinal);
        Assert.Contains("margin-bottom:12px", frameStyle, StringComparison.Ordinal);
        Assert.Contains("margin-left:8px", frameStyle, StringComparison.Ordinal);
        Assert.Contains("margin-right:8px", frameStyle, StringComparison.Ordinal);
        Assert.Contains("style=\"aspect-ratio:123/77;width:123.5px;height:auto;object-fit:contain;object-position:0% 100%\"", customFrame.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain(" width=", customFrame.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain(" height=", customFrame.Html.Value, StringComparison.Ordinal);
        var heightOnly = await RenderAsync("""{"type":"core/image","attrs":{"src":"/height.png","height":"77px"}}""");
        Assert.Contains("style=\"width:auto;height:77px\"", heightOnly.Html.Value, StringComparison.Ordinal);
        var zero = await RenderAsync("""{"type":"core/image","attrs":{"src":"/zero.png","width":0,"height":"0px"}}""");
        Assert.Contains("style=\"width:0px;height:0px\" width=\"0\" height=\"0\"", zero.Html.Value, StringComparison.Ordinal);
        foreach (var ratio in new[] { "1", "4/3", "3/4", "3/2", "2/3", "16/9", "9/16", "1.618", "123/77" })
        {
            Assert.Contains("aspect-ratio:" + ratio, (await RenderAsync("{\"type\":\"core/image\",\"attrs\":{\"src\":\"/ratio.png\",\"aspectRatio\":\"" + ratio + "\"}}")).Html.Value, StringComparison.Ordinal);
        }
        foreach (var invalid in new[]
        {
            """{"width":-1,"height":-2,"aspectRatio":"0/2","scale":"fill","focalPoint":{"x":0.5,"y":0.5}}""",
            """{"width":"12px;color:red","height":"calc(50% + 2)","aspectRatio":"1/0","scale":"contain","focalPoint":{"x":-0.1,"y":1}}""",
            """{"width":null,"height":null,"aspectRatio":"1;position:fixed","scale":"cover","focalPoint":{"x":0,"y":1.1}}""",
        })
        {
            var safe = new HtmlParser().ParseDocument((await RenderAsync("{\"type\":\"core/image\",\"attrs\":{\"src\":\"/safe.png\"," + invalid[1..^1] + "}}")).Html.Value).QuerySelector("img")!;
            Assert.Null(safe.GetAttribute("width"));
            Assert.Null(safe.GetAttribute("height"));
            Assert.DoesNotContain("width:", safe.GetAttribute("style") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("aspect-ratio:", safe.GetAttribute("style") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("object-position:", safe.GetAttribute("style") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("color:", safe.GetAttribute("style") ?? "", StringComparison.Ordinal);
        }

        var linked = await RenderAsync("""{"type":"core/image","attrs":{"src":"/a.png","link":"/go","linkTarget":"_blank","rel":"ugc OPENER external","linkClass":"author-link"}}""");
        var anchor = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(linked.Html.Value).QuerySelector("figure > a")!;
        Assert.Equal("_blank", anchor.GetAttribute("target"));
        Assert.Equal("ugc external noopener", anchor.GetAttribute("rel"));
        Assert.Equal("author-link", anchor.ClassName);
        var dormant = await RenderAsync("""{"type":"core/image","attrs":{"src":"/a.png","linkTarget":"_blank","rel":"ugc","lightbox":{"enabled":true}}}""");
        Assert.DoesNotContain("<a ", dormant.Html.Value, StringComparison.Ordinal);
        Assert.Contains("np-image__enlarge", dormant.Html.Value, StringComparison.Ordinal);

        var enlarged = await RenderAsync("""{"type":"core/image","attrs":{"media":1,"lightbox":{"enabled":true}}}""");
        var trigger = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(enlarged.Html.Value).QuerySelector("figure > button")!;
        Assert.Equal("/media/a.webp", trigger.GetAttribute("data-full-src"));
        Assert.Equal("dialog", trigger.GetAttribute("aria-haspopup"));
        foreach (var options in new[] { """{"src":"/a.png","lightbox":{"enabled":false}}""", """{"src":"/a.png","link":"/go","lightbox":{"enabled":true}}""", """{"src":"/a.png","isDecorative":true,"lightbox":{"enabled":true}}""", """{"src":"javascript:alert(1)","lightbox":{"enabled":true}}""" })
        {
            var ordinary = await RenderAsync("{\"type\":\"core/image\",\"attrs\":" + options + "}");
            Assert.DoesNotContain("np-image__enlarge", ordinary.Html.Value, StringComparison.Ordinal);
        }

        // —— 步骤：双色只作用于图片，sRGB 亮度、通道与透明度重蒙版对齐 WordPress 实测 ——
        // steps.json 的自定义色对为 #FFEE58 → #503AA8；URL、链接和说明仍保持原值。
        const string duotoneJson = """{"type":"core/image","attrs":{"media":1,"link":"/go","caption":"说明","align":"wide","anchor":"pic","duotone":["#FFEE58","#503AA8"]}}""";
        var toned = await RenderAsync(duotoneJson);
        var tonedHtml = toned.Html.Value;
        var svgStart = tonedHtml.IndexOf("<svg", StringComparison.Ordinal);
        var svgEnd = tonedHtml.IndexOf("</svg>", StringComparison.Ordinal) + "</svg>".Length;
        var svg = System.Xml.Linq.XElement.Parse(tonedHtml[svgStart..svgEnd]);
        var ns = svg.Name.Namespace;
        var filter = Assert.Single(svg.Descendants(ns + "filter"));
        var filterId = filter.Attribute("id")!.Value;
        Assert.Equal("true", svg.Attribute("aria-hidden")!.Value);
        Assert.Equal("false", svg.Attribute("focusable")!.Value);
        Assert.Equal("sRGB", filter.Element(ns + "feColorMatrix")!.Attribute("color-interpolation-filters")!.Value);
        Assert.Equal(".299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0",
            filter.Element(ns + "feColorMatrix")!.Attribute("values")!.Value);
        var transfer = filter.Element(ns + "feComponentTransfer")!;
        Assert.Equal("sRGB", transfer.Attribute("color-interpolation-filters")!.Value);
        Assert.Equal(["feFuncR", "feFuncG", "feFuncB", "feFuncA"], transfer.Elements().Select(static channel => channel.Name.LocalName));
        Assert.Equal(["1 0.3137254901960784", "0.9333333333333333 0.22745098039215686", "0.34509803921568627 0.6588235294117647", "1 1"],
            transfer.Elements().Select(static channel => channel.Attribute("tableValues")!.Value));
        Assert.All(transfer.Elements(), static channel => Assert.Equal("table", channel.Attribute("type")!.Value));
        Assert.Equal("SourceGraphic", filter.Element(ns + "feComposite")!.Attribute("in2")!.Value);
        Assert.Equal("in", filter.Element(ns + "feComposite")!.Attribute("operator")!.Value);
        Assert.Equal(image.Html.Value, tonedHtml.Remove(svgStart, svgEnd - svgStart).Replace($" style=\"filter:url(#{filterId})\"", "", StringComparison.Ordinal));
        Assert.Contains($"<img src=\"/media/a.webp\" alt=\"甲图\" style=\"filter:url(#{filterId})\"", tonedHtml, StringComparison.Ordinal);
        Assert.Equal(image.CacheTags, toned.CacheTags);

        // 同页两张图的定义不能互相串色；透明色仍交给最后的原图 alpha 蒙版。
        var anotherTone = (await RenderAsync(duotoneJson)).Html.Value;
        Assert.DoesNotContain($"id=\"{filterId}\"", anotherTone, StringComparison.Ordinal);
        var translucent = (await RenderAsync("""{"type":"core/image","attrs":{"src":"/a.png","duotone":["rgba(0,0,0,0)","#fff8"]}}""")).Html.Value;
        Assert.Contains("<feFuncA type=\"table\" tableValues=\"0 0.5333333333333333\"", translucent, StringComparison.Ordinal);
        Assert.Contains("<feComposite in2=\"SourceGraphic\" operator=\"in\"", translucent, StringComparison.Ordinal);

        // 清除、畸形值、未知预设都必须完全回到原图，不残留 SVG 或滤镜样式。
        foreach (var extra in new[] { "", ",\"duotone\":null", ",\"duotone\":[]", ",\"duotone\":[\"#000\"]", ",\"duotone\":[\"#000\",\"#fff\",\"#123\"]", ",\"duotone\":[17,\"#fff\"]", ",\"duotone\":[\"url(javascript:x)\",\"#fff\"]", ",\"duotonePreset\":\"missing\"" })
        {
            var fallback = await RenderAsync("{\"type\":\"core/image\",\"attrs\":{\"media\":1,\"link\":\"/go\",\"caption\":\"说明\",\"align\":\"wide\",\"anchor\":\"pic\"" + extra + "}}");
            Assert.Equal(image.Html.Value, fallback.Html.Value);
        }

        // 装饰身份优先于作者旧值和媒体库回退；地址、尺寸与缓存依赖仍保留。
        const string decorativeJson = """{"type":"core/image","attrs":{"media":1,"isDecorative":true,"alt":"作者旧描述","link":"/old-link","caption":"作者旧说明"}}""";
        var decorative = await RenderAsync(decorativeJson);
        Assert.Contains("src=\"/media/a.webp\" alt=\"\" role=\"none\" width=\"800\" height=\"600\"", decorative.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("甲图", decorative.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("作者旧", decorative.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("<a ", decorative.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("<figcaption", decorative.Html.Value, StringComparison.Ordinal);
        Assert.Equal(["media:1"], decorative.CacheTags);
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var imageDefinition = registry.Find("core/image")!;
        // 单位和表达式走同一个 SDK 契约；普通图片、绑定回退、保存重开均逐项核对。
        var lengthUnits = new[]
        {
            "%", "px", "em", "rem", "ex", "rex", "ch", "rch", "cap", "rcap", "ic", "ric", "lh", "rlh",
            "vw", "vh", "vi", "vb", "vmin", "vmax", "svw", "svh", "svi", "svb", "svmin", "svmax",
            "lvw", "lvh", "lvi", "lvb", "lvmin", "lvmax", "dvw", "dvh", "dvi", "dvb", "dvmin", "dvmax",
            "cm", "mm", "q", "in", "pt", "pc", "cqw", "cqh", "cqi", "cqb", "cqmin", "cqmax",
        };
        var validLengths = lengthUnits.Select(static unit => "12.5" + unit).Concat(new[]
        {
            "0", "-0", "0px", "-1px", "-2px", "-20px", "-1%", "-20%", "20PX", "+20px", "2e2px", "calc(10px - 30px)",
            ".5rem", "1e2px", "10PX", " AuTo ", " 50% ", "calc(100% - 2rem)",
            "calc(2 * 3rem)", "calc(30vw / 2)", "calc((100% - 2rem) / 2)",
            "min(50%, 20rem)", "max(10vh, 2em)", "clamp(1rem, 50vw, 80rem)",
            "var(--ImageWidth)", "var(--ImageWidth, 20ch)", "calc(var(--ImageWidth) - 2rem)",
            "var(--ImageWidth, min(50%, 20rem))",
            string.Concat(Enumerable.Repeat("calc(", 16)) + "1px" + new string(')', 16),
            "var(--" + new string('x', 505) + ")",
        }).ToArray();
        foreach (var value in validLengths)
        {
            var expected = value.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) ? "auto" : value.Trim();
            Assert.Equal(expected, BlockCss.Length(value));
            var attrs = JsonSerializer.SerializeToElement(new { src = "/units.png", alt = "单位图", width = value, height = value, caption = "单位<strong>说明</strong>", link = "/units-link" });
            Assert.Empty(BlockSchema.Validate(imageDefinition, attrs));
            foreach (var bound in new[] { false, true })
            {
                var blockJson = "{\"type\":\"core/image\",\"attrs\":" + attrs.GetRawText() +
                    (bound ? ",\"bindings\":{\"src\":{\"source\":\"core/field\",\"args\":{\"key\":\"unit-image\"}}}" : "") + "}";
                var tree = BlockTree.Parse("{\"v\":1,\"blocks\":[" + blockJson + "]}");
                var reopened = BlockTree.Parse(tree.ToJson()).Blocks[0];
                Assert.Equal(attrs.GetRawText(), reopened.Attrs!.Value.GetRawText());
                if (bound)
                    Assert.Equal("unit-image", reopened.Bindings!["src"].Args!.Value.GetProperty("key").GetString());
                var rendered = await RenderAsync(JsonSerializer.Serialize(reopened, BlockTreeJsonContext.Default.Block));
                using var unitDocument = new HtmlParser().ParseDocument(rendered.Html.Value);
                var img = unitDocument.QuerySelector("img")!;
                Assert.Equal("width:" + expected + ";height:" + expected, img.GetAttribute("style"));
                Assert.Equal("/units.png", img.GetAttribute("src"));
                Assert.Equal("单位图", img.GetAttribute("alt"));
                Assert.Equal("/units-link", unitDocument.QuerySelector("a")!.GetAttribute("href"));
                Assert.Equal("单位<strong>说明</strong>", unitDocument.QuerySelector("figcaption")!.InnerHtml);
                Assert.Equal(value switch { "10PX" => "10", "20PX" => "20", "0px" => "0", _ => null }, img.GetAttribute("height"));
                Assert.Equal(value switch { "10PX" => "10", "20PX" => "20", "0px" => "0", _ => null }, img.GetAttribute("width"));
                // 单独修改高度后，宽度原文与绑定回退仍保留，负宽度绝不变成 HTML 像素属性。
                var changedAttrs = System.Text.Json.Nodes.JsonNode.Parse(reopened.Attrs!.Value.GetRawText())!.AsObject();
                changedAttrs["height"] = 120;
                reopened.Attrs = JsonSerializer.SerializeToElement(changedAttrs);
                var changed = BlockTree.Parse(new BlockTree { Blocks = [reopened] }.ToJson()).Blocks[0];
                Assert.Equal(value, changed.GetString("width"));
                var changedRendered = await RenderAsync(JsonSerializer.Serialize(changed, BlockTreeJsonContext.Default.Block));
                using var changedDocument = new HtmlParser().ParseDocument(changedRendered.Html.Value);
                Assert.Equal("width:" + expected + ";height:120px", changedDocument.QuerySelector("img")!.GetAttribute("style"));
                Assert.Equal(img.GetAttribute("width"), changedDocument.QuerySelector("img")!.GetAttribute("width"));
            }
        }
        Assert.Null(BlockCss.Length(null));
        foreach (var value in new[]
        {
            "", " ", "12", "NaNpx", "Infinitypx", "1e999px", "10deg", "1fr", "1s",
            "calc(2)", "calc(1px + 2)", "calc(1px * 2px)", "calc(1px / 0)", "calc(1px / 2px)",
            "calc(100%- 2rem)", "calc(100% -2rem)", "calc(100% + 2rem", "calc()", "min()", "max(2, 3)",
            "clamp(1px, 2px)", "clamp(1px, 2px, 3px, 4px)", "var(width)", "var(--)",
            "12px;color:red", "url(/image.png)", "expression(alert(1))", "attr(width px)",
            "calc(1px/**/ + 2px)", @"var(--image\width)", "calc(1px);background:url(x)",
            "var(--" + new string('x', 506) + ")",
            string.Concat(Enumerable.Repeat("calc(", 17)) + "1px" + new string(')', 17),
        })
        {
            Assert.Null(BlockCss.Length(value));
            var attrs = JsonSerializer.SerializeToElement(new { src = "/safe.png", width = value, height = value });
            Assert.Equal(new[] { "width", "height" }, BlockSchema.Validate(imageDefinition, attrs).Select(static error => error.Attribute).Distinct());
            var safe = await RenderAsync(JsonSerializer.Serialize(new { type = "core/image", attrs }));
            using var unitDocument = new HtmlParser().ParseDocument(safe.Html.Value);
            var img = unitDocument.QuerySelector("img")!;
            Assert.Null(img.GetAttribute("style"));
            Assert.Null(img.GetAttribute("width"));
            Assert.Null(img.GetAttribute("height"));
        }
        // 旧数字属性仍拒绝负值；接受有符号字符串不改变旧数据契约。
        var negativeNumbers = JsonSerializer.SerializeToElement(new { src = "/safe.png", width = -20, height = -1 });
        Assert.Equal(new[] { "width", "height" }, BlockSchema.Validate(imageDefinition, negativeNumbers).Select(static error => error.Attribute).Distinct());
        var negativeRendered = await RenderAsync(JsonSerializer.Serialize(new { type = "core/image", attrs = negativeNumbers }));
        using (var negativeDocument = new HtmlParser().ParseDocument(negativeRendered.Html.Value))
        {
            var img = negativeDocument.QuerySelector("img")!;
            Assert.Null(img.GetAttribute("style"));
            Assert.Null(img.GetAttribute("width"));
            Assert.Null(img.GetAttribute("height"));
        }
        // 非像素长度允许沿用媒体自然尺寸属性，绝不能截成 50 或 2 等假像素。
        var natural = await RenderAsync("""{"type":"core/image","attrs":{"media":1,"width":"50%","height":"2em"}}""");
        using (var unitDocument = new HtmlParser().ParseDocument(natural.Html.Value))
        {
            var img = unitDocument.QuerySelector("img")!;
            Assert.Equal("width:50%;height:2em", img.GetAttribute("style"));
            Assert.Equal("800", img.GetAttribute("width"));
            Assert.Equal("600", img.GetAttribute("height"));
        }
        foreach (var attrs in new[]
        {
            """{"width":0,"height":77,"aspectRatio":"123/77","scale":"cover"}""",
            """{"width":"auto","height":"77.5px","aspectRatio":"1.618","scale":"contain"}""",
            """{"width":null,"height":null,"aspectRatio":null,"scale":null}""",
        })
        {
            Assert.Empty(BlockSchema.Validate(imageDefinition, JsonSerializer.Deserialize<JsonElement>(attrs)));
        }
        var errors = BlockSchema.Validate(imageDefinition, JsonSerializer.Deserialize<JsonElement>("""{"width":-1,"height":"1px;color:red","aspectRatio":"1/0","scale":"fill"}"""));
        Assert.Equal(["width", "height", "aspectRatio", "scale"], errors.Select(static error => error.Attribute));
        var normalized = new BlockSanitizer(new RichTextSanitizer(), registry).Sanitize(BlockTree.Parse("{\"v\":1,\"blocks\":[" + decorativeJson + "]}"), new SanitizeContext()).Blocks[0];
        Assert.Equal("", normalized.GetString("alt"));
        Assert.Null(normalized.GetString("link"));
        Assert.Null(normalized.GetString("caption"));
        var boundDecorative = BlockTree.Parse("""{"v":1,"blocks":[{"id":"bound-image","type":"core/image","attrs":{"src":"/bound.png","isDecorative":true,"alt":"绑定回退"},"bindings":{"alt":{"source":"core/field","args":{"key":"image_alt"}}}}]}""");
        var sanitizedBound = new BlockSanitizer(new RichTextSanitizer(), registry).Sanitize(boundDecorative, new SanitizeContext());
        var reopenedBound = BlockTree.Parse(sanitizedBound.ToJson()).Blocks[0];
        Assert.Equal("绑定回退", reopenedBound.GetString("alt"));
        Assert.Equal("core/field", reopenedBound.Bindings!["alt"].Source);
        var boundDecorativeHtml = (await RenderAsync(JsonSerializer.Serialize(reopenedBound, BlockTreeJsonContext.Default.Block))).Html.Value;
        Assert.Contains("alt=\"\" role=\"none\"", boundDecorativeHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("绑定回退", boundDecorativeHtml, StringComparison.Ordinal);
        var restoredAttrs = System.Text.Json.Nodes.JsonNode.Parse(normalized.Attrs!.Value.GetRawText())!.AsObject();
        restoredAttrs["isDecorative"] = false;
        normalized.Attrs = JsonSerializer.SerializeToElement(restoredAttrs);
        var restoredImage = (await RenderAsync(JsonSerializer.Serialize(normalized, BlockTreeJsonContext.Default.Block))).Html.Value;
        Assert.DoesNotContain("role=", restoredImage, StringComparison.Ordinal);
        Assert.DoesNotContain("作者旧", restoredImage, StringComparison.Ordinal);
        Assert.DoesNotContain("<a ", restoredImage, StringComparison.Ordinal);
        Assert.DoesNotContain("<figcaption", restoredImage, StringComparison.Ordinal);
        Assert.Contains("alt=\"\"", restoredImage, StringComparison.Ordinal); // 关闭装饰标记后仍保留作者明确清空的替代文字。

        // img 标签本身和阶段 2 一样（UnitTests 里那条断言钉的就是它）；figure 的 np-image 是渲染器自己加的
        //（基础样式认它），align* class 是管线的 supports 包装算的
        Assert.Equal(
            "<figure class=\"np-image\"><img src=\"/a.webp\" alt=\"图\" loading=\"lazy\" decoding=\"async\"></figure>\n",
            (await RenderAsync("""{ "type": "core/image", "attrs": { "url": "/a.webp", "alt": "图" } }""")).Html.Value);

        // 旧正文或导入内容未经当前编辑器校验，渲染时仍不能生成可执行链接。
        var unsafeImage = await RenderAsync("""{ "type": "core/image", "attrs": { "src": "/a.png", "link": "JaVaScRiPt:alert(1)" } }""");
        Assert.DoesNotContain("<a ", unsafeImage.Html.Value, StringComparison.Ordinal);
        Assert.Contains("src=\"/a.png\"", unsafeImage.Html.Value, StringComparison.Ordinal);
        var unsafeEmbed = await RenderAsync("""{ "type": "core/embed", "attrs": { "url": "data:text/html,example" } }""");
        Assert.Equal("<p>data:text/html,example</p>\n", unsafeEmbed.Html.Value);
        var unsafeButton = await RenderAsync("""{ "type": "core/button", "attrs": { "text": "文字", "url": "java\tscript:alert(1)" } }""");
        Assert.DoesNotContain("href=", unsafeButton.Html.Value, StringComparison.Ordinal);
        Assert.Contains(">文字</a>", unsafeButton.Html.Value, StringComparison.Ordinal);
        var localButton = await RenderAsync("""{ "type": "core/button", "attrs": { "text": "下一页", "url": "../读我?x=1&y=2" } }""");
        Assert.Contains("href=\"../读我?x=1&amp;y=2\"", localButton.Html.Value, StringComparison.Ordinal);

        // 「附件显示设置」选的尺寸：有那一档就用它的地址与宽高；full 或没那一档就是原件
        Assert.Equal(
            "<figure class=\"np-image\"><img src=\"/media/a-150x150.webp\" alt=\"甲图\" width=\"150\" height=\"150\" loading=\"lazy\" decoding=\"async\"></figure>\n",
            (await RenderAsync("""{ "type": "core/image", "attrs": { "media": 1, "size": "thumbnail" } }""")).Html.Value);
        Assert.Equal(
            "<figure class=\"np-image\"><img src=\"/media/a.webp\" alt=\"甲图\" width=\"800\" height=\"600\" loading=\"lazy\" decoding=\"async\"></figure>\n",
            (await RenderAsync("""{ "type": "core/image", "attrs": { "media": 1, "size": "full" } }""")).Html.Value);

        // —— 步骤：真实封面分离背景、遮罩与子区块；不把图片说明拼成子 HTML ——
        var parser = new HtmlParser();
        var cover = await RenderAsync("""
            {"type":"core/cover","attrs":{"media":1,"size":"thumbnail","alt":"山 & 湖","dimRatio":55,
              "customOverlayColor":"#123456","customOverlayGradient":"linear-gradient(120deg,#113355 0%,#eeaabb 100%)",
              "contentPosition":"bottom right","focalPoint":{"x":0.2,"y":0.8},
              "tagName":"section","align":"wide","anchor":"cover","minHeight":"100vh"},"children":[
              {"type":"core/group","children":[{"type":"core/paragraph","attrs":{"text":"独立<strong>正文</strong>"}}]}]}
            """);
        var document = parser.ParseDocument(cover.Html.Value);
        var container = document.QuerySelector("section#cover.np-cover.alignwide.has-position-bottom-right.is-dark")!;
        Assert.NotNull(container);
        Assert.Contains("min-height:100vh", container.GetAttribute("style"), StringComparison.Ordinal);
        var background = container.QuerySelector(":scope > img.np-cover__media")!;
        Assert.NotNull(background);
        Assert.Equal("/media/a-150x150.webp", background.GetAttribute("src"));
        Assert.Equal("山 & 湖", background.GetAttribute("alt"));
        Assert.Contains("object-position:20% 80%", background.GetAttribute("style"), StringComparison.Ordinal);
        var overlay = container.QuerySelector(":scope > .np-cover__overlay")!;
        Assert.Equal("true", overlay.GetAttribute("aria-hidden"));
        Assert.Contains("opacity:0.6", overlay.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("background-color:#123456ff", overlay.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("background-image:linear-gradient(120deg,#113355 0%,#eeaabb 100%)", overlay.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal("独立正文", container.QuerySelector(":scope > .np-cover__inner .np-group p")!.TextContent);
        Assert.NotNull(container.QuerySelector(".np-cover__inner strong"));
        Assert.Equal(["media:1"], cover.CacheTags);

        var legacyGradient = await RenderAsync("""{"type":"core/cover","attrs":{"overlayGradient":"former-theme-gradient"}}""");
        var legacyOverlay = parser.ParseDocument(legacyGradient.Html.Value).QuerySelector(".np-cover__overlay")!;
        Assert.Equal("opacity:1;background-color:transparent", legacyOverlay.GetAttribute("style"));

        // 作者明确选择的源地址不被媒体库原件覆盖；媒体不存在仍保留缓存依赖。
        var explicitSource = await RenderAsync("""{"type":"core/cover","attrs":{"media":1,"src":"/chosen.png?x=1&y=2"}}""");
        Assert.Equal("/chosen.png?x=1&y=2", parser.ParseDocument(explicitSource.Html.Value).QuerySelector("img")!.GetAttribute("src"));
        Assert.Equal(["media:1"], explicitSource.CacheTags);
        var missingMedia = await RenderAsync("""{"type":"core/cover","attrs":{"media":7,"src":"/fallback.png"}}""");
        Assert.Equal("/fallback.png", parser.ParseDocument(missingMedia.Html.Value).QuerySelector("img")!.GetAttribute("src"));
        Assert.Equal(["media:7"], missingMedia.CacheTags);

        // 空封面实测缺省遮罩为 100；没有文章上下文的特色图模式不会偷用旧源地址。
        foreach (var attrs in new[] { "{}", """{"useFeaturedImage":true,"src":"/stale.png","media":1}""", """{"customOverlayGradient":"linear-gradient(#111,#222);display:none"}""" })
        {
            var emptyCover = await RenderAsync("{\"type\":\"core/cover\",\"attrs\":" + attrs + "}");
            var empty = parser.ParseDocument(emptyCover.Html.Value);
            Assert.Null(empty.QuerySelector("img,video"));
            Assert.Equal("opacity:1", empty.QuerySelector(".np-cover__overlay")!.GetAttribute("style"));
            Assert.Empty(empty.QuerySelector(".np-cover__inner")!.Children);
        }

        // 视频使用静音循环内联背景，不吞掉独立子块。
        var videoCover = parser.ParseDocument((await RenderAsync("""
            {"type":"core/cover","attrs":{"backgroundType":"video","src":"/background.mp4","poster":"/poster.png?x=1&y=2","dimRatio":0,"isDark":false},
              "children":[{"type":"core/paragraph","attrs":{"text":"视频上文字"}}]}
            """)).Html.Value);
        var backgroundVideo = videoCover.QuerySelector(".np-cover.is-light > video.np-cover__media")!;
        Assert.NotNull(backgroundVideo);
        Assert.Equal("/background.mp4", backgroundVideo.GetAttribute("src"));
        Assert.Equal("/poster.png?x=1&y=2", backgroundVideo.GetAttribute("poster"));
        Assert.All(new[] { "autoplay", "muted", "loop", "playsinline" }, attribute => Assert.True(backgroundVideo.HasAttribute(attribute)));
        Assert.Equal("true", backgroundVideo.GetAttribute("aria-hidden"));
        Assert.Equal("opacity:0", videoCover.QuerySelector(".np-cover__overlay")!.GetAttribute("style"));
        Assert.Equal("视频上文字", videoCover.QuerySelector(".np-cover__inner p")!.TextContent);
        var badPoster = await RenderAsync("""{"type":"core/cover","attrs":{"backgroundType":"video","src":"/background.mp4","poster":"javascript:alert(1)"}}""");
        Assert.False(parser.ParseDocument(badPoster.Html.Value).QuerySelector("video")!.HasAttribute("poster"));

        var embedded = await RenderAsync("""
            {"type":"core/cover","attrs":{"src":"https://youtu.be/abcdefghijk","media":1,"backgroundType":"embed-video"},
             "children":[{"type":"core/paragraph","attrs":{"text":"外部视频上的正文"}}]}
            """);
        var embedCover = parser.ParseDocument(embedded.Html.Value);
        var player = embedCover.QuerySelector(".np-cover > iframe.np-cover__embed")!;
        var address = new Uri(player.GetAttribute("src")!);
        Assert.Equal("www.youtube-nocookie.com", address.Host);
        Assert.Equal("/embed/abcdefghijk", address.AbsolutePath);
        Assert.Contains("playlist=abcdefghijk", address.Query, StringComparison.Ordinal);
        Assert.Equal("-1", player.GetAttribute("tabindex"));
        Assert.Equal("true", player.GetAttribute("aria-hidden"));
        Assert.Empty(embedded.CacheTags);
        Assert.Equal("外部视频上的正文", embedCover.QuerySelector(".np-cover__inner p")!.TextContent);

        // 固定背景由类控制，保留平铺样式与图片说明，焦点越界会夹紧。
        var fixedCover = parser.ParseDocument((await RenderAsync("""
            {"type":"core/cover","attrs":{"src":"/background.png?x=1&y=2","alt":"山 & 湖","hasParallax":true,"isRepeated":true,"focalPoint":{"x":-1,"y":2}}}
            """)).Html.Value);
        var fixedBackground = fixedCover.QuerySelector("div.np-cover__media.np-cover__media--fixed")!;
        Assert.NotNull(fixedBackground);
        Assert.Equal("img", fixedBackground.GetAttribute("role"));
        Assert.Equal("山 & 湖", fixedBackground.GetAttribute("aria-label"));
        Assert.False(fixedBackground.HasAttribute("aria-hidden"));
        var fixedStyle = fixedBackground.GetAttribute("style");
        Assert.Contains("background-image:url(\"/background.png?x=1&y=2\")", fixedStyle, StringComparison.Ordinal);
        Assert.Contains("background-position:0% 100%", fixedStyle, StringComparison.Ordinal);
        Assert.Contains("background-size:auto;background-repeat:repeat", fixedStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("background-attachment:", fixedStyle, StringComparison.Ordinal);

        // 装饰性平铺背景对辅助技术隐藏，焦点百分比按 WordPress 取整。
        var repeatedCover = parser.ParseDocument((await RenderAsync("""
            {"type":"core/cover","attrs":{"src":"/background.png","isRepeated":true,"focalPoint":{"x":0.125,"y":0.875}}}
            """)).Html.Value);
        var repeatedBackground = repeatedCover.QuerySelector("div.np-cover__media")!;
        Assert.NotNull(repeatedBackground);
        Assert.False(repeatedBackground.ClassList.Contains("np-cover__media--fixed"));
        Assert.Equal("true", repeatedBackground.GetAttribute("aria-hidden"));
        Assert.False(repeatedBackground.HasAttribute("role"));
        Assert.False(repeatedBackground.HasAttribute("aria-label"));
        var repeatedStyle = repeatedBackground.GetAttribute("style");
        Assert.Contains("background-position:13% 88%", repeatedStyle, StringComparison.Ordinal);
        Assert.Contains("background-size:auto;background-repeat:repeat", repeatedStyle, StringComparison.Ordinal);

        // 未经当前编辑器校验的旧数据也不能注入媒体或包装标签，合法子块继续开放。
        foreach (var unsafeUrl in new[] { "javascript:alert(1)", "java\tscript:alert(1)", "data:text/html,evil", "//evil.test/x" })
        {
            foreach (var backgroundType in new[] { "image", "video", "embed-video" })
            {
                var fallback = await RenderAsync(JsonSerializer.Serialize(new
                {
                    type = "core/cover",
                    attrs = new { src = unsafeUrl, backgroundType, tagName = "script", contentPosition = "invalid", dimRatio = 200, customOverlayColor = "url(javascript:x)", focalPoint = new { x = "bad" } },
                    children = new[] { new { type = "core/paragraph", attrs = new { text = "旧正文" } } },
                }));
                var safeCover = parser.ParseDocument(fallback.Html.Value);
                Assert.NotNull(safeCover.QuerySelector("div.np-cover.has-position-center-center"));
                Assert.Null(safeCover.QuerySelector("img,video,iframe,script"));
                Assert.Equal("opacity:1", safeCover.QuerySelector(".np-cover__overlay")!.GetAttribute("style"));
                Assert.Equal("旧正文", safeCover.QuerySelector(".np-cover__inner p")!.TextContent);
            }
        }
    }

    [Fact]
    public async Task 结构与文本类区块表格按钮分组对齐原始HTML栏宽与多列()
    {
        var failures = new List<string>();
        async Task Check(string name, Func<Task> verify)
        {
            try
            { await verify(); }
            catch (Exception error) when (error is not OperationCanceledException) { failures.Add(name + ": " + error); }
        }
        await Check("有限容器与文件", VerifyFiniteContainersAsync);
        await Check("Markdown安全与语义", async () =>
        {
            var markdown = (await RenderAsync("""
                { "type": "core/markdown", "attrs": { "source": "# 标题\n\n- **加粗**\n- [链接](/safe)\n\n```\n<x>\n```\n\n<script>alert(1)</script>\n\n[危险](javascript:alert(1))" } }
                """)).Html.Value;
            Assert.Contains("<h1>标题</h1>", markdown, StringComparison.Ordinal);
            Assert.Contains("<li><strong>加粗</strong></li>", markdown, StringComparison.Ordinal);
            Assert.Contains("href=\"/safe\"", markdown, StringComparison.Ordinal);
            Assert.Contains("<pre><code>&lt;x&gt;", markdown, StringComparison.Ordinal);
            Assert.Contains("&lt;script&gt;", markdown, StringComparison.Ordinal);
            Assert.DoesNotContain("javascript:", markdown, StringComparison.OrdinalIgnoreCase);
        });
        await Check("表格的表头、说明与单元格", async () =>
        {
            // —— 步骤：表格的表头、说明与单元格 ——
            Assert.Equal(
                "<figure class=\"np-block-table\"><table class=\"np-table\">\n"
                + "<thead>\n<tr><th class=\"has-text-align-left\">甲</th><th>乙</th></tr>\n</thead>\n"
                + "<tbody>\n<tr><td>1</td><td class=\"has-text-align-right\"><strong>2</strong></td></tr>\n<tr></tr>\n</tbody>\n</table><figcaption>季度</figcaption></figure>\n",
                (await RenderAsync("""
                    {
                      "type": "core/table",
                      "attrs": {
                        "rows": [ { "cells": ["甲", "乙"], "alignments": ["left", "other class"] },
                          { "cells": ["1", "<strong>2</strong>"], "alignments": [null, "right"] }, { } ],
                        "hasHeader": true,
                        "caption": "季度"
                      }
                    }
                    """)).Html.Value);

            // 没有表头时第一行也进 tbody；一行都没有时不输出
            Assert.Equal(
                "<figure class=\"np-block-table\"><table class=\"np-table\">\n<tbody>\n<tr><td>甲</td></tr>\n</tbody>\n</table></figure>\n",
                (await RenderAsync("""{ "type": "core/table", "attrs": { "rows": [ { "cells": ["甲"] } ] } }""")).Html.Value);
            Assert.True((await RenderAsync("""{ "type": "core/table", "attrs": { "rows": [] } }""")).Html.IsEmpty);

            var merged = (await RenderAsync("""
                {"type":"core/table","attrs":{"hasHeader":true,"rows":[
                  {"cells":["标题"],"spans":[{"colspan":2,"rowspan":2}]},
                  {"cells":["<strong>合并</strong>"],"alignments":["center"],"spans":[{"colspan":2,"rowspan":999}]},
                  {"cells":[]}]}}
                """)).Html.Value;
            Assert.Contains("<th colspan=\"2\">标题</th>", merged, StringComparison.Ordinal);
            Assert.Contains("<td class=\"has-text-align-center\" colspan=\"2\" rowspan=\"2\"><strong>合并</strong></td></tr>\n<tr></tr>", merged, StringComparison.Ordinal);
        });
        await Check("按钮组与按钮", async () =>
        {
            // —— 步骤：按钮组与按钮 ——
            var buttonsHtml = (await RenderAsync("""
                    {
                      "type": "core/buttons",
                      "children": [
                        { "type": "core/button", "attrs": { "text": "按<b>我</b>", "url": "/go", "target": "_blank" } },
                        { "type": "core/button", "attrs": { "text": "空" } }
                      ]
                    }
                    """)).Html.Value;
            using var buttonsDocument = new HtmlParser().ParseDocument(buttonsHtml);
            var buttons = Assert.Single(buttonsDocument.QuerySelectorAll("div.np-buttons"));
            Assert.Contains("is-layout-flex", buttons.ClassList);
            Assert.Single(buttons.ClassList, static name => name.StartsWith("np-layout-", StringComparison.Ordinal));
            Assert.Equal("\n<a class=\"np-button\" href=\"/go\" target=\"_blank\" rel=\"noopener noreferrer\">按<b>我</b></a>\n<a class=\"np-button\">空</a>\n", buttons.InnerHtml);

            foreach (var (type, expected) in new[] { ("submit", "submit"), ("reset", "reset"), ("other", "button") })
            {
                var native = await RenderAsync($$$"""
                    {"type":"core/button","attrs":{"tagName":"button","type":"{{{type}}}","anchor":"action","title":"A&B","text":"<b>操作</b>","url":"/old","target":"_blank","rel":"external"}}
                    """);
                Assert.Equal($"<div class=\"np-button-box\" id=\"action\"><button class=\"np-button\" type=\"{expected}\" title=\"A&amp;B\"><b>操作</b></button></div>\n", native.Html.Value);
            }

            var gaps = await RenderAsync("""{"type":"core/buttons","attrs":{"buttonGap":{"top":"var:preset|spacing|30","left":"12px"}}}""");
            Assert.Contains("style=\"row-gap:var(--np-spacing-30);column-gap:12px\"", gaps.Html.Value, StringComparison.Ordinal);
            var invalidGap = await RenderAsync("""{"type":"core/buttons","attrs":{"buttonGap":{"top":"0","left":"12px;color:red"}}}""");
            Assert.Contains("style=\"row-gap:0\"", invalidGap.Html.Value, StringComparison.Ordinal);
            Assert.Equal("<a class=\"np-button has-text-align-right\">右</a>\n",
                (await RenderAsync("""{ "type": "core/button", "attrs": { "text": "右", "textAlign": "right" } }""")).Html.Value);
            var outline = await RenderAsync("""{"type":"core/button","attrs":{"text":"<b>详情</b>","url":"/detail","style":"outline","customTextColor":"#123456","customFontSize":"21px","customPaddingTop":"12px","border":{"width":"2px","style":"dashed","color":"#334455"}}}""");
            Assert.Contains("is-style-outline", outline.Html.Value, StringComparison.Ordinal);
            Assert.Contains("color:#123456", outline.Html.Value, StringComparison.Ordinal);
            Assert.Contains("font-size:21px", outline.Html.Value, StringComparison.Ordinal);
            Assert.Contains("padding-top:12px", outline.Html.Value, StringComparison.Ordinal);
            Assert.Contains("border-style:dashed", outline.Html.Value, StringComparison.Ordinal);
            Assert.Contains("href=\"/detail\"><b>详情</b></a>", outline.Html.Value, StringComparison.Ordinal);
            foreach (var (width, expected) in new[] {
                ("var:preset|dimension|25", "calc(25% - var(--np-style-block-gap,.5em) * (1 - 25 / 100))"),
                ("40%", "calc(40% - var(--np-style-block-gap,.5em) * (1 - 40 / 100))"),
                ("var:preset|dimension|100", "100%"), ("180px", "180px"), ("0px", "0px"),
            })
            {
                var drawn = (await RenderAsync($$$"""{"type":"core/button","attrs":{"text":"按钮","url":"/x","buttonWidth":"{{{width}}}"}}""")).Html.Value;
                Assert.Contains("--np-button-width:" + expected + ";", drawn, StringComparison.Ordinal);
                Assert.Contains("<a class=\"np-button\" href=\"/x\">按钮</a></div>", drawn, StringComparison.Ordinal);
            }
            foreach (var width in new[] { "0", "12px;color:red" })
                Assert.DoesNotContain("np-button-box", (await RenderAsync($$$"""{"type":"core/button","attrs":{"text":"按钮","buttonWidth":"{{{width}}}"}}""")).Html.Value, StringComparison.Ordinal);
            Assert.Empty((await RenderAsync("""{"type":"core/button","attrs":{"text":"","buttonWidth":"180px"}}""")).Html.Value);
        });
        await Check("段落与标题的文本对齐与首字下沉", async () =>
        {
            // —— 步骤：段落与标题的文本对齐与首字下沉 ——
            Assert.Equal("<p class=\"has-text-align-center has-drop-cap\">甲</p>\n", (await RenderAsync("""{ "type": "core/paragraph", "attrs": { "text": "甲", "align": "center", "dropCap": true } }""")).Html.Value);
            Assert.Equal("<p class=\"has-drop-cap\">甲</p>\n", (await RenderAsync("""{ "type": "core/paragraph", "attrs": { "text": "甲", "dropCap": true } }""")).Html.Value);

            // 显式左对齐保留方向；缺省时继续输出普通段落。
            Assert.Equal("<p class=\"has-text-align-left\">甲</p>\n", (await RenderAsync("""{ "type": "core/paragraph", "attrs": { "text": "甲", "align": "left" } }""")).Html.Value);
            Assert.Equal("<h3 class=\"has-text-align-right\">甲</h3>\n", (await RenderAsync("""{ "type": "core/heading", "attrs": { "text": "甲", "level": 3, "align": "right" } }""")).Html.Value);

            // 自己的 class 与 supports 包装（标题支持锚点）合并
            Assert.Equal("<h2 class=\"has-text-align-center\" id=\"x\">甲</h2>\n", (await RenderAsync("""{ "type": "core/heading", "attrs": { "text": "甲", "align": "center", "anchor": "x" } }""")).Html.Value);

            // 段落与标题使用同一渐变能力。预设渐变可叠加预设底色，自定义渐变则覆盖预设底色类。
            foreach (var type in new[] { "core/paragraph", "core/heading" })
            {
                var presetGradient = (await RenderAsync($$$"""{"type":"{{{type}}}","attrs":{"text":"甲","backgroundColor":"base","gradient":"sunset"}}""")).Html.Value;
                Assert.Contains("has-sunset-gradient-background", presetGradient, StringComparison.Ordinal);
                Assert.Contains("has-base-background-color", presetGradient, StringComparison.Ordinal);
                var customGradient = (await RenderAsync($$$"""{"type":"{{{type}}}","attrs":{"text":"甲","backgroundColor":"base","customGradient":"linear-gradient(#abc,#def,#fff)"}}""")).Html.Value;
                Assert.Contains("background-image:linear-gradient(#abc,#def,#fff)", customGradient, StringComparison.Ordinal);
                Assert.DoesNotContain("has-base-background-color", customGradient, StringComparison.Ordinal);
                var rejected = (await RenderAsync($$$"""{"type":"{{{type}}}","attrs":{"text":"甲","customGradient":"linear-gradient(0deg,#abc,url(https://example.com/i))"}}""")).Html.Value;
                Assert.DoesNotContain("background-image", rejected, StringComparison.Ordinal);
                var border = (await RenderAsync($$$$"""{"type":"{{{{type}}}}","attrs":{"text":"甲","border":{"color":"var:preset|color|primary","style":"dashed","width":"2px"},"borderRight":{"color":"url(/x)","width":"3px"},"borderRadius":{"topRight":"7px"}}}""")).Html.Value;
                Assert.Contains("has-border-color has-primary-border-color", border, StringComparison.Ordinal);
                Assert.Contains("border-color:var(--np-color-primary);border-style:dashed;border-width:2px;border-top-right-radius:7px;border-right-width:3px", border, StringComparison.Ordinal);
                Assert.DoesNotContain("url(", border, StringComparison.Ordinal);
            }
        });
        await Check("老渲染器的根元素都带上 supports 包装", async () =>
        {
            // —— 步骤：老渲染器的根元素都带上 supports 包装 ——
            // 分组的 tagName 生效，宽屏对齐与背景色由管线算好
            Assert.Equal(
                "<section class=\"np-group is-layout-flow np-layout-ZGVmYXVsdHx8fGNlbnRlcnx2YXIoLS1ucC1zdHlsZS1ibG9jay1nYXAsMS4ycmVtKXwwcHh8MHB4 alignwide has-background has-brand-background-color\">\n<p>甲</p>\n</section>\n",
                (await RenderAsync("""
                    {
                      "type": "core/group",
                      "attrs": { "tagName": "section", "align": "wide", "backgroundColor": "brand" },
                      "children": [ { "type": "core/paragraph", "attrs": { "text": "甲" } } ]
                    }
                    """)).Html.Value);

            // 引用、代码、列表、列表项、分隔线
            Assert.Equal("<blockquote class=\"np-block-quote alignfull\"><p>甲</p></blockquote>\n", (await RenderAsync("""{ "type": "core/quote", "attrs": { "text": "甲", "align": "full" } }""")).Html.Value);
            var quote = (await RenderAsync("""
                { "type": "core/quote", "attrs": { "text":"甲", "citation":"出处 <b>", "anchor":"sample-quote", "align":"wide", "textAlign":"right" },
                  "children":[{ "type":"core/paragraph", "attrs":{"text":"乙"} },
                    { "type":"core/list", "children":[{ "type":"core/list-item", "attrs":{"text":"丙"} }] }] }
                """)).Html.Value;
            Assert.Contains("alignwide", quote, StringComparison.Ordinal);
            Assert.Contains("has-text-align-right", quote, StringComparison.Ordinal);
            Assert.Contains("id=\"sample-quote\"", quote, StringComparison.Ordinal);
            Assert.Contains("<p>甲</p><p>乙</p>\n<ul>\n<li>丙</li>\n</ul>\n<cite>出处 &lt;b&gt;</cite></blockquote>", quote, StringComparison.Ordinal);
            Assert.Contains("<blockquote class=\"np-block-quote aligncenter\"><p>旧</p>", (await RenderAsync("""{ "type":"core/quote", "attrs":{"align":"center"}, "children":[{"type":"core/paragraph","attrs":{"text":"旧"}}] }""")).Html.Value, StringComparison.Ordinal);
            var richCitation = (await RenderAsync("""
                {"type":"core/quote","attrs":{"text":"引文","citationFormat":"html","citation":" <strong onclick='bad()'>作者</strong> &amp; &lt;b&gt; "}}
                """)).Html.Value;
            Assert.Contains("<cite> <strong>作者</strong> &amp; &lt;b&gt; </cite>", richCitation, StringComparison.Ordinal);
            Assert.DoesNotContain("onclick", richCitation, StringComparison.Ordinal);
            const string languageMarks = "<bdo lang='fr' dir='rtl' onclick='bad()'><kbd>bonjour &amp; au revoir</kbd></bdo>";
            var translated = (await RenderAsync(JsonSerializer.Serialize(new { type = "core/quote", attrs = new { citationFormat = "html", citation = languageMarks } }))).Html.Value;
            const string safeMarks = """<bdo lang="fr" dir="rtl"><kbd>bonjour &amp; au revoir</kbd></bdo>""";
            Assert.Contains("<cite>" + safeMarks + "</cite>", translated, StringComparison.Ordinal);
            var keyboardCode = (await RenderAsync(JsonSerializer.Serialize(new { type = "core/code", attrs = new { text = "bonjour & au revoir", formattedText = languageMarks } }))).Html.Value;
            Assert.Equal("<pre><code>" + safeMarks + "</code></pre>\n", keyboardCode);
            const string inlineImage = "<img class='wp-image-15 other' src='/a.png' alt='山景' style='width: 150px; position: fixed' onerror='bad()'>";
            const string safeImage = """<img class="wp-image-15" style="width: 150px;" src="/a.png" alt="山景">""";
            var inlineSanitizer = new RichTextSanitizer();
            Assert.Equal("前" + safeImage + "后", inlineSanitizer.SanitizeBlockInline("前" + inlineImage + "后"));
            Assert.Equal("前后", inlineSanitizer.SanitizeInline("前" + inlineImage + "后"));
            foreach (var unsafeUrl in new[] { "javascript:bad", "//example.test/p.png", "data:image/png;base64,x", "https://x:y@example.test/p.png" })
                Assert.Equal("前后", inlineSanitizer.SanitizeBlockInline($"前<img src='{unsafeUrl}'>后"));
            var imageCode = (await RenderAsync(JsonSerializer.Serialize(new { type = "core/code", attrs = new { text = "前后", formattedText = "前" + inlineImage + "后" } }))).Html.Value;
            Assert.Equal("<pre><code>前" + safeImage + "后</code></pre>\n", imageCode);
            Assert.Equal("<span>普通文字</span>", inlineSanitizer.SanitizeBlockInline("<span style='width: 150px'>普通文字</span>"));
            const string math = """<math data-latex="x^2"><semantics><msup><mi>x</mi><mn>2</mn></msup><annotation encoding="application/x-tex">x^2</annotation></semantics></math>""";
            Assert.Equal(math, InlineMath.Markup(math));
            Assert.Equal("前" + math + "后", inlineSanitizer.SanitizeBlockInline("前" + math + "后"));
            Assert.Equal("前后", inlineSanitizer.SanitizeInline("前" + math + "后"));
            var mathCode = (await RenderAsync(JsonSerializer.Serialize(new { type = "core/code", attrs = new { text = "前x^2后", formattedText = "前" + math + "后" } }))).Html.Value;
            Assert.Equal("<pre><code>前" + math + "后</code></pre>\n", mathCode);
            const string unsafeMath = """<math data-latex="x" onclick="bad()"><mrow><mi style="background:url(https://bad.test)">x</mi><annotation-xml><script>alert(1)</script></annotation-xml><maction href="javascript:bad()"><mi>不要</mi></maction></mrow></math>""";
            const string safeMath = """<math data-latex="x"><mrow><mi>x</mi></mrow></math>""";
            Assert.Equal(safeMath, InlineMath.Markup(unsafeMath));
            Assert.Equal(safeMath, inlineSanitizer.SanitizeBlock(unsafeMath));
            Assert.Null(InlineMath.Markup("<math><mi>x</mi></math>"));
            Assert.Null(InlineMath.Markup("""<!DOCTYPE math [<!ENTITY leak SYSTEM "file:///secret">]><math data-latex="x">&leak;</math>"""));
            Assert.Equal("<pre class=\"x\"><code>&lt;b&gt;</code></pre>\n", (await RenderAsync("""{ "type": "core/code", "attrs": { "text": "<b>", "className": "x" } }""")).Html.Value);
            var code = (await RenderAsync("""
                { "type": "core/code", "attrs": { "text": "  <tag>\n\n &\t文字", "language": "c#", "blockWidth": "wide",
                  "anchor": "sample-code", "customMarginTop": "12px", "customMarginLeft": "23px", "border": { "width": "2px", "style": "dashed" } } }
                """)).Html.Value;
            Assert.Contains("alignwide", code, StringComparison.Ordinal);
            Assert.Contains("id=\"sample-code\"", code, StringComparison.Ordinal);
            Assert.Contains("margin-top:12px", code, StringComparison.Ordinal);
            Assert.DoesNotContain("margin-left", code, StringComparison.Ordinal);
            Assert.Contains("border-style:dashed", code, StringComparison.Ordinal);
            Assert.Contains("&lt;tag&gt;", code, StringComparison.Ordinal);
            Assert.Contains("<code class=\"language-c#\">  <tag>\n\n &\t文字</code>", System.Net.WebUtility.HtmlDecode(code), StringComparison.Ordinal);
            Assert.DoesNotContain("alignfull", (await RenderAsync("""{ "type": "core/code", "attrs": { "text": "x", "blockWidth": "full" } }""")).Html.Value, StringComparison.Ordinal);
            var styledCode = (await RenderAsync("""
                { "type": "core/code", "attrs": { "text": "  <tag>\n\n &\t文字", "formattedText": "<strong onclick='x()'>  &lt;t</strong>ag&gt;\n\n &amp;\t文字" } }
                """)).Html.Value;
            Assert.Contains("<strong>  &lt;t</strong>", styledCode, StringComparison.Ordinal);
            Assert.DoesNotContain("onclick", styledCode, StringComparison.Ordinal);
            Assert.Contains("ag>\n\n &\t文字</code>", System.Net.WebUtility.HtmlDecode(styledCode), StringComparison.Ordinal);
            var stale = (await RenderAsync("""{ "type":"core/code", "attrs": { "text":"<new>", "formattedText":"<b>out of date</b>" } }""")).Html.Value;
            Assert.Equal("<pre><code>&lt;new&gt;</code></pre>\n", stale);
            Assert.Equal("<ul class=\"x\">\n<li class=\"y\">甲</li>\n</ul>\n", (await RenderAsync("""
                { "type": "core/list", "attrs": { "className": "x" }, "children": [ { "type": "core/list-item", "attrs": { "text": "甲", "className": "y" } } ] }
                """)).Html.Value);
            var reversed = (await RenderAsync("""{ "type":"core/list", "attrs":{"ordered":true,"type":"upper-roman","start":-3,"reversed":true,"customMarginTop":"12px"} }""")).Html.Value;
            Assert.Contains("list-style-type:upper-roman;margin-top:12px", reversed, StringComparison.Ordinal);
            Assert.Contains(" reversed start=\"-3\"", reversed, StringComparison.Ordinal);
            Assert.Contains("<ol reversed>", (await RenderAsync("""{ "type":"core/list","attrs":{"ordered":true,"reversed":true} }""")).Html.Value, StringComparison.Ordinal);
            Assert.Contains("<ul reversed start=\"1\">", (await RenderAsync("""{ "type":"core/list","attrs":{"reversed":true,"type":"upper-roman","start":1} }""")).Html.Value, StringComparison.Ordinal);
            Assert.Equal("<hr class=\"np-block-separator x\">\n", (await RenderAsync("""{ "type": "core/separator", "attrs": { "className": "x" } }""")).Html.Value);

            // 列表项里嵌子列表
            Assert.Equal(
                "<li>甲\n<ul>\n<li>乙</li>\n</ul>\n</li>\n",
                (await RenderAsync("""
                    {
                      "type": "core/list-item",
                      "attrs": { "text": "甲" },
                      "children": [ { "type": "core/list", "children": [ { "type": "core/list-item", "attrs": { "text": "乙" } } ] } ]
                    }
                    """)).Html.Value);
        });
        await Check("原始 HTML 只在确实有包装时才包一层 div", async () =>
        {
            // —— 步骤：原始 HTML 只在确实有包装时才包一层 div ——
            Assert.Equal("<div class=\"raw\">x</div>\n", (await RenderAsync("""{ "type": "core/html", "attrs": { "html": "<div class=\"raw\">x</div>" } }""")).Html.Value);
            Assert.Equal("<div class=\"x\"><b>y</b></div>\n", (await RenderAsync("""{ "type": "core/html", "attrs": { "html": "<b>y</b>", "className": "x" } }""")).Html.Value);
        });
        await Check("栏宽只在是安全值时输出 flex-basis", async () =>
        {
            // —— 步骤：栏宽只在是安全值时输出 flex-basis ——
            const string columnClass = "np-column is-layout-flow np-layout-ZGVmYXVsdHx8fGNlbnRlcnx2YXIoLS1ucC1zdHlsZS1ibG9jay1nYXAsMS4ycmVtKXwwcHh8MHB4";
            // 百分比、px、rem、em：进 style；单栏现在沿原生提供默认流布局。
            Assert.Equal(
                $"<div class=\"{columnClass}\" style=\"flex-basis:33.3%\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/column", "attrs": { "width": "33.3%" } }""")).Html.Value);
            Assert.Equal(
                $"<div class=\"{columnClass}\" style=\"flex-basis:240px\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/column", "attrs": { "width": "240px" } }""")).Html.Value);
            Assert.Equal(
                $"<div class=\"{columnClass}\" style=\"flex-basis:20rem\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/column", "attrs": { "width": "20rem" } }""")).Html.Value);

            // 空、没单位、带函数或引号的值：一律不输出（style 里只放自己可控的值）
            foreach (var width in new[] { "", "30", "calc(100% - 1rem)", "30%;color:red", "auto", "30 %", "\"30%\"", "-30%" })
            {
                var json = System.Text.Json.JsonSerializer.Serialize(width);
                Assert.Equal(
                    $"<div class=\"{columnClass}\">\n</div>\n",
                    (await RenderAsync($$"""{ "type": "core/column", "attrs": { "width": {{json}} } }""")).Html.Value);
            }
        });
        await Check("多列的垂直对齐出类名，top 不出", async () =>
        {
            // —— 步骤：多列的垂直对齐出类名，top 不出 ——
            Assert.Equal(
                "<div class=\"np-columns is-vertically-aligned-center\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/columns", "attrs": { "verticalAlign": "center" } }""")).Html.Value);
            Assert.Equal(
                "<div class=\"np-columns is-vertically-aligned-bottom\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/columns", "attrs": { "verticalAlign": "bottom" } }""")).Html.Value);

            // top 是缺省值，不出类；不认识的值也不出
            Assert.Equal(
                "<div class=\"np-columns\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/columns", "attrs": { "verticalAlign": "top" } }""")).Html.Value);
            Assert.Equal(
                "<div class=\"np-columns\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/columns", "attrs": { "verticalAlign": "middle" } }""")).Html.Value);

            // 自定义 class 与对齐一起：渲染器的类在前、supports 包装的类在后
            Assert.Equal(
                "<div class=\"np-columns is-vertically-aligned-center alignwide\">\n</div>\n",
                (await RenderAsync("""{ "type": "core/columns", "attrs": { "verticalAlign": "center", "align": "wide" } }""")).Html.Value);
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

    }

    [Fact]
    public async Task 引用背景图与渐变并存时优先显示图片并逐项校验地址和布局()
    {
        const string url = "/media/山景.png?size=2&v=1";
        var image = JsonSerializer.SerializeToElement(new { url, id = 15, source = "file", title = "山景", ignored = true });
        Assert.Equal("""{"url":"/media/山景.png?size=2&v=1","id":15,"source":"file","title":"山景"}""", BlockBackground.Read("backgroundImage", image));
        var block = new
        {
            type = "core/quote",
            attrs = new { backgroundImage = image, backgroundSize = "180px", backgroundPosition = "20% 30%", backgroundRepeat = "no-repeat", backgroundAttachment = "fixed", customGradient = "linear-gradient(120deg,#123456,#abcdef)" },
        };
        var html = (await RenderAsync(JsonSerializer.Serialize(block))).Html.Value;
        Assert.Contains("linear-gradient(", html, StringComparison.Ordinal);
        Assert.Contains("background-image:url(&quot;/media/山景.png?size=2&amp;v=1&quot;)", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("linear-gradient(", StringComparison.Ordinal) < html.IndexOf("background-image:url(", StringComparison.Ordinal));
        Assert.Contains("background-size:180px auto;background-position:20% 30%;background-repeat:no-repeat;background-attachment:fixed", html, StringComparison.Ordinal);
        foreach (var bad in new[] { "data:image/png;base64,i", "javascript:x", "//example.test/a", "https://a:b@example.test/x", "/x\";color:red", "/x\\y", "/x\nq", "/</style>" })
        {
            var value = JsonSerializer.SerializeToElement(new { url = bad });
            Assert.Null(BlockBackground.CssValue("backgroundImage", value));
        }
        Assert.Null(BlockBackground.Read("backgroundPosition", JsonSerializer.SerializeToElement("112% 20%")));
        Assert.Equal("50% 0", BlockBackground.Read("backgroundPosition", JsonSerializer.SerializeToElement("50% 0")));
        Assert.Null(BlockBackground.Read("backgroundSize", JsonSerializer.SerializeToElement("url(x)")));
    }

    [Fact]
    public async Task 引用元素样式仅作用于合法目标且悬停不产生默认链接标记()
    {
        using var source = JsonDocument.Parse("""
            {"h2":{"color":{"background":"#f00","text":"#aabbcc87"}},"link":{"color":{"text":"var(--wp--preset--color--primary)"},
            ":hover":{"color":{"text":"#12345680"}}},"heading":{"color":{"gradient":"linear-gradient(120deg,#123456,#abcdef)"}},
            "h6":{"color":{"text":"url(/unexpected)"}},"body":{"color":{"text":"#000"}}}
            """);
        var elements = source.RootElement;
        var clean = BlockElements.Normalize(elements)!;
        Assert.Equal("var:preset|color|primary", clean["link"]!["color"]!["text"]!.GetValue<string>());
        Assert.False(clean.ContainsKey("body"));
        Assert.False(clean.ContainsKey("h6"));
        var scoped = BlockElements.Scoped(elements)!.Value;
        Assert.Equal(scoped, BlockElements.Scoped(JsonSerializer.SerializeToElement(clean)));
        Assert.Contains("." + scoped.ClassName + " a:where(:not(.np-button,.wp-element-button,.wp-block-button__link)){color:var(--np-color-primary)}", scoped.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(":hover{color:#12345680}", scoped.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(" h6{background-image:linear-gradient(120deg,#123456,#abcdef)}." + scoped.ClassName + " h2{color:#aabbcc87;background-color:#f00}", scoped.Stylesheet, StringComparison.Ordinal);
        var html = (await RenderAsync(JsonSerializer.Serialize(new { type = "core/quote", attrs = new { elements } }))).Html.Value;
        Assert.Contains("has-link-color", html, StringComparison.Ordinal);
        Assert.Contains(scoped.ClassName, html, StringComparison.Ordinal);
        var hoverOnly = await RenderAsync("""
            {"type":"core/quote","attrs":{"className":"author has-link-color","elements":{"link":{":hover":{"color":{"text":"#abc"}}}}}}
            """);
        Assert.Contains("author", hoverOnly.Html.Value, StringComparison.Ordinal);
        Assert.Contains("np-custom-css-", hoverOnly.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("has-link-color", hoverOnly.Html.Value, StringComparison.Ordinal);
        Assert.Null(BlockElements.Scoped(JsonSerializer.SerializeToElement(new { h1 = new { color = new { gradient = "url(/bad)" } } })));
    }

    [Fact]
    public async Task 脚注随引用阅读顺序重排且删除末项保留空列表()
    {
        const string bodyId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
        const string citeId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
        const string unused = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var sanitizer = new BlockSanitizer(new RichTextSanitizer(), registry);
        var tree = BlockTree.Parse(JsonSerializer.Serialize(new
        {
            v = 1,
            blocks = new object[]
            {
                new { type = "core/quote", attrs = new { citationFormat = "html", citation = BlockFootnotes.Reference(citeId, 9) }, children = new[] { new { type = "core/paragraph", attrs = new { text = BlockFootnotes.Reference(bodyId, 8) } } } },
                new { type = "core/footnotes", attrs = new { notes = new[] { new { id = citeId, content = "乙" }, new { id = unused, content = "未引用" }, new { id = bodyId, content = "<em onclick='bad()'>甲</em>" } } } },
            },
        }));
        var clean = sanitizer.Sanitize(tree, new SanitizeContext());
        Assert.Equal(BlockFootnotes.Reference(bodyId, 1), clean.Blocks[0].Children[0].GetString("text"));
        Assert.Equal(BlockFootnotes.Reference(citeId, 2), clean.Blocks[0].GetString("citation"));
        var notes = clean.Blocks[1].Attrs!.Value.GetProperty("notes");
        Assert.Equal([bodyId, citeId], notes.EnumerateArray().Select(note => note.GetProperty("id").GetString()));
        Assert.Equal("<em>甲</em>", notes[0].GetProperty("content").GetString());
        Assert.Equal(clean.ToJson(), sanitizer.Sanitize(clean, new SanitizeContext()).ToJson());
        var html = (await RenderAsync(JsonSerializer.Serialize(clean.Blocks[1], BlockTreeJsonContext.Default.Block))).Html.Value;
        Assert.Contains($"<li id=\"{bodyId}\"><em>甲</em> <a href=\"#{bodyId}-link\"", html, StringComparison.Ordinal);
        var empty = sanitizer.Sanitize(new BlockTree { Blocks = [clean.Blocks[1]] }, new SanitizeContext());
        Assert.Empty(empty.Blocks[0].Attrs!.Value.GetProperty("notes").EnumerateArray());
        Assert.True((await RenderAsync(JsonSerializer.Serialize(empty.Blocks[0], BlockTreeJsonContext.Default.Block))).Html.IsEmpty);
        var repeated = clean.Blocks[0].Children[0];
        var duplicate = sanitizer.Sanitize(new BlockTree { Blocks = [repeated, repeated, clean.Blocks[1]] }, new SanitizeContext());
        var copies = duplicate.Blocks[2].Attrs!.Value.GetProperty("notes");
        Assert.Equal(2, copies.GetArrayLength());
        var copyId = copies[1].GetProperty("id").GetString();
        Assert.NotEqual(bodyId, copyId);
        Assert.Equal(BlockFootnotes.Reference(copyId, 2), duplicate.Blocks[1].GetString("text"));
        Assert.Equal("<em>甲</em>", copies[1].GetProperty("content").GetString());
        Assert.Equal(duplicate.ToJson(), sanitizer.Sanitize(duplicate, new SanitizeContext()).ToJson());
    }

    /// <summary>九种有限容器共用一个站点，核对定义、语义关联、外观落点和请求资源。</summary>
    private static async Task VerifyFiniteContainersAsync()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var failures = new List<string>();
        async Task Check(string name, Func<Task> verify)
        {
            try
            { await verify(); }
            catch (Exception error) when (error is not OperationCanceledException) { failures.Add(name + ": " + error); }
        }
        var contracts = new[]
        {
            (Type: "details", Parent: "", Kind: BlockContentKind.TextBlocks, Allowed: Array.Empty<string>()),
            (Type: "accordion", Parent: "", Kind: BlockContentKind.Blocks, Allowed: new[] { "core/accordion-item" }),
            (Type: "accordion-item", Parent: "accordion", Kind: BlockContentKind.Blocks, Allowed: new[] { "core/accordion-heading", "core/accordion-panel" }),
            (Type: "accordion-heading", Parent: "accordion-item", Kind: BlockContentKind.Inline, Allowed: Array.Empty<string>()),
            (Type: "accordion-panel", Parent: "accordion-item", Kind: BlockContentKind.Blocks, Allowed: Array.Empty<string>()),
            (Type: "tabs", Parent: "", Kind: BlockContentKind.Blocks, Allowed: new[] { "core/tab-list", "core/tab-panels" }),
            (Type: "tab-list", Parent: "tabs", Kind: BlockContentKind.None, Allowed: Array.Empty<string>()),
            (Type: "tab-panels", Parent: "tabs", Kind: BlockContentKind.Blocks, Allowed: new[] { "core/tab-panel" }),
            (Type: "tab-panel", Parent: "tab-panels", Kind: BlockContentKind.Blocks, Allowed: Array.Empty<string>()),
        };
        foreach (var contract in contracts)
        {
            await Check(contract.Type + " 定义", () =>
            {
                var definition = Assert.Single(registry.All, value => value.Name == "core/" + contract.Type);
                Assert.Equal(contract.Kind, definition.Content.Kind);
                Assert.Equal(contract.Allowed, definition.Content.Allowed);
                Assert.Equal(contract.Parent.Length == 0 ? [] : new[] { "core/" + contract.Parent }, definition.Parent);
                Assert.Equal(contract.Type is not ("accordion-heading" or "accordion-panel" or "tab-list" or "tab-panels" or "tab-panel"), definition.Supports.Visibility);
                Assert.Equal(contract.Type is not ("accordion-heading" or "accordion-panel" or "tab-list" or "tab-panels"), definition.Supports.Lock);
                Assert.Equal(contract.Type == "accordion-panel", definition.Supports.TemplateLock);
                Assert.True(definition.Supports.Padding);
                Assert.Equal(contract.Type is not ("accordion-heading" or "tab-panels"), definition.Supports.Layout);
                Assert.Equal(contract.Type is "details" or "accordion" or "accordion-heading" or "tabs" or "tab-panel", definition.Supports.Anchor);
                Assert.Equal(contract.Type is "details" or "accordion" or "accordion-item" or "accordion-heading" or "accordion-panel", definition.Supports.Gradients);
                Assert.Equal(contract.Type is "accordion" or "accordion-item" or "accordion-heading" or "accordion-panel", definition.Supports.Shadow);
                Assert.Equal(contract.Type is "details" or "accordion" or "accordion-item" or "accordion-heading" or "accordion-panel", definition.Supports.LetterSpacing);
                Assert.Equal(contract.Type is "details" or "accordion" or "accordion-item" or "accordion-panel", definition.Supports.LineHeight);
                Assert.Equal(contract.Type is not ("accordion-heading" or "tab-panels"), definition.Supports.BlockGap);
                Assert.Equal(contract.Type == "tabs" ? new[] { "left", "center", "right", "wide", "full" } : contract.Type is "details" or "accordion" ? new[] { "wide", "full" } : [], definition.Supports.Align);
                if (contract.Type == "details")
                {
                    Assert.Equal("summary", definition.Content.Attribute);
                }
                if (contract.Type == "accordion-heading")
                {
                    Assert.Equal("title", definition.Content.Attribute);
                }
                return Task.CompletedTask;
            });
        }
        await Check("标签页持久属性", () =>
        {
            var tabs = registry.All.Single(value => value.Name == "core/tabs");
            Assert.Equal(BlockAttributeType.WholeNumber, tabs.Attribute("activeTabIndex")!.Type);
            Assert.Null(tabs.Attribute("editorActiveTabIndex"));
            var layout = registry.All.Single(value => value.Name == "core/tab-list").Attribute("layout")!.Default!.Value;
            Assert.Equal("flex", layout.GetProperty("type").GetString());
            Assert.Equal("wrap", layout.GetProperty("flexWrap").GetString());
            return Task.CompletedTask;
        });
        Block Make(string type, string attrs = "{}", params Block[] children) => new() { Type = "core/" + type, Attrs = JsonSerializer.Deserialize<JsonElement>(attrs), Children = children };
        var heading = Make("accordion-heading", """{"title":"标题<strong>粗体</strong><script>finiteAttack()</script><a href='javascript:finiteAttack()' onclick='finiteAttack()'>链接</a>","customPaddingTop":"13px","border":{"width":"2px","style":"solid"},"shadow":"2px 3px 4px #123456","letterSpacing":"2px","textDecoration":"underline","customFontSize":"23px"}""");
        var nestedTabs = Make("tabs", """{"activeTabIndex":1}""", Make("tab-list", """{"tabs":[{"label":"内甲"},{"label":"内乙"}]}"""), Make("tab-panels", children: [Make("tab-panel"), Make("tab-panel")]));
        var nested = Make("accordion", """{"headingLevel":4,"showIcon":false}""", Make("accordion-item", children: [Make("accordion-heading", """{"title":"嵌套标题"}"""), Make("accordion-panel", children: [nestedTabs])]));
        var accordion = Make("accordion", """{"autoclose":true,"iconPosition":"left","headingLevel":2,"ariaLabel":"问题"}""",
            Make("accordion-item", """{"openByDefault":true}""", heading, Make("accordion-panel", children: [nested])),
            Make("accordion-item", children: [Make("accordion-heading", """{"title":"关闭标题"}"""), Make("accordion-panel")]));
        var tabs = Make("tabs", """{"activeTabIndex":1,"editorActiveTabIndex":0,"unknown":{"preserved":true}}""",
            Make("tab-list", """{"tabs":[{"label":"甲<em>斜体</em>"},{"label":"乙<script>finiteAttack()</script>"}],"customTextColor":"#123456","customBackgroundColor":"#abcdef","customPaddingTop":"11px","border":{"width":"3px","style":"solid"},"customFontSize":"21px","customBlockGap":"17px"}"""),
            Make("tab-panels", children: [Make("tab-panel", children: [Make("paragraph", """{"text":"第一面板"}""")]), Make("tab-panel", children: [accordion])]));
        var tree = new BlockTree { Blocks = [Make("group", children: [tabs, tabs]), Make("details", """{"summary":"摘要<em>斜体</em>","name":"互斥组","showContent":true}""", Make("paragraph", """{"text":"详情正文"}""")), Make("details")] };
        var original = tree.ToJson();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var renderer = new CoreBlockRenderer(registry, scope.ServiceProvider);
        Task CheckRequest(string name, Func<Task> verify) => Check(name, async () =>
        {
            var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            var previous = accessor.HttpContext;
            accessor.HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            try
            {
                await verify();
            }
            finally
            {
                accessor.HttpContext = previous;
            }
        });
        await Check("收起详情的图片优先级", async () =>
        {
            var visibleImage = Make("image", """{"src":"/visible.jpg","alt":"可见图片"}""");
            var embeddedImage = Make("image", """{"src":"/embedded.jpg","alt":"内层图片"}""");
            var collapsed = Make("details", """{"summary":"关闭"}""", Make("group", children: [
                Make("details", """{"summary":"内层","showContent":true}""", embeddedImage),
            ]));
            var images = new BlockTree
            {
                Blocks = [visibleImage, collapsed, Make("details", """{"summary":"展开","showContent":true}""", embeddedImage)],
            };
            using var document = new HtmlParser().ParseDocument((await renderer.RenderDocumentAsync(images, cancellationToken: Ct)).Html.Value);
            var rendered = document.QuerySelectorAll("img");
            Assert.Equal(new string?[] { null, "low", null }, rendered.Select(image => image.GetAttribute("fetchpriority")));
            Assert.Equal(new[] { "/visible.jpg", "/embedded.jpg", "/embedded.jpg" }, rendered.Select(image => image.GetAttribute("src")));
        });
        await Check("文件定义与空源", async () =>
        {
            var definition = Assert.Single(registry.All, value => value.Name == "core/file");
            Assert.Equal(BlockContentKind.None, definition.Content.Kind);
            Assert.Equal(BlockAttributeType.Media, definition.Attribute("media")!.Type);
            Assert.True(definition.Attribute("showDownloadButton")!.Default!.Value.GetBoolean());
            Assert.Equal(600, definition.Attribute("previewHeight")!.Default!.Value.GetInt32());
            Assert.Equal(BlockAttributeType.Number, definition.Attribute("previewHeight")!.Type);
            Assert.Equal(0d, definition.Attribute("previewHeight")!.Min);
            Assert.Null(definition.Attribute("displayPreview")!.Default);
            foreach (var attrs in new[] { "{}", """{"href":""}""", """{"media":7}""", """{"href":"javascript:alert(1)"}""", """{"href":"data:text/html,attack"}""" })
            {
                Assert.True((await RenderAsync("{\"type\":\"core/file\",\"attrs\":" + attrs + "}")).Html.IsEmpty);
            }
            var fromMedia = await RenderAsync("""{"type":"core/file","attrs":{"media":1,"fileName":"媒体原件"}}""");
            Assert.Contains("href=\"/media/a.webp\"", fromMedia.Html.Value, StringComparison.Ordinal);
            Assert.Equal(new[] { "media:1" }, fromMedia.CacheTags);
            var fallback = await RenderAsync("""{"type":"core/file","attrs":{"media":7,"href":"/retained.zip"}}""");
            Assert.Equal(new[] { "media:7" }, fallback.CacheTags);
            Assert.Contains("href=\"/retained.zip\"", fallback.Html.Value, StringComparison.Ordinal);
        });
        await Check("文件双链接与标签安全", async () =>
        {
            var files = new BlockTree
            {
                Blocks = [
                Make("file", """{"href":"/one.pdf","fileId":"file-one","fileName":"甲<em>文件</em><a href='/nested'>链接</a><script>fileAttack()</script>","textLinkHref":"/article","textLinkTarget":"_blank","downloadButtonText":"取<strong>甲</strong><a href='/nested'>原件</a>","displayPreview":true,"previewHeight":720}"""),
                Make("file", """{"href":"/two.zip","fileId":"file-two","fileName":"乙","downloadButtonText":"取乙"}""") ]
            };
            using var document = new HtmlParser().ParseDocument((await renderer.RenderDocumentAsync(files, cancellationToken: Ct)).Html.Value);
            var roots = document.QuerySelectorAll("div.wp-block-file");
            Assert.Equal(2, roots.Length);
            for (var index = 0; index < roots.Length; index++)
            {
                var link = roots[index].QuerySelector("a:not([download])")!;
                var download = roots[index].QuerySelector("a[download]")!;
                Assert.Equal(index == 0 ? "file-one" : "file-two", link.Id);
                Assert.Equal(link.Id, download.GetAttribute("aria-describedby"));
                Assert.Equal(index == 0 ? "/one.pdf" : "/two.zip", download.GetAttribute("href"));
                Assert.Equal(index == 0 ? "取甲原件" : "取乙", download.TextContent);
                Assert.Equal(2, roots[index].QuerySelectorAll("a").Length);
            }
            var name = roots[0].QuerySelector("a:not([download])")!;
            Assert.Equal("/article", name.GetAttribute("href"));
            Assert.Equal("_blank", name.GetAttribute("target"));
            Assert.Contains("noopener", name.GetAttribute("rel"), StringComparison.Ordinal);
            Assert.Contains("noreferrer", name.GetAttribute("rel"), StringComparison.Ordinal);
            Assert.NotNull(name.QuerySelector("em"));
            Assert.Null(document.QuerySelector("script,[onclick],a a"));
            var preview = roots[0].QuerySelector("object")!;
            Assert.Equal("/one.pdf", preview.GetAttribute("data"));
            Assert.Equal("application/pdf", preview.GetAttribute("type"));
            Assert.Contains("height:720px", preview.GetAttribute("style"), StringComparison.Ordinal);
            Assert.True(preview.HasAttribute("hidden"));
            Assert.Contains(name.TextContent, preview.GetAttribute("aria-label"), StringComparison.Ordinal);
            Assert.Null(roots[1].QuerySelector("object"));
        });
        foreach (var variant in new[] { "empty-label", "hidden", "empty-name", "minimum-preview", "unsafe-link" })
        {
            await Check("文件设置 " + variant, async () =>
            {
                var attrs = variant switch
                {
                    "empty-label" => """{"href":"/a.pdf","fileName":"甲","downloadButtonText":""}""",
                    "hidden" => """{"href":"/a.pdf","fileName":"甲","showDownloadButton":false,"displayPreview":false}""",
                    "empty-name" => """{"href":"/a.pdf","fileId":"unused","fileName":""}""",
                    "minimum-preview" => """{"href":"/a.pdf","displayPreview":true,"previewHeight":1.5}""",
                    _ => """{"href":"/a.pdf","fileName":"甲","textLinkHref":"javascript:alert(1)"}""",
                };
                using var document = new HtmlParser().ParseDocument((await RenderAsync("{\"type\":\"core/file\",\"attrs\":" + attrs + "}")).Html.Value);
                if (variant == "empty-label")
                {
                    Assert.Equal("", document.QuerySelector("a[download]")!.TextContent);
                }
                else if (variant == "hidden")
                {
                    Assert.Null(document.QuerySelector("a[download],object"));
                }
                else if (variant == "empty-name")
                {
                    Assert.Null(document.QuerySelector("a:not([download]),[aria-describedby]"));
                }
                else if (variant == "minimum-preview")
                {
                    Assert.Contains("height:1.5px", document.QuerySelector("object")!.GetAttribute("style"), StringComparison.Ordinal);
                }
                else
                {
                    Assert.Equal("/a.pdf", document.QuerySelector("a:not([download])")!.GetAttribute("href"));
                }
            });
        }
        await CheckRequest("文件真实作用域资源去重", async () =>
        {
            var files = new BlockTree { Blocks = [Make("file", """{"href":"/a.pdf","displayPreview":true}"""), Make("file", """{"href":"/b.pdf"}""")] };
            var rendered = await renderer.RenderDocumentAsync(files, cancellationToken: Ct);
            using var document = new HtmlParser().ParseDocument(rendered.Html.Value);
            // 原生 rich-text 来源没有默认文案；缺失值保留空文本，选文件时才填入本地化的下载标签。
            Assert.Equal(2, document.QuerySelectorAll("a[download]").Length);
            Assert.All(document.QuerySelectorAll("a[download]"), static link => Assert.Empty(link.TextContent));
            Assert.Contains("height:600px", document.QuerySelector("object")!.GetAttribute("style"), StringComparison.Ordinal);
            await renderer.RenderDocumentAsync(files, cancellationToken: Ct);
            var queue = scope.ServiceProvider.GetRequiredService<AssetQueue>();
            Assert.Single(queue.InlineScripts, script => script.Js.Contains("Symbol.for(\"netpress.file-preview\")", StringComparison.Ordinal));
            Assert.Single(queue.InlineStyles, css => css.Contains(".wp-block-file__embed", StringComparison.Ordinal));
        });
        await Check("多实例和嵌套语义", async () =>
        {
            var rendered = await renderer.RenderDocumentAsync(tree, cancellationToken: Ct);
            using var document = new HtmlParser().ParseDocument(rendered.Html.Value);
            var ids = document.QuerySelectorAll("[id]").Select(element => element.Id).ToArray();
            Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
            foreach (var root in document.QuerySelectorAll(".wp-block-tabs"))
            {
                var buttons = root.QuerySelectorAll(":scope > .wp-block-tab-list > button");
                var panels = root.QuerySelectorAll(":scope > .wp-block-tab-panels > section");
                Assert.Equal("1", root.GetAttribute("data-np-active-tab"));
                Assert.Equal(2, buttons.Length);
                Assert.Equal(2, panels.Length);
                for (var index = 0; index < buttons.Length; index++)
                {
                    Assert.Equal("tab", buttons[index].GetAttribute("role"));
                    Assert.Equal(panels[index].Id, buttons[index].GetAttribute("aria-controls"));
                    Assert.Equal(buttons[index].Id, panels[index].GetAttribute("aria-labelledby"));
                    Assert.Equal(index == 1 ? "true" : "false", buttons[index].GetAttribute("aria-selected"));
                    Assert.Equal(index == 1 ? "0" : "-1", buttons[index].GetAttribute("tabindex"));
                    Assert.Equal(index != 1, panels[index].HasAttribute("hidden"));
                    Assert.Equal("tabpanel", panels[index].GetAttribute("role"));
                    Assert.Equal("0", panels[index].GetAttribute("tabindex"));
                }
            }
            foreach (var item in document.QuerySelectorAll(".wp-block-accordion-item"))
            {
                var button = item.QuerySelector(":scope > .wp-block-accordion-heading > button")!;
                var panel = item.QuerySelector(":scope > .wp-block-accordion-panel")!;
                Assert.Equal(panel.Id, button.GetAttribute("aria-controls"));
                Assert.Equal(button.Id, panel.GetAttribute("aria-labelledby"));
                Assert.Equal("region", panel.GetAttribute("role"));
                Assert.Equal(item.ClassList.Contains("is-open") ? "true" : "false", button.GetAttribute("aria-expanded"));
                Assert.Equal(item.ClassList.Contains("is-open") ? null : "until-found", panel.GetAttribute("hidden"));
            }
            foreach (var root in document.QuerySelectorAll(".wp-block-accordion"))
            {
                Assert.Equal("group", root.GetAttribute("role"));
                var childHeading = root.QuerySelector(":scope > .wp-block-accordion-item > .wp-block-accordion-heading")!;
                Assert.Equal(root.GetAttribute("aria-label") == "问题" ? "h2" : "h4", childHeading.LocalName);
                Assert.Equal(root.GetAttribute("aria-label") == "问题", childHeading.ClassList.Contains("has-icon-left"));
                if (root.GetAttribute("aria-label") != "问题")
                {
                    Assert.Null(childHeading.QuerySelector(".wp-block-accordion-heading__toggle-icon"));
                }
            }
            var details = document.QuerySelectorAll("details");
            Assert.True(details[0].HasAttribute("open"));
            Assert.Equal("互斥组", details[0].GetAttribute("name"));
            Assert.Equal("摘要斜体", details[0].QuerySelector("summary")!.TextContent);
            Assert.False(details[1].HasAttribute("open"));
            Assert.Equal(scope.ServiceProvider.GetRequiredService<IStringLocalizer>()["Finite.Details"].Value, details[1].QuerySelector("summary")!.TextContent);
            Assert.NotNull(document.QuerySelector("summary em"));
            Assert.NotNull(document.QuerySelector("button strong"));
            Assert.NotNull(document.QuerySelector("button em"));
            Assert.Null(document.QuerySelector("script,[onclick],a[href^='javascript:']"));
            using var second = new HtmlParser().ParseDocument((await renderer.RenderDocumentAsync(tree, cancellationToken: Ct)).Html.Value);
            Assert.Empty(ids.Intersect(second.QuerySelectorAll("[id]").Select(element => element.Id), StringComparer.Ordinal));
            Assert.Equal(original, tree.ToJson());
        });
        await Check("标题和标签按钮外观", async () =>
        {
            var rendered = await renderer.RenderDocumentAsync(tree, cancellationToken: Ct);
            using var document = new HtmlParser().ParseDocument(rendered.Html.Value);
            var title = document.QuerySelector(".wp-block-accordion-heading__toggle-title[style]")!;
            var button = title.ParentElement!;
            Assert.Contains("letter-spacing:2px", title.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("text-decoration:underline", title.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("padding-top:13px", button.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("border-width:2px", button.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("box-shadow:", button.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("font-size:23px", button.ParentElement!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("padding", button.ParentElement.GetAttribute("style") ?? "", StringComparison.Ordinal);
            var list = document.QuerySelector(".wp-block-tab-list")!;
            Assert.Contains(rendered.Styles, css => css.Contains("display:flex", StringComparison.Ordinal) && css.Contains("flex-wrap:wrap", StringComparison.Ordinal) && css.Contains("gap:17px", StringComparison.Ordinal));
            Assert.Contains("font-size:21px", list.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("background-color", list.GetAttribute("style") ?? "", StringComparison.Ordinal);
            foreach (var tab in list.Children)
            {
                Assert.Contains("color:#123456", tab.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Contains("background-color:#abcdef", tab.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Contains("padding-top:11px", tab.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Contains("border-width:3px", tab.GetAttribute("style"), StringComparison.Ordinal);
            }
        });
        await CheckRequest("同一渲染作用域资源一次排队", async () =>
        {
            await renderer.RenderDocumentAsync(tree, cancellationToken: Ct);
            await renderer.RenderDocumentAsync(tree, cancellationToken: Ct);
            var queue = scope.ServiceProvider.GetRequiredService<AssetQueue>();
            Assert.Single(queue.InlineScripts, script => script.Js.Contains("Symbol.for(\"netpress.finite-blocks\")", StringComparison.Ordinal));
            Assert.Single(queue.InlineStyles, css => css.Contains(".wp-block-details,.wp-block-accordion{box-sizing:border-box}", StringComparison.Ordinal));
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static async Task<BlockRenderResult> RenderAsync(string blockJson)
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var services = new ServiceCollection()
            .AddSingleton<IMediaLibrary>(new FakeMediaLibrary())
            .AddSingleton<IEmbedResolver>(new EmbedResolver())
            .BuildServiceProvider();
        await using (services.ConfigureAwait(false))
        {
            var tree = BlockTree.Parse($"{{ \"v\": 1, \"blocks\": [ {blockJson} ] }}");
            return await new CoreBlockRenderer(registry, services).RenderBlockAsync(tree.Blocks[0], cancellationToken: Ct);
        }
    }

    /// <summary>只认 1 和 2 两个 ID 的媒体库。</summary>
    private sealed class FakeMediaLibrary : IMediaLibrary
    {
        private static readonly MediaItem A = Item(1, "a.webp", "甲图", 800, 600) with
        {
            Variants = new Dictionary<string, MediaVariant>(StringComparer.Ordinal) { ["thumbnail"] = new MediaVariant("a-150x150.webp", 150, 150, "image/webp") },
        };

        private static readonly MediaItem B = Item(2, "b.webp", "", null, null);

        public Task<MediaItem?> GetAsync(long id, CancellationToken cancellationToken = default) =>
            Task.FromResult<MediaItem?>(id switch { 1 => A, 2 => B, _ => null });

        public string UrlFor(MediaItem item, string? size = null) => size is not null && item.Variants.TryGetValue(size, out var variant) ? "/media/" + variant.Path : item.Url;

        public Task<MediaSaveResult> UploadAsync(MediaUpload upload, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<long, MediaItem>> ForIdsAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<long, MediaItem>>(new[] { A, B }.Where(item => ids.Contains(item.Id)).ToDictionary(item => item.Id));

        public Task<MediaPage> QueryAsync(MediaQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaItem> UpdateAsync(long id, string? title = null, string? alt = null, string? caption = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaItem?> RegenerateAsync(long id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<MediaMonth>> MonthsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaItem> AttachAsync(long id, long? contentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaItem> EditImageAsync(long id, ImageEdit edit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaItem> RestoreOriginalAsync(long id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private static MediaItem Item(long id, string name, string alt, int? width, int? height) => new()
        {
            Id = id,
            Uid = Guid.CreateVersion7(),
            Title = name,
            Alt = alt,
            FileName = name,
            Storage = "local",
            Path = "2026/10/" + name,
            MimeType = "image/webp",
            Sha256 = new string('0', 64),
            Url = "/media/" + name,
            Width = width,
            Height = height,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };
    }
}

/// <summary>嵌入解析：提供者的地址规则、参数校验、播放权限和元数据回退。</summary>
public sealed class EmbedResolverTests
{
    private static readonly EmbedResolver Resolver = new();

    [Theory]
    [InlineData("https://www.bilibili.com/video/BV1xx411c7mD", "bilibili", "https://player.bilibili.com/player.html?bvid=BV1xx411c7mD&autoplay=0", "https://www.bilibili.com/video/BV1xx411c7mD")]
    [InlineData("https://m.bilibili.com/video/BV1xx411c7mD?p=2", "bilibili", "https://player.bilibili.com/player.html?bvid=BV1xx411c7mD&autoplay=0", "https://www.bilibili.com/video/BV1xx411c7mD")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?list=PL1&v=dQw4w9WgXcQ&t=10", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ?si=example", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "https://www.youtube.com/shorts/dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/live/dQw4w9WgXcQ?si=example", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "https://www.youtube.com/live/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/playlist?si=example&list=PL_AbCdEf012-34#share", "youtube", "https://www.youtube-nocookie.com/embed/videoseries?list=PL_AbCdEf012-34", "https://www.youtube.com/playlist?list=PL_AbCdEf012-34")]
    public void 认识的地址生成iframe(string url, string provider, string player, string canonical)
    {
        var result = Resolver.Resolve(url);

        Assert.NotNull(result);
        Assert.Equal(provider, result.Provider);
        Assert.Equal(canonical, result.Url);
        Assert.False(string.IsNullOrEmpty(result.Title));
        var permissions = provider == "youtube"
            ? " allow=\"accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share\" referrerpolicy=\"strict-origin-when-cross-origin\""
            : "";
        Assert.Equal(
            $"<iframe src=\"{player.Replace("&", "&amp;", StringComparison.Ordinal)}\" width=\"500\" height=\"281\" loading=\"lazy\" allowfullscreen scrolling=\"no\" frameborder=\"0\" title=\"{result.Title}\"{permissions}></iframe>",
            result.Html.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com/video/BV1xx411c7mD")]
    [InlineData("https://www.bilibili.com/video/BV1xx")]
    [InlineData("https://www.bilibili.com/video/av12345")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?v=waytoolongid123")]
    [InlineData("https://www.youtube.com.evil.test/live/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com.evil.test/playlist?list=PL_AbCdEf012-34")]
    [InlineData("https://www.youtube.com/playlist?list=PL_AbCdEf012-34&LIST=PL_AbCdEf012-34")]
    [InlineData("https://www.youtube.com/playlist?list=PL_AbCdEf012%2F34")]
    [InlineData("https://www.tiktok.com.evil.test/@scout2015/video/6718335390845095173")]
    [InlineData("https://www.tiktok.com/@scout2015/video/6718335390845095173/extra")]
    [InlineData("https://www.tiktok.com/player/v1/6718335390845095173")]
    [InlineData("https://vm.tiktok.com/Zexample/")]
    [InlineData("https://vimeo.com/abc")]
    [InlineData("https://vimeo.com/123456789/abc123?h=def456")]
    [InlineData("https://player.vimeo.com/video/123456789?h=abc123&h=abc123")]
    [InlineData("https://player.vimeo.com/video/123456789?h=abc%2F123")]
    [InlineData("https://vimeo.com/123456789/abc-123")]
    [InlineData("https://www.dailymotion.com/video/x84sh87")]
    [InlineData("https://geo.dailymotion.com/player.html?video=x84sh87")]
    [InlineData("https://geo.dailymotion.com/player/x8lr5.html?mute=true")]
    [InlineData("https://geo.dailymotion.com/player/x8lr5.html?video=x84sh87&video=x84sh87")]
    [InlineData("https://geo.dailymotion.com/player/x8lr5.html?playlist=x5zhzj&playlist=x5zhzj")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ")]
    public void 不认识的地址与坏ID都不嵌入(string url)
    {
        Assert.Null(Resolver.Resolve(url));
    }

    [Theory]
    [InlineData("https://vimeo.com/123456789", "https://vimeo.com/123456789", "dnt=1")]
    [InlineData("https://player.vimeo.com/video/123456789", "https://vimeo.com/123456789", "dnt=1")]
    [InlineData("https://vimeo.com/123456789/abc123?share=copy#fragment", "https://vimeo.com/123456789/abc123", "h=abc123&dnt=1")]
    [InlineData("https://player.vimeo.com/video/123456789?h=abc123&dnt=0", "https://vimeo.com/123456789/abc123", "h=abc123&dnt=1")]
    public async Task Vimeo在来源和播放器中保留有效哈希并委派播放权限(string url, string canonical, string playerQuery)
    {
        var embed = Assert.IsType<EmbedResult>(Resolver.Resolve(url));
        Assert.Equal("vimeo", embed.Provider);
        Assert.Equal(canonical, embed.Url);
        Assert.False(string.IsNullOrEmpty(embed.Title));

        var player = "https://player.vimeo.com/video/123456789?" + playerQuery;
        using var document = new HtmlParser().ParseDocument(embed.Html.Value);
        var frame = Assert.Single(document.QuerySelectorAll("iframe"));
        Assert.Equal(player, frame.GetAttribute("src"));
        Assert.Equal("500", frame.GetAttribute("width"));
        Assert.Equal("281", frame.GetAttribute("height"));
        Assert.Equal("lazy", frame.GetAttribute("loading"));
        Assert.Equal(embed.Title, frame.GetAttribute("title"));
        Assert.True(frame.HasAttribute("allowfullscreen"));
        Assert.Equal(player + "&autoplay=1&muted=1&loop=1&background=1&controls=0", embed.BackgroundPlayerUrl);
        var permissions = frame.GetAttribute("allow")?.Split(';', StringSplitOptions.TrimEntries);
        Assert.NotNull(permissions);
        Assert.Contains("autoplay", permissions);
        Assert.Contains("clipboard-write", permissions);

        // 非公开视频的尺寸查询同样需要包含哈希的规范地址。
        var handler = new PlaybackHandler();
        using var reader = new EmbedPlaybackReader(new MemoryObjectCache(TimeProvider.System), new HttpClient(handler));
        Assert.Equal(new EmbedPlayback(canonical, 422, 750, "video"), await reader.ReadAsync(embed, TestContext.Current.CancellationToken));
        Assert.Equal($"https://vimeo.com/api/oembed.json?maxwidth=500&maxheight=750&url={Uri.EscapeDataString(canonical)}&dnt=1&format=json",
            Assert.Single(handler.Requests));
    }

    [Theory]
    [InlineData("https://www.ted.com/talks/sample_talk?language=es&ref=share", "es")]
    [InlineData("https://www.ted.com/talks/sample_talk?language=zh-cn", "zh-cn")]
    [InlineData("https://embed.ted.com/talks/lang/ZH-CN/sample_talk", "zh-cn")]
    [InlineData("https://www.ted.com/talks/sample_talk?language=en", null)]
    [InlineData("https://www.ted.com/talks/sample_talk?language=es%2Fother", null)]
    [InlineData("https://www.ted.com/talks/sample_talk?language=es&language=zh-cn", null)]
    public void TED保留有效字幕语言并在无效时回退默认(string url, string? language)
    {
        var embed = Assert.IsType<EmbedResult>(Resolver.Resolve(url));
        Assert.Equal("ted", embed.Provider);
        var canonical = "https://www.ted.com/talks/sample_talk";
        Assert.Equal(language is null ? canonical : $"{canonical}?language={language}", embed.Url);
        var playerPath = language is null ? "sample_talk" : $"lang/{language}/sample_talk";
        Assert.Contains($"src=\"https://embed.ted.com/talks/{playerPath}\"", embed.Html.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mixcloud节目与资料卡使用固定播放器并在内容失效时回退()
    {
        const string showUrl = "https://www.mixcloud.com/sohoradio/the-dispatch-show-60-with-sonia-bernardo-26052025/";
        const string profileUrl = "https://www.mixcloud.com/sohoradio/";
        var ct = TestContext.Current.CancellationToken;
        var cache = new MemoryObjectCache(TimeProvider.System);
        var handler = new PlaybackHandler
        {
            Body = """{"provider_name":"Mixcloud","type":"rich","width":600,"height":120}""",
        };
        using var reader = new EmbedPlaybackReader(cache, new HttpClient(handler));
        using var wordPressTv = new WordPressTvEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var services = new ServiceCollection().AddSingleton<IEmbedPlaybackReader>(reader).BuildServiceProvider();
        var resolver = new LocalEmbedResolver(Resolver, wordPressTv, services);

        var show = Assert.IsType<EmbedResult>(await resolver.ResolveAsync(showUrl.TrimEnd('/') + "?share=1#player", ct));
        Assert.Equal(new EmbedPlayback(showUrl, 600, 120, "rich"), await reader.ReadAsync(show, ct));
        handler.Body = """{"provider_name":"Mixcloud","type":"rich","width":200,"height":250}""";
        var profile = Assert.IsType<EmbedResult>(await resolver.ResolveAsync("http://mixcloud.com/sohoradio?share=1", ct));
        Assert.Equal(new EmbedPlayback(profileUrl, 200, 250, "rich"), await reader.ReadAsync(profile, ct));
        Assert.Equal("mixcloud", show.Provider);
        Assert.Equal("mixcloud", profile.Provider);
        Assert.Equal(showUrl, show.Url);
        Assert.Equal(profileUrl, profile.Url);
        Assert.Contains($"src=\"https://www.mixcloud.com/widget/iframe/?feed={Uri.EscapeDataString(showUrl)}&amp;hide_cover=1\" width=\"100%\" height=\"120\"",
            show.Html.Value, StringComparison.Ordinal);
        Assert.Contains($"src=\"https://www.mixcloud.com/widget/follow/?u={Uri.EscapeDataString(profileUrl)}\" width=\"200\" height=\"250\"",
            profile.Html.Value, StringComparison.Ordinal);

        Assert.Equal($"https://app.mixcloud.com/oembed/?maxwidth=600&maxheight=750&url={Uri.EscapeDataString(showUrl)}&dnt=1&format=json",
            handler.Requests[0]);

        var missing = Assert.IsType<EmbedResult>(Resolver.Resolve("https://www.mixcloud.com/sohoradio/netpress-w101-missing-show/"));
        handler.Body = """{"provider_name":"Mixcloud","type":"video","width":600,"height":120}""";
        Assert.Null(await reader.ReadAsync(missing, ct));
        handler.Status = HttpStatusCode.NotFound;
        var unavailable = await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(missing, ct).AsTask());
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        // 确认内容失效时，访客渲染得到空结果并使用来源链接。
        Assert.Null(await resolver.ResolveAsync(missing.Url, ct));
        handler.Status = HttpStatusCode.Gone;
        Assert.Null(await resolver.ResolveAsync(missing.Url, ct));
        handler.Status = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(missing, await resolver.ResolveAsync(missing.Url, ct));
    }

    [Fact]
    public async Task ReverbNation重建艺人与歌曲播放器并保留原始元数据尺寸()
    {
        const string artistUrl = "https://www.reverbnation.com/whohasmusicforus";
        const string songUrl = artistUrl + "/song/11532286";
        const string widget = "https://legacy.reverbnation.com/widget_code/html_widget/artist_1746437";
        var ct = TestContext.Current.CancellationToken;
        var cache = new MemoryObjectCache(TimeProvider.System);
        var handler = new PlaybackHandler();
        using var reverbNation = new ReverbNationEmbedResolver(cache, new HttpClient(handler));
        using var wordPressTv = new WordPressTvEmbedResolver(cache);
        using var visual = new VisualEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var reader = new EmbedPlaybackReader(cache, wordPressTv, reverbNation, visual);
        using var services = new ServiceCollection()
            .AddSingleton<IEmbedResolver>(provider => new LocalEmbedResolver(Resolver, wordPressTv, provider, reverbNation))
            .BuildServiceProvider();
        var resolver = services.GetRequiredService<IEmbedResolver>();
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry, services);

        foreach (var (source, canonical, key, value) in new[]
        {
            ("http://reverbnation.com/whohasmusicforus/?share=1", artistUrl, "included_songs", "1"),
            (songUrl, songUrl, "song_ids", "11532286"),
        })
        {
            handler.Body = $$"""
                {"provider-name":"ReverbNation","type":"rich","width":"600","height":"750",
                 "html":"<iframe src='{{widget}}?pwc[{{key}}]={{value}}&amp;widget_id=55' onload='remote()' width='999'></iframe><script>remote()</script>"}
                """;
            var embed = Assert.IsType<EmbedResult>(await resolver.ResolveAsync(source, ct));
            Assert.Equal("reverbnation", embed.Provider);
            Assert.Equal(canonical, embed.Url);
            Assert.Equal(new EmbedPlayback(canonical, 600, 750, "rich"), await reader.ReadAsync(embed, ct));

            var tree = BlockTree.Parse($$"""
                {"v":1,"blocks":[{"type":"core/embed","attrs":{"url":{{JsonSerializer.Serialize(source)}} } }]}
                """);
            var rendered = await renderer.RenderBlockAsync(tree.Blocks[0], cancellationToken: ct);
            using var document = new HtmlParser().ParseDocument(rendered.Html.Value);
            var frame = Assert.Single(document.QuerySelectorAll("figure.np-embed--fixed > iframe"));
            Assert.Equal($"{widget}?widget_id=55&pwc%5B{key}%5D={value}", frame.GetAttribute("src"));
            Assert.Equal("500", frame.GetAttribute("width"));
            Assert.Equal("750", frame.GetAttribute("height"));
            Assert.False(frame.HasAttribute("onload"));
            Assert.Empty(document.QuerySelectorAll("script"));
        }

        const string badWidgetUrl = artistUrl + "/song/1234";
        handler.Body = """
            {"provider-name":"ReverbNation","type":"rich","width":"600","height":"750",
             "html":"<iframe src='https://attacker.example/widget_code/html_widget/artist_1746437?widget_id=55&amp;pwc[song_ids]=1234'></iframe>"}
            """;
        Assert.Null(await resolver.ResolveAsync(badWidgetUrl, ct));
        Assert.Null(await resolver.ResolveAsync("https://reverbnation.com.attacker.example/whohasmusicforus", ct));
        Assert.Equal(new[] { artistUrl, songUrl, badWidgetUrl }.Select(static canonical =>
            "https://legacy.reverbnation.com/oembed?format=json&maxwidth=600&maxheight=750&url=" + Uri.EscapeDataString(canonical)), handler.Requests);
    }

    [Theory]
    [InlineData("video=x84sh87&startTime=010&mute=TRUE&loop=false&custom=extra#fragment", "video=x84sh87&startTime=10&mute=true&loop=false")]
    [InlineData("playlist=x5zhzj&startTime=-1&mute=invalid", "playlist=x5zhzj")]
    public void Dailymotion显式播放器保留有效内容与选项并委派播放权限(string sourceQuery, string playerQuery)
    {
        const string player = "https://geo.dailymotion.com/player/x8lr5.html?";
        var embed = Assert.IsType<EmbedResult>(Resolver.Resolve(player + sourceQuery));
        Assert.Equal("dailymotion", embed.Provider);
        Assert.Equal(player + playerQuery, embed.Url);
        using var document = new HtmlParser().ParseDocument(embed.Html.Value);
        var frame = Assert.Single(document.QuerySelectorAll("iframe"));
        Assert.Equal(embed.Url, frame.GetAttribute("src"));
        Assert.Equal("autoplay; fullscreen; picture-in-picture; web-share", frame.GetAttribute("allow"));
    }

    [Fact]
    public async Task 媒体嵌入使用可信播放器且只接收匹配的尺寸元数据()
    {
        const string vimeoUrl = "https://vimeo.com/1114019396";
        var ct = TestContext.Current.CancellationToken;
        var handler = new PlaybackHandler();
        using var reader = new EmbedPlaybackReader(new MemoryObjectCache(TimeProvider.System), new HttpClient(handler));
        var vimeo = Assert.IsType<EmbedResult>(Resolver.Resolve(vimeoUrl));
        var measured = await reader.ReadAsync(vimeo, ct);
        Assert.Equal(new EmbedPlayback(vimeoUrl, 422, 750, "video"), measured);
        Assert.Equal("9-16", measured!.Aspect);
        Assert.Equal(measured, await reader.ReadAsync(vimeo, ct));
        Assert.Single(handler.Requests);
        Assert.StartsWith("https://vimeo.com/api/oembed.json?maxwidth=500", handler.Requests[0], StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", vimeo.Html.Value, StringComparison.Ordinal);
        Assert.Null(await reader.ReadAsync(vimeo with { Url = "https://attacker.example/video" }, ct));
        Assert.Single(handler.Requests);
        var spotify = Assert.IsType<EmbedResult>(Resolver.Resolve("https://open.spotify.com/track/11dFghVXANMlKmJXsNCbNl?si=abc"));
        Assert.Contains("https://open.spotify.com/embed/track/11dFghVXANMlKmJXsNCbNl", spotify.Html.Value, StringComparison.Ordinal);
        using var spotifyDocument = new HtmlParser().ParseDocument(spotify.Html.Value);
        var spotifyFrame = Assert.Single(spotifyDocument.QuerySelectorAll("iframe"));
        var spotifyPermissions = spotifyFrame.GetAttribute("allow")?.Split(';', StringSplitOptions.TrimEntries);
        Assert.NotNull(spotifyPermissions);
        Assert.Contains("autoplay", spotifyPermissions);
        Assert.Contains("clipboard-write", spotifyPermissions);
        Assert.Contains("encrypted-media", spotifyPermissions);
        Assert.Null(await reader.ReadAsync(spotify, ct)); // 处理器返回 Vimeo 元数据，不能借给 Spotify。
        var missing = Assert.IsType<EmbedResult>(Resolver.Resolve("https://vimeo.com/999999999999"));
        handler.Status = HttpStatusCode.NotFound;
        var unavailable = await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(missing, ct).AsTask());
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        handler.Status = HttpStatusCode.ServiceUnavailable;
        Assert.Null(await reader.ReadAsync(missing, ct));
        handler.Status = HttpStatusCode.OK;
        handler.Body = """{"provider_name":"SoundCloud","type":"rich","width":600,"height":400,"html":"<iframe src='https://attacker.example'></iframe>"}""";
        var soundCloud = Assert.IsType<EmbedResult>(Resolver.Resolve("https://www.soundcloud.com/forss/flickermood?share=1"));
        Assert.Equal("https://soundcloud.com/forss/flickermood", soundCloud.Url);
        Assert.Contains("https://w.soundcloud.com/player/", soundCloud.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", soundCloud.Html.Value, StringComparison.Ordinal);
        Assert.Equal(new EmbedPlayback(soundCloud.Url, 600, 400, "rich"), await reader.ReadAsync(soundCloud, ct));
        Assert.StartsWith("https://soundcloud.com/oembed?maxwidth=600", handler.Requests[^1], StringComparison.Ordinal);
        handler.Body = """{"provider_name":"TED","type":"video","width":600,"height":338}""";
        var ted = Assert.IsType<EmbedResult>(Resolver.Resolve("https://embed.ted.com/talks/sir_ken_robinson_do_schools_kill_creativity"));
        Assert.Equal("https://www.ted.com/talks/sir_ken_robinson_do_schools_kill_creativity", ted.Url);
        Assert.Equal("16-9", (await reader.ReadAsync(ted, ct))?.Aspect);
        Assert.StartsWith("https://www.ted.com/services/v1/oembed.json?maxwidth=600", handler.Requests[^1], StringComparison.Ordinal);

        const string tiktokUrl = "https://www.tiktok.com/@scout2015/video/6718335390845095173";
        var tiktok = Assert.IsType<EmbedResult>(Resolver.Resolve("http://tiktok.com/@scout2015/video/6718335390845095173/?share=1"));
        Assert.Equal(tiktokUrl, tiktok.Url);
        var requestCount = handler.Requests.Count;
        Assert.Equal(new EmbedPlayback(tiktokUrl, 325, 578, "video"), await reader.ReadAsync(tiktok, ct));
        Assert.Equal(requestCount, handler.Requests.Count);

        const string shortsUrl = "https://www.youtube.com/shorts/dQw4w9WgXcQ";
        var shorts = Assert.IsType<EmbedResult>(Resolver.Resolve(shortsUrl));
        handler.Body = """{"provider_name":"YouTube","type":"video","width":422,"height":750,"html":"<iframe src='https://attacker.example'></iframe>"}""";
        Assert.Equal(new EmbedPlayback(shortsUrl, 422, 750, "video"), await reader.ReadAsync(shorts, ct));

        const string liveUrl = "https://www.youtube.com/live/dQw4w9WgXcQ";
        var live = Assert.IsType<EmbedResult>(Resolver.Resolve(liveUrl));
        foreach (var (player, width) in new[]
        {
            ("https://www.youtube.com.evil.test/embed/dQw4w9WgXcQ", "560"),
            ("http://www.youtube.com/embed/dQw4w9WgXcQ", "560"),
            ("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "560"),
            ("https://www.youtube.com/embed/dQw4w9WgXcQ", "560px"),
        })
        {
            handler.Body = $$"""{"provider_name":"YouTube","type":"video","html":"<iframe src='{{player}}' width='{{width}}' height='315'></iframe>"}""";
            Assert.Null(await reader.ReadAsync(live, ct));
        }
        handler.Body = """{"provider_name":"YouTube","type":"video","html":"<iframe src='https://www.youtube.com/embed/dQw4w9WgXcQ?remote=1' width='560' height='315' onload='remote()'></iframe><script>remote()</script>"}""";
        Assert.Equal(new EmbedPlayback(liveUrl, 560, 315, "video"), await reader.ReadAsync(live, ct));
        Assert.Equal($"https://www.youtube.com/oembed?maxwidth=500&maxheight=750&url={Uri.EscapeDataString(liveUrl)}&dnt=1&format=json", handler.Requests[^1]);
        Assert.Null(Resolver.Resolve("https://soundcloud.com.evil.test/forss/flickermood"));
        Assert.Null(Resolver.Resolve("https://www.ted.com/speakers/sir_ken_robinson"));
    }

    [Fact]
    public async Task 远端媒体播放器只使用白名单地址参数与尺寸并在无法嵌入时回退()
    {
        var ct = TestContext.Current.CancellationToken;
        var cache = new MemoryObjectCache(TimeProvider.System);

        // VideoPress 只接受正数起点和启用的播放开关，其他参数不进入播放器。
        var videoPress = Assert.IsType<EmbedResult>(Resolver.Resolve(
            "https://videopress.com/v/Ab12Cd34?at=17&autoplay=true&loop=1&hd=1&cover=0&custom=extra#fragment"));
        Assert.Equal("https://videopress.com/v/Ab12Cd34?at=17&autoplay=1&loop=1", videoPress.Url);
        Assert.Contains("src=\"https://video.wordpress.com/embed/Ab12Cd34?at=17&amp;autoPlay=1&amp;loop=1&amp;hd=0&amp;cover=1\"",
            videoPress.Html.Value, StringComparison.Ordinal);
        var disabled = Assert.IsType<EmbedResult>(Resolver.Resolve(
            "https://video.wordpress.com/embed/Ab12Cd34?at=-1&autoplay=false&loop=0"));
        Assert.Contains("src=\"https://video.wordpress.com/embed/Ab12Cd34?hd=0&amp;cover=1\"", disabled.Html.Value, StringComparison.Ordinal);

        var plain = Assert.IsType<EmbedResult>(Resolver.Resolve("https://videopress.com/v/Ab12Cd34"));
        Assert.Equal(disabled.Html.Value, plain.Html.Value);
        var loop = Assert.IsType<EmbedResult>(Resolver.Resolve("https://videopress.com/v/Ab12Cd34?loop=1"));
        Assert.Equal("https://videopress.com/v/Ab12Cd34?loop=1", loop.Url);

        // Pocket Casts 用固定播放器，oEmbed 只补数值尺寸和类型。
        const string pocketUrl = "https://pca.st/a1b2c3";
        var pocketHandler = new PlaybackHandler
        {
            Body = """{"provider_name":"Pocket Casts","type":"rich","width":600,"height":450,"html":"<iframe src='https://attacker.example'></iframe>"}""",
        };
        using var reader = new EmbedPlaybackReader(cache, new HttpClient(pocketHandler));
        var pocket = Assert.IsType<EmbedResult>(Resolver.Resolve("https://pca.st/embed/a1b2c3?ref=example"));
        Assert.Equal(pocketUrl, pocket.Url);
        Assert.Contains("src=\"https://pca.st/embed/a1b2c3\" width=\"100%\" height=\"450\"", pocket.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", pocket.Html.Value, StringComparison.Ordinal);
        var pocketSize = new EmbedPlayback(pocketUrl, 600, 450, "rich");
        Assert.Equal(pocketSize, await reader.ReadAsync(pocket, ct));
        Assert.Equal(pocketSize, await reader.ReadAsync(pocket, ct));
        Assert.Equal("https://pca.st/oembed.json?maxwidth=600&maxheight=750&url=https%3A%2F%2Fpca.st%2Fa1b2c3&dnt=1&format=json",
            Assert.Single(pocketHandler.Requests));

        // WordPress.tv 从固定端点取回视频编号和尺寸，前台用可信模板重新生成 iframe。
        const string talkUrl = "https://wordpress.tv/2025/06/20/sample-talk/";
        var wordPressHandler = new PlaybackHandler
        {
            Body = """
                {"provider_name":"WordPress.tv","type":"video","width":600,"height":338,
                 "html":"<iframe src='https://video.wordpress.com/embed/Zx98Yw76?untrusted=1' onload='remote()'></iframe><script>remote()</script><iframe src='https://attacker.example/embed/Zx98Yw76'></iframe>"}
                """,
        };
        using var wordPressTv = new WordPressTvEmbedResolver(cache, new HttpClient(wordPressHandler));
        using var services = new ServiceCollection()
            .AddSingleton(wordPressTv)
            .AddSingleton<IEmbedResolver>(provider => new LocalEmbedResolver(Resolver, wordPressTv, provider))
            .BuildServiceProvider();
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry, services);

        var renderedTalk = await RenderEmbedAsync("http://wordpress.tv/2025/06/20/sample-talk?share=1");
        Assert.Contains("src=\"https://video.wordpress.com/embed/Zx98Yw76?hd=1&amp;cover=1\" width=\"500\" height=\"282\"",
            renderedTalk, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", renderedTalk, StringComparison.Ordinal);
        Assert.DoesNotContain("onload=", renderedTalk, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", renderedTalk, StringComparison.Ordinal);
        Assert.Contains("--np-embed-width:500px;--np-embed-height:282px", renderedTalk, StringComparison.Ordinal);
        Assert.Equal(renderedTalk, await RenderEmbedAsync(talkUrl));
        Assert.Equal("https://wordpress.tv/oembed/?format=json&maxwidth=600&maxheight=750&url=https%3A%2F%2Fwordpress.tv%2F2025%2F06%2F20%2Fsample-talk%2F",
            Assert.Single(wordPressHandler.Requests));
        Assert.Equal("NetPress", wordPressHandler.LastUserAgent);

        const string otherHostUrl = "https://wordpress.tv/2025/06/20/other-player/";
        wordPressHandler.Body = """{"type":"video","width":600,"height":338,"html":"<iframe src='https://attacker.example/embed/Zx98Yw76'></iframe>"}""";
        Assert.Equal($"<p><a href=\"{otherHostUrl}\" rel=\"noopener noreferrer\" target=\"_blank\">{otherHostUrl}</a></p>\n", await RenderEmbedAsync(otherHostUrl));
        const string missingUrl = "https://wordpress.tv/2025/06/20/missing/";
        wordPressHandler.Status = HttpStatusCode.NotFound;
        Assert.Equal($"<p><a href=\"{missingUrl}\" rel=\"noopener noreferrer\" target=\"_blank\">{missingUrl}</a></p>\n", await RenderEmbedAsync(missingUrl));
        Assert.Equal("<p>data:text/html,example</p>\n", await RenderEmbedAsync("data:text/html,example"));
        Assert.Null(await wordPressTv.ResolveAsync("not-a-url", ct));
        Assert.Equal(3, wordPressHandler.Requests.Count);

        async Task<string> RenderEmbedAsync(string url)
        {
            var tree = BlockTree.Parse($$"""
                {"v":1,"blocks":[{"type":"core/embed","attrs":{"url":{{JsonSerializer.Serialize(url)}} } }]}
                """);
            return (await renderer.RenderBlockAsync(tree.Blocks[0], cancellationToken: ct)).Html.Value;
        }
    }

    [Fact]
    public async Task 视觉嵌入使用固定端点重建演示图片与相册()
    {
        const string deckUrl = "https://speakerdeck.com/jnunemaker/atom?slide=3";
        const string deckPlayer = "https://speakerdeck.com/player/31f86a9069ae0132dede22511952b5a3";
        const string flickrPhoto = "https://www.flickr.com/photos/nasacommons/9458245263/";
        const string flickrShort = "https://flic.kr/p/fpMYNc";
        const string flickrAsset = "https://live.staticflickr.com/3751/9458245263_f7956bf55a.jpg";
        const string flickrAlbum = "https://www.flickr.com/photos/nasacommons/albums/72157634969316957/";
        const string cloudupGif = "https://cloudup.com/cI2ukH00HZ8";
        const string deckEndpoint = "https://speakerdeck.com/oembed.json";
        const string flickrEndpoint = "https://www.flickr.com/services/oembed/";
        const string cloudupEndpoint = "https://cloudup.com/oembed";
        var ct = TestContext.Current.CancellationToken;
        var cache = new MemoryObjectCache(TimeProvider.System);
        using var handler = new PlaybackHandler();
        using var visual = new VisualEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var wordPressTv = new WordPressTvEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var reverbNation = new ReverbNationEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var reader = new EmbedPlaybackReader(cache, wordPressTv, reverbNation, visual);
        using var services = new ServiceCollection()
            .AddSingleton(visual)
            .AddSingleton<IEmbedResolver>(provider => new LocalEmbedResolver(Resolver, wordPressTv, provider, reverbNation, visual))
            .BuildServiceProvider();
        var resolver = services.GetRequiredService<IEmbedResolver>();
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry, services);

        const string deckSource = "http://www.speakerdeck.com/jnunemaker/atom?slide=03&share=1";
        var deckResponse = $$"""
            {"provider_name":"Speaker Deck","type":"rich","width":600,"height":337,"title":"Atom",
             "html":"<iframe src='{{deckPlayer}}' srcdoc='<script>remote()</script>' onload='remote()'></iframe><script>remote()</script>"}
            """;
        handler.Body = deckResponse;
        var deck = Assert.IsType<EmbedResult>(await resolver.ResolveAsync(deckSource, ct));
        Assert.Equal("speaker-deck", deck.Provider);
        Assert.Equal(deckUrl, deck.Url);
        Assert.Equal(new EmbedPlayback(deckUrl, 600, 337, "rich"), await reader.ReadAsync(deck, ct));
        using (var document = new HtmlParser().ParseDocument(await RenderEmbedAsync(deckSource)))
        {
            var frame = Assert.Single(document.QuerySelectorAll("figure.np-embed--speaker-deck > iframe"));
            Assert.Equal(deckPlayer, frame.GetAttribute("src"));
            Assert.Equal("500", frame.GetAttribute("width"));
            Assert.Equal("281", frame.GetAttribute("height"));
            Assert.False(frame.HasAttribute("srcdoc"));
            Assert.False(frame.HasAttribute("onload"));
            Assert.Empty(document.QuerySelectorAll("script"));
        }

        foreach (var (source, canonical, name, asset, title, width, height) in new[]
        {
            (flickrPhoto + "in/photostream?share=1", flickrPhoto, "Flickr", flickrAsset, "Launch & <Landing>", 500, 341),
            (flickrShort, flickrShort, "Flickr", flickrAsset, "Launch STS-29", 500, 341),
            (cloudupGif + "?share=1", cloudupGif, "Cloudup", "https://i.cloudup.com/iikcNfbwc06.gif", "310kQMpNGb3va", 250, 198),
        })
        {
            handler.Body = JsonSerializer.Serialize(new { provider_name = name, type = "photo", url = asset + "?ref=sample", title, width, height });
            using var document = new HtmlParser().ParseDocument(await RenderEmbedAsync(source));
            var image = Assert.Single(document.QuerySelectorAll("figure.np-embed--photo > a > img"));
            Assert.Equal(canonical, image.ParentElement?.GetAttribute("href"));
            Assert.Equal(asset, image.GetAttribute("src"));
            Assert.Equal(title, image.GetAttribute("alt"));
            Assert.Equal(width.ToString(CultureInfo.InvariantCulture), image.GetAttribute("width"));
            Assert.Equal(height.ToString(CultureInfo.InvariantCulture), image.GetAttribute("height"));
        }

        handler.Body = """
            {"provider_name":"Flickr","type":"rich","width":800,"height":600,"title":"NASA",
             "html":"<iframe src='https://attacker.example/player'></iframe><script src='https://embedr.flickr.com/assets/client-code.js'></script>"}
            """;
        using (var document = new HtmlParser().ParseDocument(await RenderEmbedAsync(flickrAlbum)))
        {
            var frame = Assert.Single(document.QuerySelectorAll("figure.np-embed--flickr-album > iframe"));
            Assert.Equal("https://www.flickr.com/photos/nasacommons/sets/72157634969316957/player", frame.GetAttribute("src"));
            Assert.Equal("800", frame.GetAttribute("width"));
            Assert.Equal("600", frame.GetAttribute("height"));
            Assert.Empty(document.QuerySelectorAll("script"));
        }

        const string badDeck = "https://speakerdeck.com/jnunemaker/bad-player";
        const string badPhoto = "https://cloudup.com/cI2ukH00HZ9";
        const string missingType = "https://cloudup.com/cI2ukH00HZ0";
        const string missingPhoto = "https://cloudup.com/cJCjWBYGhWb";
        foreach (var (source, status, body) in new[]
        {
            (badDeck, HttpStatusCode.OK, deckResponse.Replace(deckPlayer, "https://speakerdeck.com/player/" + new string('g', 32), StringComparison.Ordinal)),
            (badPhoto, HttpStatusCode.OK, """{"provider_name":"Cloudup","type":"photo","width":250,"height":198,"url":"https://i.cloudup.com.attacker.example/iikcNfbwc06.gif"}"""),
            (missingType, HttpStatusCode.OK, """{"provider_name":"Cloudup","width":250,"height":198,"url":"https://i.cloudup.com/iikcNfbwc06.gif"}"""),
            (missingPhoto, HttpStatusCode.NotFound, """{"provider_name":"Cloudup","type":"photo","width":250,"height":198,"url":"https://i.cloudup.com/iikcNfbwc06.gif"}"""),
        })
        {
            handler.Status = status;
            handler.Body = body;
            Assert.Equal($"<p><a href=\"{source}\" rel=\"noopener noreferrer\" target=\"_blank\">{source}</a></p>\n", await RenderEmbedAsync(source));
        }
        Assert.Null(await resolver.ResolveAsync("https://cloudup.com.attacker.example/cI2ukH00HZ8", ct));
        Assert.Null(await resolver.ResolveAsync("https://guest@cloudup.com/cI2ukH00HZ8", ct));
        Assert.Null(await resolver.ResolveAsync("not-a-url", ct));

        Assert.Equal(new[]
        {
            Request(deckEndpoint, deckUrl),
            Request(flickrEndpoint, flickrPhoto),
            Request(flickrEndpoint, flickrShort),
            Request(cloudupEndpoint, cloudupGif),
            Request(flickrEndpoint, flickrAlbum),
            Request(deckEndpoint, badDeck),
            Request(cloudupEndpoint, badPhoto),
            Request(cloudupEndpoint, missingType),
            Request(cloudupEndpoint, missingPhoto),
        }, handler.Requests);

        static string Request(string endpoint, string url) =>
            endpoint + "?format=json&maxwidth=600&maxheight=750&url=" + Uri.EscapeDataString(url);

        async Task<string> RenderEmbedAsync(string url)
        {
            var tree = BlockTree.Parse($$"""
                {"v":1,"blocks":[{"type":"core/embed","attrs":{"url":{{JsonSerializer.Serialize(url)}} } }]}
                """);
            return (await renderer.RenderBlockAsync(tree.Blocks[0], cancellationToken: ct)).Html.Value;
        }
    }

    [Fact]
    public async Task 公开出版物核对查看器身份并按访客与编辑器尺寸读取()
    {
        const string scribd = "https://www.scribd.com/document/202897220/The-Constitution-of-the-United-States-With-Amendments";
        const string scribdViewer = "https://www.scribd.com/embeds/202897220/content";
        const string scribdTitle = "The Constitution of the United States With Amendments";
        const string scribdEndpoint = "https://www.scribd.com/services/oembed";
        const string issuu = "https://issuu.com/york-university/docs/yorku_unsdg_report_2023";
        const string issuuViewer = "https://e.issuu.com/embed.html?u=york-university&d=yorku_unsdg_report_2023";
        const string issuuEndpoint = "https://issuu.com/oembed_wp";
        var ct = TestContext.Current.CancellationToken;
        var cache = new MemoryObjectCache(TimeProvider.System);
        using var handler = new PlaybackHandler();
        using var publication = new PublicationEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var wordPressTv = new WordPressTvEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var reverbNation = new ReverbNationEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var visual = new VisualEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var reader = new EmbedPlaybackReader(cache, wordPressTv, reverbNation, visual, publication);
        using var services = new ServiceCollection()
            .AddSingleton<IEmbedResolver>(provider => new LocalEmbedResolver(Resolver, wordPressTv, provider, publication: publication))
            .BuildServiceProvider();
        var resolver = services.GetRequiredService<IEmbedResolver>();
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry, services);

        // Scribd 的 oEmbed 响应只在 iframe 属性中提供宽高。
        var scribdMarkup = $"<iframe class='scribd_iframe_embed' src='{scribdViewer}' data-aspect-ratio='0.7729220222793488' "
            + "scrolling='no' id='202897220' width='500' height='750' frameborder='0' onload='remote()'></iframe>"
            + "<script src='https://www.scribd.com/javascripts/embed_code/inject.js'></script>";
        handler.Body = JsonSerializer.Serialize(new { provider_name = "Scribd", type = "rich", title = scribdTitle, html = scribdMarkup });
        using (var document = new HtmlParser().ParseDocument(await RenderEmbedAsync(scribd)))
        {
            var frame = Assert.Single(document.QuerySelectorAll("figure.np-embed--scribd.np-embed--fixed > iframe"));
            Assert.Equal(scribdViewer, frame.GetAttribute("src"));
            Assert.Equal(scribdTitle, frame.GetAttribute("title"));
            Assert.Equal("500", frame.GetAttribute("width"));
            Assert.Equal("750", frame.GetAttribute("height"));
            Assert.Equal("no", frame.GetAttribute("scrolling"));
            Assert.Equal("0", frame.GetAttribute("frameborder"));
            Assert.True(frame.HasAttribute("sandbox"));
            Assert.False(frame.HasAttribute("onload"));
            Assert.Empty(document.QuerySelectorAll("script"));
        }
        var embed = Assert.IsType<EmbedResult>(await resolver.ResolveAsync(scribd, ct));
        handler.Body = JsonSerializer.Serialize(new
        {
            provider_name = "Scribd",
            type = "rich",
            title = scribdTitle,
            html = scribdMarkup.Replace("width='500'", "width='600'", StringComparison.Ordinal),
        });
        Assert.Equal(new EmbedPlayback(scribd, 600, 750, "rich"), await reader.ReadAsync(embed, ct));
        Assert.Equal(new[] { Request(scribdEndpoint, scribd, 500), Request(scribdEndpoint, scribd, 600) }, handler.Requests);
        handler.Requests.Clear();

        foreach (var (name, viewer) in new[]
        {
            ("Canva", issuuViewer),
            ("Issuu", issuuViewer.Replace("e.issuu.com", "e.issuu.com.attacker.example", StringComparison.Ordinal)),
            ("Issuu", issuuViewer.Replace("york-university", "aaa_mwg", StringComparison.Ordinal)),
            ("Issuu", issuuViewer.Replace("yorku_unsdg_report_2023", "marchapril2024_via", StringComparison.Ordinal)),
        })
        {
            // 每次用独立缓存验证，确保回退来自当前响应的校验。
            using var rejected = new PublicationEmbedResolver(new MemoryObjectCache(TimeProvider.System), new HttpClient(handler, disposeHandler: false));
            handler.Body = JsonSerializer.Serialize(new
            {
                provider_name = name,
                type = "rich",
                width = 500,
                height = 383,
                html = $"<iframe src='{viewer}' style='border:none; width: 500px; height: 383px;' allowfullscreen='true'></iframe>",
            });
            Assert.Null(await rejected.ResolveAsync(issuu, ct));
        }
        Assert.Equal(Enumerable.Repeat(Request(issuuEndpoint, issuu, 500), 4), handler.Requests);

        static string Request(string endpoint, string url, int width) =>
            FormattableString.Invariant($"{endpoint}?format=json&maxwidth={width}&maxheight=750&dnt=1&url={Uri.EscapeDataString(url)}");

        async Task<string> RenderEmbedAsync(string url)
        {
            var block = new Block { Type = "core/embed", Attrs = JsonSerializer.SerializeToElement(new { url }) };
            return (await renderer.RenderBlockAsync(block, cancellationToken: ct)).Html.Value;
        }
    }

    [Fact]
    public async Task 公开社交帖子经固定端点构建隔离卡片并在验证失败时保留来源链接()
    {
        const string redditPath = "/r/reddit/comments/135shj5/making_it_easier_to_share_your_favorite_reddit/";
        const string reddit = "https://www.reddit.com" + redditPath;
        const string redditComment = reddit + "jim2phw/";
        const string did = "did:plc:z72i7hdynmk6r22z27h6tvur";
        const string record = "3mzyk34ho4c27";
        const string bluesky = "https://bsky.app/profile/bsky.app/post/" + record;
        const string blueskyMarkup = $"<blockquote data-bluesky-uri='at://{did}/app.bsky.feed.post/{record}'></blockquote>";
        const string tumblr = "https://changes.tumblr.com/post/831928147406635008/october-2026";
        const string tumblrFrame = "https://embed.tumblr.com/embed/post/t:WX5xItRbCiJH_GJDsIdhAQ/831928147406635008/v2";
        const string tumblrDid = "4971964bb7969591ac201249db7fca26c4d6ca2a";
        const string tumblrMarkup = $"<div class='tumblr-post' data-href='{tumblrFrame}' data-did='{tumblrDid}'></div>";
        const string tweet = "https://twitter.com/Interior/status/463440424141459456";
        const string redditEndpoint = "https://www.reddit.com/oembed";
        const string blueskyEndpoint = "https://embed.bsky.app/oembed";
        const string tumblrEndpoint = "https://www.tumblr.com/oembed/1.0";
        const string twitterEndpoint = "https://publish.x.com/oembed";
        const string redditQuery = "?embed=true&ref_source=embed&ref=share";
        const string untrusted = "<iframe src='https://attacker.example/frame'></iframe><script src='https://attacker.example/widget.js'></script>";
        const string title = "帖子 <标题> & 说明";
        var ct = TestContext.Current.CancellationToken;
        var cache = new MemoryObjectCache(TimeProvider.System);
        using var handler = new PlaybackHandler();
        using var social = new SocialEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var wordPressTv = new WordPressTvEmbedResolver(cache, new HttpClient(handler, disposeHandler: false));
        using var services = new ServiceCollection()
            .AddSingleton<IEmbedResolver>(provider => new LocalEmbedResolver(Resolver, wordPressTv, provider, social: social))
            .BuildServiceProvider();
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry, services);
        var requests = new List<string>();

        foreach (var (source, canonical, provider, name, endpoint, frameUrl, metadata) in new[]
        {
            ("http://reddit.com" + redditPath + "?ref=share", reddit, "reddit", "reddit", redditEndpoint, "https://embed.reddit.com" + redditPath + redditQuery, "<blockquote class='reddit-embed-bq'>讨论</blockquote>"),
            (redditComment, redditComment, "reddit", "reddit", redditEndpoint, "https://embed.reddit.com" + redditPath + "jim2phw/" + redditQuery, "<blockquote class='reddit-embed-bq'>评论</blockquote>"),
            (bluesky, bluesky, "bluesky", "Bluesky Social", blueskyEndpoint, $"https://embed.bsky.app/embed/{did}/app.bsky.feed.post/{record}?id=netpress", blueskyMarkup),
            (tumblr, tumblr, "tumblr", "Tumblr", tumblrEndpoint, tumblrFrame + "?width=542&language=en_US&did=" + tumblrDid, tumblrMarkup),
            ("https://x.com/Interior/status/463440424141459456?s=20", tweet, "twitter", "X", twitterEndpoint,
                "https://platform.twitter.com/embed/Tweet.html?dnt=true&embedId=netpress-463440424141459456&id=463440424141459456&lang=en&theme=light&width=500px", "<blockquote class='twitter-tweet'>帖子</blockquote>"),
        })
        {
            handler.Body = Response(name, "rich", metadata);
            using var document = new HtmlParser().ParseDocument(await RenderEmbedAsync(source));
            var frame = Assert.Single(document.QuerySelectorAll("iframe"));
            Assert.Equal(provider, frame.GetAttribute("data-np-social-embed"));
            Assert.Equal(frameUrl, frame.GetAttribute("src"));
            Assert.Equal(title, frame.GetAttribute("title"));
            Assert.True(frame.HasAttribute("sandbox"));
            Assert.Contains("np-embed--social", frame.ParentElement!.ClassList);
            var link = Assert.Single(document.QuerySelectorAll("a.np-social-embed-source"));
            Assert.Equal(canonical, link.GetAttribute("href"));
            Assert.Equal(title, link.TextContent);
            Assert.Empty(document.QuerySelectorAll("script, blockquote, .tumblr-post"));
            Assert.DoesNotContain("attacker.example", document.Body!.InnerHtml, StringComparison.Ordinal);
            requests.Add(Request(endpoint, canonical));
        }

        foreach (var (source, endpoint, status, body) in new[]
        {
            (reddit + "missing/", redditEndpoint, HttpStatusCode.NotFound, Response("reddit", "rich", "")),
            (reddit + "wrongname/", redditEndpoint, HttpStatusCode.OK, Response("Tumblr", "rich", "")),
            (reddit + "wrongtype/", redditEndpoint, HttpStatusCode.OK, Response("reddit", "video", "")),
            (bluesky + "x", blueskyEndpoint, HttpStatusCode.OK, Response("Bluesky Social", "rich", blueskyMarkup)),
            ($"https://bsky.app/profile/did:plc:aaaaaaaaaaaaaaaaaaaaaaaa/post/{record}", blueskyEndpoint, HttpStatusCode.OK, Response("Bluesky Social", "rich", blueskyMarkup)),
            (tumblr + "-bad-host", tumblrEndpoint, HttpStatusCode.OK, Response("Tumblr", "rich", tumblrMarkup.Replace("embed.tumblr.com", "embed.tumblr.com.attacker.example", StringComparison.Ordinal))),
            (tumblr + "-bad-id", tumblrEndpoint, HttpStatusCode.OK, Response("Tumblr", "rich", tumblrMarkup.Replace("831928147406635008", "831928147406635009", StringComparison.Ordinal))),
            (tumblr + "-bad-did", tumblrEndpoint, HttpStatusCode.OK, Response("Tumblr", "rich", tumblrMarkup.Replace(tumblrDid, "bad-did", StringComparison.Ordinal))),
            (tweet + "1", twitterEndpoint, HttpStatusCode.Redirect, Response("X", "rich", "")),
        })
        {
            handler.Status = status;
            handler.Body = body;
            await AssertLinkFallbackAsync(source);
            requests.Add(Request(endpoint, source));
        }

        await AssertLinkFallbackAsync("https://www.reddit.com.attacker.example" + redditPath);
        await AssertLinkFallbackAsync("https://bsky.app/profile/bsky.app");
        await AssertLinkFallbackAsync("https://www.tumblr.com/changes");
        await AssertLinkFallbackAsync("https://x.com/Interior/status/invalid");
        Assert.Equal(requests, handler.Requests);

        static string Request(string endpoint, string url) =>
            endpoint + "?format=json&maxwidth=600&dnt=true&url=" + Uri.EscapeDataString(url);

        static string Response(string name, string type, string metadata) =>
            JsonSerializer.Serialize(new { provider_name = name, type, title, html = metadata + untrusted });

        async Task<string> RenderEmbedAsync(string url)
        {
            var block = new Block { Type = "core/embed", Attrs = JsonSerializer.SerializeToElement(new { url }) };
            return (await renderer.RenderBlockAsync(block, cancellationToken: ct)).Html.Value;
        }

        async Task AssertLinkFallbackAsync(string url) =>
            Assert.Equal($"<p><a href=\"{url}\" rel=\"noopener noreferrer\" target=\"_blank\">{url}</a></p>\n", await RenderEmbedAsync(url));
    }

    [Fact]
    public async Task 站点共享视频元数据供嵌入与播放复用()
    {
        var ct = TestContext.Current.CancellationToken;
        const string address = "https://wordpress.tv/2025/06/20/sample-talk/";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ObjectCache:Provider"] = "test.video",
        }).Build();
        using var handler = new PlaybackHandler
        {
            Body = """{"type":"video","width":600,"height":338,"html":"<iframe src='https://video.wordpress.com/embed/Zx98Yw76'></iframe>"}""",
        };
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([], null, null, null, true, ct, hostServices: host =>
        {
            host.AddSingleton<IConfiguration>(configuration);
            host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
            {
                shell.AddKeyedSingleton<IDistributedCache>("test.video", new VideoCache());
                shell.Replace(ServiceDescriptor.Singleton(sp => new WordPressTvEmbedResolver(sp.GetRequiredService<IObjectCache>(),
                    new HttpClient(handler, disposeHandler: false), scopes: sp.GetRequiredService<IServiceScopeFactory>())));
            }));
        });
        var resolver = site.Services.GetRequiredService<WordPressTvEmbedResolver>();
        var cache = site.Services.GetRequiredService<IGroupedObjectCache>();
        Assert.True(cache.SharedEnabled);
        var embed = Assert.IsType<EmbedResult>(await resolver.ResolveAsync(address + "?share=1", ct));
        Assert.Contains("Zx98Yw76", embed.Html.Value, StringComparison.Ordinal);
        var group = WordPressTvEmbedResolver.VideoGroup;
        var stored = await ReadStoredAsync(address);
        Assert.Equal(new CacheLookup<WordPressTvEmbedResolver.Video>(true, new("Zx98Yw76", 600, 338)), stored);
        Assert.Equal(new EmbedPlayback(address, 600, 338, "video"), await resolver.PlaybackAsync(address, ct));
        Assert.Single(handler.Requests);

        const string missing = "https://wordpress.tv/2025/06/20/missing/";
        handler.Status = HttpStatusCode.Gone;
        Assert.Null(await resolver.PlaybackAsync(missing, ct));
        Assert.Equal(new CacheLookup<WordPressTvEmbedResolver.Video>(true, default), await ReadStoredAsync(missing));
        Assert.Null(await resolver.ResolveAsync(missing, ct));
        Assert.Equal(2, handler.Requests.Count);

        async Task<CacheLookup<WordPressTvEmbedResolver.Video>> ReadStoredAsync(string key)
        {
            // HybridCache 把结果交给等待方后完成 L2 填充。
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var entry = await cache.TryGetAsync(group, key, ct);
                if (entry.Found)
                    return entry;

                await Task.Delay(TimeSpan.FromMilliseconds(10), ct);
            }
            return default;
        }
    }

    private sealed class VideoCache() : MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    private sealed class PlaybackHandler : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];
        internal string? LastUserAgent { get; private set; }
        internal HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        internal string Body { get; set; } = """{"provider_name":"Vimeo","type":"video","width":422,"height":750,"html":"<iframe src='https://attacker.example'></iframe>"}""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            LastUserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body),
            });
        }
    }

    [Fact]
    public async Task 提供者表可以换掉()
    {
        var resolver = new EmbedResolver([]);

        Assert.Null(await resolver.ResolveAsync("https://vimeo.com/123456789", TestContext.Current.CancellationToken));
    }
}

/// <summary>保存前的清洗：纯文本行内内容按定义的 <c>Plain</c> 跳过，表格的单元格按行内白名单清洗，再清洗一次不再变化。</summary>
public sealed class BlockSanitizerPlainTests
{
    [Fact]
    public void 纯文本属性不清洗富文本属性与表格单元格按行内白名单清洗()
    {
        // —— 步骤：纯文本属性不清洗，富文本属性清洗 ——
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Add("acme/snippet", b => b
            .Title("片段")
            .Attribute(BlockAttributeDefinition.PlainText("code", "源码"))
            .Attribute(BlockAttributeDefinition.RichText("note", "备注")));
        registry.Freeze();
        var sanitizer = new BlockSanitizer(new RichTextSanitizer(), registry);
        var tree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "acme/snippet", "attrs": { "code": "<script>alert(1)</script>", "note": "好<script>x()</script>" } },
                { "type": "core/code", "attrs": { "text": "<script>alert(1)</script>" } },
                { "type": "core/markdown", "attrs": { "source": "# 正文\n\n<script>alert(1)</script>" } },
                { "type": "core/code", "attrs": { "text": "\n\t字面 &amp;\n", "formattedText": "\n<strong onclick='bad()'>\t字面</strong> &amp;amp;\n" } },
                { "type": "core/code", "attrs": { "text": "<script>", "formattedText": "<strong>旧内容</strong>" } },
                { "type": "core/code", "attrs": { "text": "跳转", "formattedText": "<a href='javascript:bad()'>跳转</a>" } }
              ]
            }
            """);

        var clean = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: false));

        // Plain 的属性原样留着（渲染时整段编码），同一个区块里的普通 richtext 照清洗
        Assert.Equal("<script>alert(1)</script>", clean.Blocks[0].GetString("code"));
        Assert.Equal("好", clean.Blocks[0].GetString("note"));

        // core/code 的 text 走的也是 Plain，不再按区块名硬编码
        Assert.True(registry.Find("core/code")!.Attribute("text")!.Plain);
        Assert.Equal("<script>alert(1)</script>", clean.Blocks[1].GetString("text"));
        Assert.Equal("# 正文\n\n<script>alert(1)</script>", clean.Blocks[2].GetString("source"));
        Assert.Equal("\n<strong>\t字面</strong> &amp;amp;\n", clean.Blocks[3].GetString("formattedText"));
        Assert.Null(clean.Blocks[4].GetString("formattedText"));
        Assert.Equal("<script>", clean.Blocks[4].GetString("text"));
        Assert.Null(clean.Blocks[5].GetString("formattedText"));
        Assert.Same(clean, sanitizer.Sanitize(clean, new SanitizeContext(AllowUnfilteredHtml: false)));

        // —— 步骤：表格的单元格按行内白名单清洗 ——
        var tableSanitizer = new BlockSanitizer(new RichTextSanitizer());
        var table = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                {
                  "type": "core/table",
                  "attrs": { "rows": [ { "cells": ["<b onclick=\"x()\">甲</b>", "乙<script>z()</script>"] }, { "cells": [] } ], "caption": "表<script>y()</script>" }
                }
              ]
            }
            """);

        var cleanTable = tableSanitizer.Sanitize(table, new SanitizeContext(AllowUnfilteredHtml: false));
        var rows = cleanTable.Blocks[0].Attrs!.Value.GetProperty("rows");

        Assert.Equal(["<b>甲</b>", "乙"], rows[0].GetProperty("cells").EnumerateArray().Select(static c => c.GetString()));
        Assert.Empty(rows[1].GetProperty("cells").EnumerateArray());
        Assert.Equal("表", cleanTable.Blocks[0].GetString("caption"));

        // 再清洗一次不再变化
        Assert.Same(cleanTable, tableSanitizer.Sanitize(cleanTable, new SanitizeContext(AllowUnfilteredHtml: false)));
    }
}
