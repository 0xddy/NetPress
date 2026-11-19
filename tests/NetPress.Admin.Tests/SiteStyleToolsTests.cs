using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;

namespace NetPress.Admin.Tests;

/// <summary>站点编辑器的配色、字体和阴影的预览、保存及恢复默认。</summary>
public sealed partial class SiteStyleToolsTests
{
    private const string Theme = "twentytwentyfive";
    private const string DesignPath = "/admin/site-editor/styles";
    private const string FontPath = "/api/v1/admin/theme-fonts";
    private const string PreviewPath = "/_np/theme-settings-preview";
    private const string TokenField = "__RequestVerificationToken";
    private const string Preset = "np-custom-ocean";
    private const string Color = "#13579b";
    private const string GradientPreset = "np-custom-daybreak";
    private const string Gradient = "linear-gradient(135deg, #13579b 0%, #8642ac 100%)";
    private const string Hover = "#8642ac";
    private const string FontSizePreset = "np-size-editorial";
    private const string FluidSize = "clamp(18px, 1.125rem + ((1vw - 3.2px) * 1.176), 30px)";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 站点标识和样式的混合预览仅作用于已授权的当前请求()
    {
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        var page = await site.GetAsync(DesignPath, site.Admin, Ct);
        var (token, headers) = DesignAntiforgery(page);
        const string identityPath = "/_np/site-identity-preview";
        const string title = "Unpublished W234 title";
        (string Name, string Value)[] style = [("variation", "global-01-evening"), ("stylePresetPatch", """{"full":"1"}""")];
        var identity = DesignFields(token, "0", [.. style, ("name", title), ("description", "Unpublished tagline"), ("logoId", "0"), ("iconId", "0")]);
        var styles = DesignFields(token, "0", [.. style, ("target", "home"), ("identity.name", title),
            ("identity.description", "Unpublished tagline"), ("identity.logoId", "0"), ("identity.iconId", "0")]);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(identityPath, identity, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(PreviewPath, styles, site.Author, headers, Ct)).StatusCode);
        var wrongTheme = identity.Select(static field => field.Key == "theme" ? new("theme", "inactive") : field);
        Assert.Equal(StatusCodes.Status400BadRequest, (await site.FormAsync(identityPath, wrongTheme, site.Admin, headers, Ct)).StatusCode);

        AssertPreview(await site.FormAsync(identityPath, identity, site.Admin, headers, Ct));
        AssertPreview(await site.FormAsync(PreviewPath, styles, site.Admin, headers, Ct));

        var visitor = await site.GetAsync("/", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, visitor.StatusCode);
        Assert.DoesNotContain(title, visitor.Body, StringComparison.Ordinal);
        Assert.Contains("--np-color-base:#FFFFFF", visitor.Body, StringComparison.OrdinalIgnoreCase);

        static void AssertPreview(TestResponse preview)
        {
            Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
            Assert.Contains("no-store", preview.Headers.CacheControl.ToString(), StringComparison.Ordinal);
            Assert.Contains(title, preview.Body, StringComparison.Ordinal);
            Assert.Contains("--np-color-base:#1B1B1B", preview.Body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task 配色字体预览保存和重置互不覆盖()
    {
        var themes = Path.Combine(RepositoryRoot(), "themes");
        var font = await File.ReadAllBytesAsync(Path.Combine(themes, Theme, "assets", "fonts", "fira-sans", "FiraSans-Regular.woff2"), Ct);
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        var page = await site.GetAsync(DesignPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var (token, headers) = DesignAntiforgery(page);

        // 先保存布局选项；后续的字体库操作必须保留它。
        AssertSaved(await DesignAsync((await TimelineAsync()).Version));
        var layout = await TimelineAsync();
        Assert.Equal("text", layout.Settings.Options!.Value.GetProperty("blogLayout").GetString());
        Assert.Null(layout.Settings.Styles);

        // 拒绝未授权、缺少防伪令牌和伪装成字体的上传。
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(FontPath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await UploadAsync(font, token, site.Author)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await UploadAsync(font, "", site.Admin)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await UploadAsync(new byte[64], token, site.Admin)).StatusCode);
        Assert.Equal(0, ReadJson(await site.GetAsync(FontPath, site.Admin, Ct)).GetArrayLength());

        // 安装不会启用字形，也不会修改主题设计的并发版本。
        var installed = ReadJson(await UploadAsync(font, token, site.Admin));
        var fontId = installed.GetProperty("id").GetGuid();
        var slug = installed.GetProperty("slug").GetString()!;
        var url = $"/_np/theme-fonts/{fontId:N}";
        Assert.Equal("Fira Sans", installed.GetProperty("family").GetString());
        Assert.Equal("normal", installed.GetProperty("style").GetString());
        Assert.Equal(400, installed.GetProperty("weight").GetInt32());
        Assert.Equal(400, installed.GetProperty("maxWeight").GetInt32());
        Assert.Equal(url, installed.GetProperty("url").GetString());
        var resource = await site.GetAsync(url, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, resource.StatusCode);
        Assert.Equal("font/woff2", resource.Headers.ContentType.ToString());
        Assert.StartsWith("wOF2", resource.Body, StringComparison.Ordinal);
        var afterUpload = await TimelineAsync();
        Assert.Equal(layout.Version, afterUpload.Version);
        Assert.Null(afterUpload.Settings.Styles);

        // 独立启用字形；过期的停用请求不能覆盖这个版本。
        var activated = ReadJson(await ActivateAsync(layout.Version, $$"""{"active":["{{fontId:D}}"],"disabled":[]}"""));
        var fontVersion = activated.GetProperty("version").GetInt32();
        Assert.Equal(layout.Version + 1, fontVersion);
        var activatedStyles = activated.GetProperty("styles");
        var family = Assert.Single(activatedStyles.GetProperty("settings").GetProperty("typography").GetProperty("fontFamilies").EnumerateArray());
        Assert.Equal(slug, family.GetProperty("slug").GetString());
        var face = Assert.Single(family.GetProperty("npInstalledFaces").EnumerateArray());
        Assert.Equal(fontId.ToString("N"), face.GetProperty("id").GetString());
        Assert.Equal(StatusCodes.Status409Conflict, (await ActivateAsync(layout.Version, """{"active":[],"disabled":[]}""")).StatusCode);

        // 同一份设计表单提交自定义预设、元素排版、链接配色和字体分配。
        (string Name, string Value)[] changes =
        [
            ("styleElementColorPatch", $$"""{"link":{"text":"var:preset|color|{{Preset}}","hoverText":"{{Hover}}"} }"""),
            ("stylePalettePatch", $$"""{"colors":[{"slug":"{{Preset}}","name":"深海","value":"{{Color}}"}],"gradients":[{"slug":"{{GradientPreset}}","name":"破晓","value":"{{Gradient}}"}]}"""),
            ("styleFontPatch", $$"""{"link":"{{slug}}"}"""),
            ("styleFontSizePresets", $$$"""{"theme":{"small":{"size":"18px","mode":"auto"}},"custom":[{"slug":"{{{FontSizePreset}}}","name":"编辑字号","size":"24px","mode":"bounded","min":"18px","max":"30px"}]}"""),
            ("styleTypographyPatch", $$$"""{"text":{"fontSize":"var:preset|font-size|{{{FontSizePreset}}}","fontWeight":"700","fontStyle":"italic","lineHeight":"1.65","letterSpacing":"0.45px","textTransform":"uppercase","textAlign":"center"},"link":{"textDecoration":"underline"},"button":{"fontSize":"24px","fontWeight":"700"},"h1":{"fontSize":"32px"}}"""),
        ];
        var rejectedTypography = await site.FormAsync(PreviewPath,
            DesignFields(fontVersion, [("styleTypographyPatch", """{"text":{"lineHeight":"1; color:red"}}"""), ("target", "home")]),
            site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejectedTypography.StatusCode);
        var preview = await site.FormAsync(PreviewPath, DesignFields(fontVersion, [.. changes, ("target", "home"), ("styleSection", "overview")]),
            site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        var previewPalette = preview.Headers["X-NetPress-Preview-Palette"].ToString().Split(',');
        Assert.Equal(["base", "contrast", "accent-1", "accent-2"], previewPalette.Take(4));
        Assert.Contains(Preset, previewPalette);
        Assert.Contains("<style id=\"np-styles\"", preview.Body, StringComparison.Ordinal);
        Assert.Contains($"--np-color-{Preset}:{Color};", preview.Body, StringComparison.Ordinal);
        Assert.Contains($"--np-font-size-{FontSizePreset}:{FluidSize};", preview.Body, StringComparison.Ordinal);
        AssertStyleCss(preview.Body);
        var book = await site.FormAsync(PreviewPath, DesignFields(fontVersion, [.. changes, ("target", "book")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, book.StatusCode);
        using (var bookDocument = new HtmlParser().ParseDocument(book.Body))
        {
            const string cardAttribute = "data-np-style-book-color-card";
            const string colors = "[data-np-style-book-group='color']";
            const string overview = "[data-np-style-book-group='color-overview']";
            var colorCards = bookDocument.QuerySelectorAll($"{colors} > [{cardAttribute}]");
            Assert.Equal(["theme-colors", "custom-colors", "custom-gradients"], colorCards.Select(card => card.GetAttribute(cardAttribute)));
            var overviewCard = Assert.Single(bookDocument.QuerySelectorAll($"{overview} > [{cardAttribute}]"));
            Assert.Equal("theme-colors", overviewCard.GetAttribute(cardAttribute));
            Assert.Contains("base", overviewCard.QuerySelectorAll("[data-np-style-book-swatch]").Select(swatch => swatch.GetAttribute("data-np-style-book-swatch")));
            Assert.NotNull(overviewCard.QuerySelector(".has-accent-6-background-color[data-np-style-book-swatch='accent-6']"));
            Assert.Null(overviewCard.QuerySelector($"[data-np-style-book-swatch='{Preset}'], [data-np-style-book-swatch='{GradientPreset}']"));
            var colorSwatch = Assert.Single(bookDocument.QuerySelectorAll($"{colors} > [{cardAttribute}='custom-colors'] [data-np-style-book-swatch='{Preset}']"));
            var gradientSwatch = Assert.Single(bookDocument.QuerySelectorAll($"{colors} > [{cardAttribute}='custom-gradients'] [data-np-style-book-swatch='{GradientPreset}']"));
            Assert.Equal($"background-color:{Color}", colorSwatch.GetAttribute("style"));
            Assert.Equal($"background-image:{Gradient}", gradientSwatch.GetAttribute("style"));

            const string categoryAttribute = "data-np-style-book-category";
            var categories = bookDocument.QuerySelectorAll($"[data-np-style-book-group='blocks'] > [{categoryAttribute}]")
                .Select(category => category.GetAttribute(categoryAttribute));
            Assert.Equal(["site-identity", "design", "posts", "comments", "media", "widgets"], categories.Take(6));
            Assert.NotNull(bookDocument.QuerySelector("[data-np-style-book-sample='core/paragraph']"));
            Assert.NotNull(bookDocument.QuerySelector("[data-np-style-book-sample='core/button']"));
            Assert.NotNull(bookDocument.QuerySelector("[data-np-style-book-sample='core/more'] .np-style-book__boundary"));
            Assert.NotNull(bookDocument.QuerySelector("[data-np-style-book-sample='core/nextpage'] .np-style-book__boundary"));
            Assert.NotNull(bookDocument.QuerySelector("[data-np-style-book-category='widgets'] [data-np-style-book-sample='core/html'] .np-style-book__example p"));
            const string samplePath = "/_themes/twentytwentyfive/current/samples/style-book";
            Assert.NotNull(bookDocument.QuerySelector($"[data-np-style-book-sample='core/audio'] audio[controls][src='{samplePath}.mp3']"));
            Assert.NotNull(bookDocument.QuerySelector($"[data-np-style-book-sample='core/video'] video[controls][src='{samplePath}.mp4']"));
        }
        Assert.Contains($"--np-color-{Preset}:{Color};", book.Body, StringComparison.Ordinal);
        Assert.Equal("no-store", book.Headers.CacheControl.ToString());

        // Midnight 的双色样例同时展示色值和应用同一 SVG 滤镜的图片。
        var midnightBook = await site.FormAsync(PreviewPath,
            DesignFields(fontVersion, [("variation", "colors-08-midnight"), ("target", "book")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, midnightBook.StatusCode);
        using (var midnightDocument = new HtmlParser().ParseDocument(midnightBook.Body))
        {
            Assert.Equal("background-color:#79F3B133",
                midnightDocument.QuerySelector("[data-np-style-book-group='color'] [data-np-style-book-swatch='accent-6']")?.GetAttribute("style"));
            var duotone = Assert.Single(midnightDocument.QuerySelectorAll("[data-np-style-book-group='color'] > [data-np-style-book-color-card='duotones']"));
            Assert.Equal(["#4433A6", "#79F3B1"], duotone.QuerySelectorAll("[data-np-style-book-swatch]").Select(swatch => swatch.GetAttribute("data-np-style-book-swatch")));
            var filter = Assert.Single(duotone.QuerySelectorAll("svg filter[id]"));
            Assert.NotNull(filter.QuerySelector("feComponentTransfer"));
            var image = Assert.Single(duotone.QuerySelectorAll("img[style]"));
            Assert.Contains($"filter:url(#{filter.Id})", image.GetAttribute("style"), StringComparison.Ordinal);
        }

        var afterPreview = await TimelineAsync();
        Assert.Equal(fontVersion, afterPreview.Version);
        Assert.True(JsonElement.DeepEquals(activatedStyles, afterPreview.Settings.Styles!.Value));
        Assert.True(JsonElement.DeepEquals(layout.Settings.Options!.Value, afterPreview.Settings.Options!.Value));

        var published = await DesignAsync(fontVersion, [.. changes, ("styleSection", "typography"), ("styleDetail", "sizes/" + FontSizePreset)]);
        AssertSaved(published);
        var destination = new Uri(new Uri("http://localhost"), published.Headers.Location!);
        Assert.Equal("sizes/" + FontSizePreset, QueryHelpers.ParseQuery(destination.Query)["detail"].ToString());
        var saved = await TimelineAsync();
        Assert.Equal(fontVersion + 1, saved.Version);
        var savedStyles = saved.Settings.Styles!.Value;
        var link = savedStyles.GetProperty("styles").GetProperty("elements").GetProperty("link");
        Assert.Equal($"var:preset|color|{Preset}", link.GetProperty("color").GetString());
        Assert.Equal(Hover, link.GetProperty(":hover").GetProperty("color").GetProperty("text").GetString());
        Assert.Equal($"var:preset|font-family|{slug}", link.GetProperty("typography").GetProperty("fontFamily").GetString());
        Assert.Equal("underline", link.GetProperty("typography").GetProperty("textDecoration").GetString());
        var typography = savedStyles.GetProperty("styles").GetProperty("typography");
        Assert.Equal("0.45px", typography.GetProperty("letterSpacing").GetString());
        Assert.Equal("uppercase", typography.GetProperty("textTransform").GetString());
        var sizes = savedStyles.GetProperty("settings").GetProperty("typography").GetProperty("fontSizes");
        Assert.Equal("18px", sizes[1].GetProperty("fluid").GetProperty("min").GetString());
        Assert.Equal("30px", sizes[1].GetProperty("fluid").GetProperty("max").GetString());
        await using (var scope = site.Site.CreateScope())
        {
            var fontSizes = scope.ServiceProvider.GetRequiredService<IThemePalette>().FontSizes;
            Assert.Equal(FluidSize, Assert.Single(fontSizes, static size => size.Slug == FontSizePreset).Value);
        }
        var custom = Assert.Single(savedStyles.GetProperty("settings").GetProperty("color").GetProperty("palette").EnumerateArray());
        Assert.Equal(Preset, custom.GetProperty("slug").GetString());
        Assert.Equal(Color, custom.GetProperty("value").GetString());
        var home = await site.GetAsync("/", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, home.StatusCode);
        Assert.Contains($"--np-color-{Preset}:{Color};", home.Body, StringComparison.Ordinal);
        Assert.Contains($"--np-font-size-{FontSizePreset}:{FluidSize};", home.Body, StringComparison.Ordinal);
        var stylesheet = PublishedStylesPattern().Match(home.Body).Groups[1].Value;
        Assert.NotEmpty(stylesheet);
        var css = await site.GetAsync(stylesheet, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
        AssertStyleCss(css.Body);

        // 恢复默认只撤销风格覆盖，布局和已安装的字体仍在。
        AssertSaved(await DesignAsync(saved.Version, ("styleReset", "1")));
        var reset = await TimelineAsync();
        Assert.Null(reset.Settings.Styles);
        Assert.True(JsonElement.DeepEquals(layout.Settings.Options!.Value, reset.Settings.Options!.Value));
        var remaining = Assert.Single(ReadJson(await site.GetAsync(FontPath, site.Admin, Ct)).EnumerateArray());
        Assert.True(JsonElement.DeepEquals(installed, remaining));
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync(url, cancellationToken: Ct)).StatusCode);

        var deleted = await site.FormAsync(FontPath,
            [new(TokenField, token), new("action", "delete"), new("slug", slug), new("id", fontId.ToString("D"))], site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status204NoContent, deleted.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(url, cancellationToken: Ct)).StatusCode);
        Assert.Equal(0, ReadJson(await site.GetAsync(FontPath, site.Admin, Ct)).GetArrayLength());

        async Task<ThemeStyleTimeline> TimelineAsync()
        {
            await using var scope = site.Site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IThemeStyleHistory>().ListAsync(Theme, Ct);
        }

        Task<TestResponse> UploadAsync(byte[] bytes, string formToken, ClaimsPrincipal user) => site.MultipartAsync(FontPath,
            [("font", "fixture.woff2", bytes, "font/woff2")], [new(TokenField, formToken), new("action", "upload")], user, headers, Ct);

        Task<TestResponse> ActivateAsync(int version, string activation) => site.FormAsync(FontPath,
            [new(TokenField, token), new("action", "update"), new("theme", Theme), new("designVersion", Version(version)), new("activation", activation)], site.Admin, headers, Ct);

        KeyValuePair<string, string>[] DesignFields(int version, (string Name, string Value)[] fields) =>
            SiteStyleToolsTests.DesignFields(token, Version(version), [("field.blogLayout", "text"), .. fields]);

        Task<TestResponse> DesignAsync(int version, params (string Name, string Value)[] fields) =>
            site.FormAsync(DesignPath, DesignFields(version, fields), site.Admin, headers, Ct);

        void AssertStyleCss(string stylesheetBody)
        {
            Assert.Matches($@"a\{{[^}}]*color:var\(--np-color-{Preset}\)", stylesheetBody);
            Assert.Matches($@"a\{{[^}}]*font-family:var\(--np-font-family-{slug}\)", stylesheetBody);
            Assert.Contains($"a:where(:hover){{color:{Hover}}}", stylesheetBody, StringComparison.Ordinal);
            Assert.Matches($@"body\{{[^}}]*font-size:var\(--np-font-size-{FontSizePreset}\)[^}}]*line-height:1.65", stylesheetBody);
            Assert.Matches(@"\.np-block-button\{[^}]*font-size:24px", stylesheetBody);
            Assert.Matches(@"h1\{[^}]*font-size:32px", stylesheetBody);
            Assert.Contains($"@font-face{{font-family:{slug};font-style:normal;font-weight:400;font-display:swap;src:url(\"{url}\")}}", stylesheetBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 阴影预设保存详情并独立恢复默认()
    {
        const string defaultDetail = "edit/default/natural";
        const string inherited = "6px 6px 9px rgba(0, 0, 0, 0.2)";
        const string overridden = "1.5em -7px 0.6rem 0px rgba(51, 102, 153, 0.4)";
        const string customSlug = "custom-shadow-2";
        const string customDetail = "edit/custom/" + customSlug;
        const string customValue = "2px 3px 5px rgba(21, 45, 67, 0.3), inset 0 0 2px #123456";
        const string customPreset = $$"""{"slug":"{{customSlug}}","name":"旧式双层","value":"{{customValue}}"}""";
        const string defaultPreset = $$"""{"slug":"natural","name":"Natural","value":"{{overridden}}"}""";
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);

        var (page, version) = await GetDetailAsync(defaultDetail, defaultDetail);
        var (token, headers) = DesignAntiforgery(page);
        await GetDetailAsync("edit/custom/bad_slug", "");

        var saved = await SaveShadowsAsync(version, customDetail, $"[{defaultPreset},{customPreset}]");
        AssertDetailRedirect(saved, customDetail);
        var (_, savedVersion) = await GetDetailAsync(customDetail, customDetail);
        await AssertVisitorShadowsAsync(overridden);

        // 单项恢复提交剩余的用户预设，保留旧式 slug 和多层 CSS。
        var reset = await SaveShadowsAsync(savedVersion, defaultDetail, $"[{customPreset}]");
        AssertDetailRedirect(reset, defaultDetail);
        await AssertVisitorShadowsAsync(inherited);
        var (resetPage, _) = await GetDetailAsync(defaultDetail, defaultDetail);
        using var document = new HtmlParser().ParseDocument(resetPage.Body);
        var form = Assert.Single(document.QuerySelectorAll("form[data-np-theme-styles]"));
        using var styles = JsonDocument.Parse(form.GetAttribute("data-np-theme-styles")!);
        var presets = styles.RootElement.GetProperty("settings").GetProperty("shadow").GetProperty("presets");
        var stored = Assert.Single(presets.EnumerateArray());
        Assert.Equal(customSlug, stored.GetProperty("slug").GetString());
        Assert.Equal(customValue, stored.GetProperty("value").GetString());

        async Task<(TestResponse Page, string Version)> GetDetailAsync(string detail, string expected)
        {
            var path = QueryHelpers.AddQueryString(DesignPath + "?section=shadows", "detail", detail);
            var response = await site.GetAsync(path, site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var detailDocument = new HtmlParser().ParseDocument(response.Body);
            var field = Assert.Single(detailDocument.QuerySelectorAll("input[name='styleDetail']"));
            Assert.Equal(expected, field.GetAttribute("value"));
            var designVersion = Assert.Single(detailDocument.QuerySelectorAll("input[name='designVersion']")).GetAttribute("value");
            Assert.False(string.IsNullOrEmpty(designVersion));
            return (response, designVersion);
        }

        Task<TestResponse> SaveShadowsAsync(string designVersion, string detail, string presets) => site.FormAsync(DesignPath,
            DesignFields(token, designVersion, [("styleSection", "shadows"), ("styleDetail", detail), ("styleShadowPresets", presets)]),
            site.Admin, headers, Ct);

        static void AssertDetailRedirect(TestResponse response, string detail)
        {
            AssertSaved(response);
            var destination = new Uri(new Uri("http://localhost"), response.Headers.Location!);
            var query = QueryHelpers.ParseQuery(destination.Query);
            Assert.Equal("shadows", query["section"].ToString());
            Assert.Equal(detail, query["detail"].ToString());
        }

        async Task AssertVisitorShadowsAsync(string naturalValue)
        {
            var home = await site.GetAsync("/", cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, home.StatusCode);
            Assert.Contains($"--np-shadow-{customSlug}:{customValue};", home.Body, StringComparison.Ordinal);
            Assert.Equal(naturalValue, Assert.Single(Regex.Matches(home.Body, @"--np-shadow-natural:([^;]+);")).Groups[1].Value);
        }
    }

    [Fact]
    public async Task 按钮独立样例与平板悬停样式可预览发布和单独重置()
    {
        const string defaultBackground = "#29436e";
        const string tabletHoverBackground = "#c74f26";
        const string tabletHoverField = "variant.outline.viewport.tablet.state.hover.backgroundColor";
        const string changes = $$$"""{"core/button":{"backgroundColor":"{{{defaultBackground}}}","{{{tabletHoverField}}}":"{{{tabletHoverBackground}}}"}}""";
        const string reset = $$$"""{"core/button":{"{{{tabletHoverField}}}":""}}""";
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        var design = await site.GetAsync(DesignPath, site.Admin, Ct);
        var version = DesignVersion(design);
        var (token, headers) = DesignAntiforgery(design);

        // 独立预览只渲染所选区块，草稿样式随该文档内联。
        var preview = await PreviewAsync("core/button");
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        using (var document = new HtmlParser().ParseDocument(preview.Body))
        {
            var specimen = Assert.Single(document.QuerySelectorAll("main[data-np-style-block-specimen]"));
            Assert.Single(specimen.QuerySelectorAll("button.np-button"));
            Assert.Null(document.QuerySelector("[data-np-style-book]"));
            AssertTabletHover(Assert.Single(document.QuerySelectorAll("style#np-styles")).TextContent);
        }
        Assert.Equal(StatusCodes.Status400BadRequest, (await PreviewAsync("core/unknown")).StatusCode);

        // 从集中保存发布两种值，再只重置平板下的描边悬停值。
        AssertSaved(await SaveAsync(version, changes));
        var publishedCss = await VisitorCssAsync();
        AssertDefault(publishedCss);
        AssertTabletHover(publishedCss);

        AssertSaved(await SaveAsync(DesignVersion(await site.GetAsync(DesignPath, site.Admin, Ct)), reset));
        var resetCss = await VisitorCssAsync();
        AssertDefault(resetCss);
        Assert.DoesNotContain(tabletHoverBackground, resetCss, StringComparison.Ordinal);

        Task<TestResponse> PreviewAsync(string blockType) => site.FormAsync(PreviewPath,
            DesignFields(token, version, [("target", "specimen"), ("previewBlockType", blockType), ("styleBlockPatch", changes)]),
            site.Admin, headers, Ct);

        Task<TestResponse> SaveAsync(string designVersion, string patch) => site.FormAsync(DesignPath,
            DesignFields(token, designVersion, [("styleBlockPatch", patch)]), site.Admin, headers, Ct);

        async Task<string> VisitorCssAsync()
        {
            var home = await site.GetAsync("/", cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, home.StatusCode);
            var stylesheet = PublishedStylesPattern().Match(home.Body).Groups[1].Value;
            Assert.NotEmpty(stylesheet);
            var css = await site.GetAsync(stylesheet, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
            return css.Body;
        }

        static string DesignVersion(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var document = new HtmlParser().ParseDocument(response.Body);
            var versionInput = Assert.Single(document.QuerySelectorAll("input[name='designVersion']"));
            var value = versionInput.GetAttribute("value");
            Assert.False(string.IsNullOrEmpty(value));
            return value;
        }

        static void AssertDefault(string css) =>
            Assert.Matches(@"\.np-block-button\{[^}]*background-color:" + defaultBackground + "[;}]", css);

        static void AssertTabletHover(string css)
        {
            Assert.Matches(@"@media \(480px < width <= 782px\)\{\s*(?:[^{}]*\{[^{}]*\}\s*)*" +
                @"\.np-block-button:where\(\.is-style-outline\):where\(:hover\)[^{]*\{[^}]*background-color:" + tabletHoverBackground + "[;}]", css);
            Assert.Single(Regex.Matches(css, tabletHoverBackground));
        }
    }

    [Fact]
    public async Task 区块组合控件能替换旧的平板简写并保留其他范围()
    {
        const string block = "core/button";
        const string prefix = "variant.outline.viewport.tablet.";
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        using var imported = JsonDocument.Parse("""
            {"styles":{"blocks":{"core/button":{
              "typography":{"fontWeight":"500"},
              "variations":{"outline":{"@tablet":{
                "typography":{"fontWeight":"400","fontStyle":"normal","fontSize":"var:preset|font-size|large"},
                "spacing":{"padding":"10px 6px"},
                "border":{"style":"dashed","radius":"12px 24px"}
              }}}
            }}}}
            """);
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var saved = await store.SaveAsync(Theme, new ThemeSettings { Styles = imported.RootElement }, Ct);
            Assert.False(saved.Vetoed);
            var active = await scope.ServiceProvider.GetRequiredService<IBlockGlobalStyles>().GetAsync(Ct);
            Assert.Equal("var(--np-font-size-large)", active.Values[block][prefix + "fontSize"]);
        }

        var design = await site.GetAsync(DesignPath, site.Admin, Ct);
        var (token, headers) = DesignAntiforgery(design);
        using var document = new HtmlParser().ParseDocument(design.Body);
        var version = Assert.Single(document.QuerySelectorAll("input[name='designVersion']")).GetAttribute("value")!;
        var changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string>>
        {
            [block] = new()
            {
                [prefix + "fontWeight"] = "700",
                [prefix + "fontStyle"] = "italic",
                [prefix + "paddingTop"] = "18px",
                [prefix + "paddingRight"] = "6px",
                [prefix + "paddingBottom"] = "10px",
                [prefix + "paddingLeft"] = "6px",
                [prefix + "borderTopLeftRadius"] = "16px",
                [prefix + "borderTopRightRadius"] = "24px",
                [prefix + "borderBottomRightRadius"] = "12px",
                [prefix + "borderBottomLeftRadius"] = "24px",
            },
        });
        var result = await site.FormAsync(DesignPath, DesignFields(token, version, [("styleBlockPatch", changes)]), site.Admin, headers, Ct);
        AssertSaved(result);

        await using var restoredScope = site.Site.CreateScope();
        var restored = await restoredScope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(Theme, Ct);
        var button = restored.Styles!.Value.GetProperty("styles").GetProperty("blocks").GetProperty(block);
        Assert.Equal("500", button.GetProperty("typography").GetProperty("fontWeight").GetString());
        var tablet = button.GetProperty("variations").GetProperty("outline").GetProperty("@tablet");
        Assert.Equal("700", tablet.GetProperty("fontWeight").GetString());
        Assert.Equal("italic", tablet.GetProperty("fontStyle").GetString());
        var typography = tablet.GetProperty("typography");
        Assert.False(typography.TryGetProperty("fontWeight", out _));
        Assert.Equal("var:preset|font-size|large", typography.GetProperty("fontSize").GetString());
        Assert.Equal("18px", tablet.GetProperty("paddingTop").GetString());
        Assert.Equal("10px", tablet.GetProperty("paddingBottom").GetString());
        Assert.False(tablet.TryGetProperty("spacing", out _));
        Assert.Equal("16px", tablet.GetProperty("borderTopLeftRadius").GetString());
        Assert.Equal("24px", tablet.GetProperty("borderBottomLeftRadius").GetString());
        var border = tablet.GetProperty("border");
        Assert.False(border.TryGetProperty("radius", out _));
        Assert.Equal("dashed", border.GetProperty("style").GetString());
    }

    [Fact]
    public async Task 站点布局使用同一草稿预览发布并独立重置边距()
    {
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        using var imported = JsonDocument.Parse("""
            {"settings":{"layout":{"contentSize":"clamp(30rem, 60vw, 46rem)"}},
             "styles":{"spacing":{"padding":"17px"},"typography":{"lineHeight":"1.7"}}}
            """);
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            Assert.False((await store.SaveAsync(Theme, new ThemeSettings { Styles = imported.RootElement }, Ct)).Vetoed);
        }

        var editor = await site.GetAsync(DesignPath + "?section=layout", site.Admin, Ct);
        var (token, headers) = DesignAntiforgery(editor);
        using var document = new HtmlParser().ParseDocument(editor.Body);
        var version = Assert.Single(document.QuerySelectorAll("input[name='designVersion']")).GetAttribute("value")!;
        Assert.Single(document.QuerySelectorAll("[data-np-theme-layout] input[name='styleLayoutPatch']"));
        Assert.Empty(document.QuerySelectorAll("[name='token.layout.contentSize']"));

        const string changes = """
            {"wideSize":"70rem","padding.top":"22px","padding.right":"var(--np-spacing-40)","blockGap":"2.4rem"}
            """;
        var preview = await site.FormAsync(PreviewPath,
            DesignFields(token, version, [("styleLayoutPatch", changes), ("target", "home")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.Contains("--np-layout-content:clamp(30rem, 60vw, 46rem)", preview.Body, StringComparison.Ordinal);
        Assert.Contains("--np-layout-wide:70rem", preview.Body, StringComparison.Ordinal);
        Assert.Contains("--np-layout-padding-top:22px", preview.Body, StringComparison.Ordinal);
        Assert.Contains("--np-layout-padding-right:var(--np-spacing-40)", preview.Body, StringComparison.Ordinal);
        Assert.Contains("--np-layout-padding-left:17px", preview.Body, StringComparison.Ordinal);
        Assert.Contains("--np-style-block-gap:2.4rem", preview.Body, StringComparison.Ordinal);

        var invalid = await site.FormAsync(PreviewPath,
            DesignFields(token, version, [("styleLayoutPatch", """{"padding.top":"20px; color:red"}"""), ("target", "home")]),
            site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, invalid.StatusCode);
        AssertSaved(await site.FormAsync(DesignPath,
            DesignFields(token, version, [("styleLayoutPatch", changes)]), site.Admin, headers, Ct));

        var updated = await site.GetAsync(DesignPath + "?section=layout", site.Admin, Ct);
        using var updatedDocument = new HtmlParser().ParseDocument(updated.Body);
        var updatedVersion = Assert.Single(updatedDocument.QuerySelectorAll("input[name='designVersion']")).GetAttribute("value")!;
        AssertSaved(await site.FormAsync(DesignPath,
            DesignFields(token, updatedVersion, [("styleLayoutPatch", """{"padding.top":"","blockGap":""}""")]), site.Admin, headers, Ct));
        await using var restoredScope = site.Site.CreateScope();
        var saved = await restoredScope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(Theme, Ct);
        var styles = saved.Styles!.Value.GetProperty("styles");
        var spacing = styles.GetProperty("spacing");
        var padding = spacing.GetProperty("padding");
        Assert.False(padding.TryGetProperty("top", out _));
        Assert.False(spacing.TryGetProperty("blockGap", out _));
        Assert.Equal("17px", padding.GetProperty("bottom").GetString());
        Assert.Equal("var(--np-spacing-40)", padding.GetProperty("right").GetString());
        Assert.Equal("1.7", styles.GetProperty("typography").GetProperty("lineHeight").GetString());
    }

    [Fact]
    public async Task 全局与区块自定义样式保留媒体比较符和主题规则并独立保存()
    {
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        var editor = await site.GetAsync(DesignPath + "?section=css", site.Admin, Ct);
        var (token, headers) = DesignAntiforgery(editor);
        using var document = new HtmlParser().ParseDocument(editor.Body);
        var version = Assert.Single(document.QuerySelectorAll("input[name='designVersion']")).GetAttribute("value")!;
        const string global = "@media (340px <= width < 2000px) { body { --np-w230-site: active; } }";
        const string paragraph = "outline-offset:2px; @media (400px <= width) { outline-width:3px; }";
        const string tabletKey = "variant.outline.viewport.tablet.css";
        const string hoverKey = "variant.outline.viewport.tablet.state.hover.css";
        const string tablet = "--np-w230-tablet: active;";
        const string hover = "--np-w230-hover: active;";
        var updates = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
        {
            ["core/paragraph"] = new(StringComparer.Ordinal) { ["css"] = paragraph },
            ["core/button"] = new(StringComparer.Ordinal) { [tabletKey] = tablet, [hoverKey] = hover },
        };
        var valid = JsonSerializer.Serialize(updates);
        var preview = await site.FormAsync(PreviewPath,
            DesignFields(token, version, [("css", global), ("styleBlockPatch", valid), ("target", "home")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        AssertStyles(preview.Body);

        updates["core/button"][hoverKey] = "--np-w230-invalid:var(--unfinished;";
        var broken = JsonSerializer.Serialize(updates);
        var invalidPreview = await site.FormAsync(PreviewPath,
            DesignFields(token, version, [("css", "body { content: \"<span>\"; }"), ("styleBlockPatch", broken), ("target", "home")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, invalidPreview.StatusCode);
        Assert.Contains(tablet, invalidPreview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("--np-w230-invalid", invalidPreview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<span>\";", invalidPreview.Body, StringComparison.Ordinal);
        var workspaceHeaders = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase) { ["X-NetPress-Workspace-Style"] = "1" };
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await site.FormAsync(DesignPath,
            DesignFields(token, version, [("css", global), ("styleBlockPatch", broken)]), site.Admin, workspaceHeaders, Ct)).StatusCode);

        AssertSaved(await site.FormAsync(DesignPath, DesignFields(token, version, [("css", global), ("styleBlockPatch", valid)]), site.Admin, headers, Ct));
        var visitor = await site.GetAsync("/", cancellationToken: Ct);
        using var home = new HtmlParser().ParseDocument(visitor.Body);
        var href = Assert.Single(home.QuerySelectorAll("link#np-styles")).GetAttribute("href")!;
        AssertStyles((await site.GetAsync(href, cancellationToken: Ct)).Body);

        await using var scope = site.Site.CreateScope();
        var settings = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(Theme, Ct);
        var styles = settings.Styles!.Value.GetProperty("styles");
        Assert.Equal(global, styles.GetProperty("css").GetString());
        var device = styles.GetProperty("blocks").GetProperty("core/button").GetProperty("variations").GetProperty("outline").GetProperty("@tablet");
        Assert.Equal(tablet, device.GetProperty("css").GetString());
        Assert.Equal(hover, device.GetProperty(":hover").GetProperty("css").GetString());

        static void AssertStyles(string css)
        {
            Assert.Contains("/* styles/sections/section-1.json */", css, StringComparison.Ordinal);
            Assert.Contains(global, css, StringComparison.Ordinal);
            Assert.Contains(paragraph, css, StringComparison.Ordinal);
            Assert.Contains("@media (480px < width <= 782px){@scope (.np-block-button:where(.is-style-outline))", css, StringComparison.Ordinal);
            Assert.Contains("@scope (.np-block-button:where(.is-style-outline):where(:hover),", css, StringComparison.Ordinal);
            Assert.Contains(hover, css, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 整套风格配色和排版可组合发布并单独恢复默认配色()
    {
        var themes = Path.Combine(RepositoryRoot(), "themes");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, Theme, Ct);
        const string full = "global-01-evening";
        const string color = "colors-02-noon";
        const string typography = "typography-typography-preset-2";
        using var existing = JsonDocument.Parse("""
            {"settings":{"layout":{"contentSize":"511px"}},
             "styles":{"spacing":{"blockGap":"37px"},"css":"body{--w231-css:1}",
                       "blocks":{"core/paragraph":{"css":"--w231-paragraph:1;"}}}}
            """);
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            Assert.False((await store.SaveAsync(Theme, new ThemeSettings { Styles = existing.RootElement }, Ct)).Vetoed);
        }

        var editor = await site.GetAsync(DesignPath + "?section=variations", site.Admin, Ct);
        var (token, headers) = DesignAntiforgery(editor);
        var version = ReadVersion(editor);
        var patch = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["full"] = "1",
            ["color"] = color,
            ["typography"] = typography,
        });
        (string Name, string Value)[] selection = [("variation", full), ("stylePresetPatch", patch), ("styleFontPatch", """{"link":"vollkorn"}""")];
        var preview = await site.FormAsync(PreviewPath, DesignFields(token, version, [.. selection, ("target", "home")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        AssertCombined(preview.Body, preview.Body);
        Assert.DoesNotContain("--np-layout-content:511px", preview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("--np-style-block-gap:37px", preview.Body, StringComparison.Ordinal);

        AssertSaved(await site.FormAsync(DesignPath, DesignFields(token, version, selection), site.Admin, headers, Ct));
        var published = await VisitorCss();
        AssertCombined(published.Tokens, published.Css);
        var updated = await site.GetAsync(DesignPath + "?section=variations", site.Admin, Ct);
        var updatedVersion = ReadVersion(updated);
        var book = await site.FormAsync(PreviewPath, DesignFields(token, updatedVersion,
            [("variation", full), ("stylePresetPatch", """{"color":"colors-08-midnight"}"""), ("target", "book")]), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, book.StatusCode);
        using (var bookDocument = new HtmlParser().ParseDocument(book.Body))
        {
            var duotone = Assert.Single(bookDocument.QuerySelectorAll("[data-np-style-book-group='color'] > [data-np-style-book-color-card='duotones']"));
            Assert.Equal(["#4433A6", "#79F3B1"], duotone.QuerySelectorAll("[data-np-style-book-swatch]").Select(swatch => swatch.GetAttribute("data-np-style-book-swatch")));
        }
        AssertSaved(await site.FormAsync(DesignPath, DesignFields(token, updatedVersion,
            [("variation", full), ("stylePresetPatch", """{"color":""}""")]), site.Admin, headers, Ct));
        var restored = await VisitorCss();
        Assert.Contains("--np-color-base:#FFFFFF", restored.Tokens, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("font-family:var(--np-font-family-fira-code)", restored.Css, StringComparison.Ordinal);
        Assert.Contains("body{--w231-css:1}", restored.Css, StringComparison.Ordinal);

        await using var savedScope = site.Site.CreateScope();
        var saved = await savedScope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(Theme, Ct);
        Assert.Equal(full, saved.Variation);
        var choices = saved.Styles!.Value.GetProperty("presetVariations");
        Assert.Equal("", choices.GetProperty("color").GetString());
        Assert.Equal(typography, choices.GetProperty("typography").GetString());

        static string ReadVersion(TestResponse response)
        {
            using var document = new HtmlParser().ParseDocument(response.Body);
            return Assert.Single(document.QuerySelectorAll("input[name='designVersion']")).GetAttribute("value")!;
        }

        async Task<(string Tokens, string Css)> VisitorCss()
        {
            var visitor = await site.GetAsync("/", cancellationToken: Ct);
            using var document = new HtmlParser().ParseDocument(visitor.Body);
            var tokens = Assert.Single(document.QuerySelectorAll("style#np-tokens")).TextContent;
            var href = Assert.Single(document.QuerySelectorAll("link#np-styles")).GetAttribute("href")!;
            var css = await site.GetAsync(href, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
            return (tokens, css.Body);
        }

        static void AssertCombined(string tokens, string css)
        {
            Assert.Contains("--np-color-base:#F8F7F5", tokens, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("font-family:var(--np-font-family-fira-code)", css, StringComparison.Ordinal);
            Assert.Contains("font-family:var(--np-font-family-vollkorn)", css, StringComparison.Ordinal);
            Assert.Contains("body{--w231-css:1}", css, StringComparison.Ordinal);
            Assert.Contains("--w231-paragraph:1;", css, StringComparison.Ordinal);
        }
    }

    private static (string Token, Dictionary<string, string> Headers) DesignAntiforgery(TestResponse page)
    {
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static value => value!.Split(';')[0]).First(static value => value.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    private static KeyValuePair<string, string>[] DesignFields(string token, string version, (string Name, string Value)[] fields) =>
        [new(TokenField, token), new("_handler", "design"), new("theme", Theme), new("designVersion", version),
            new("designTab", "styles"), .. fields.Select(static field => KeyValuePair.Create(field.Name, field.Value))];

    private static void AssertSaved(TestResponse response)
    {
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(DesignPath, new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath);
    }

    private static JsonElement ReadJson(TestResponse response)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }

    private static string Version(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NetPress.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("从测试输出目录往上没找到 NetPress.slnx，无法定位仓库根。");
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("id=\"np-styles\" href=\"(/_themes/_styles/[^\"]+)\"")]
    private static partial Regex PublishedStylesPattern();
}
