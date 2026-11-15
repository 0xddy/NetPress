using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>为样式手册生成可由当前主题渲染的核心区块样例。</summary>
internal static partial class ThemeStyleBook
{
    private sealed record BookSample(string Type, Block? Root, string Target, bool WithPost = false, int PreviewPage = 1, string? EmptyLabel = null);

    private static readonly string[] TypographySampleTypes =
    [
        "core/heading", "core/paragraph", "core/list", "core/quote", "core/code", "core/details", "core/math",
        "core/preformatted", "core/pullquote", "core/table", "core/verse", "core/navigation-link", "core/post-content", "core/home-link",
    ];

    private static readonly string[] OverviewSampleTypes =
    [
        "core/image", "core/separator", "core/buttons", "core/pullquote", "core/search",
    ];

    /// <summary>构造样例；图片地址由调用方从可信资源中选择。</summary>
    internal static async Task<IReadOnlyDictionary<string, object?>> DataAsync(
        HttpContext http,
        IBlockRegistry registry,
        IStringLocalizer translator,
        IReadOnlyDictionary<string, IReadOnlyList<string>> editable,
        IThemePalette palette,
        ThemeSettingsModel model,
        IReadOnlyList<string> images,
        long? audio,
        string? audioUrl,
        (string? Url, string? Poster) video)
    {
        var samples = new List<(string Type, string Category, Dictionary<string, object?> Sample)>();
        var unavailable = translator["InserterPreview.NoPreviewAvailable"].Value;
        var quotation = Text("Examples.GoodWritingFeelsLikeSomeoneSittingBesideYouTalkingTo");
        var citation = Text("Examples.AWriter");
        Add("core/paragraph", Paragraph("Examples.WriteYourFirstParagraphHereParagraphsAreTheBasicBuilding"));
        Add("core/heading", Heading(3, "Examples.SectionHeading"));
        Add("core/code", Node("core/code", new JsonObject { ["text"] = "p {\n  color: currentColor;\n}" }));
        var list = Node("core/list", null,
            ListItem(translator["Examples.ListTheMainPoints"].Value),
            ListItem(translator["Examples.OneItemPerLine"].Value),
            ListItem(translator["Examples.TheOrderCanBeChanged"].Value));
        Add("core/list", list);
        Add("core/list-item", list, target: "li");
        Add("core/quote", Node("core/quote", new JsonObject { ["citation"] = translator["Examples.AWriter"].Value },
            BlockTree.Paragraph(quotation)));
        Add("core/pullquote", Node("core/pullquote", new JsonObject { ["value"] = quotation, ["citation"] = citation }));
        Add("core/preformatted", Node("core/preformatted", new JsonObject
        {
            ["content"] = $"{Text("Examples.ListTheMainPoints")}\n  {Text("Examples.OneItemPerLine")}",
        }));
        Add("core/verse", Node("core/verse", new JsonObject
        {
            ["content"] = $"{quotation}\n    — {citation}",
        }));
        Add("core/table", Node("core/table", new JsonObject
        {
            ["hasHeader"] = true,
            ["rows"] = new JsonArray(
                Row(Text("Common.Width"), Text("Common.Height")),
                Row("320 px", "180 px"),
                Row("640 px", "360 px")),
        }));
        Add("core/separator", Node("core/separator"));
        Add("core/more", null, boundary: translator["ContentBoundary.ReadMore"].Value);
        Add("core/nextpage", null, boundary: translator["ContentBoundary.PageBreak"].Value);
        var htmlExample = WebUtility.HtmlEncode(translator["ThemeDesign.StyleBookHtmlExample"].Value);
        Add("core/html", Node("core/html", new JsonObject
        {
            ["html"] = $"""<p class="np-style-book__html-example"><span>{htmlExample}</span></p>""",
        }));
        Add("core/search", Node("core/search"));
        Add("core/details", Node("core/details", new JsonObject { ["summary"] = Text("Examples.SectionHeading"), ["showContent"] = true },
            Paragraph("Examples.WriteYourFirstParagraphHereParagraphsAreTheBasicBuilding")));

        // 单个按钮仍放在按钮组里，遵守区块父子关系。
        Add("core/button", Node("core/buttons", null, Button(translator["Examples.TakeAction"].Value)), target: ".np-button");
        Add("core/buttons", Node("core/buttons", null,
            Button(translator["Button.Fill"].Value), Button(translator["Button.Outline"].Value, "outline")));

        var image = images.Count == 0 ? null : images[0];
        Add("core/image", image is null ? null : Image(image));
        Add("core/gallery", images.Count == 0 ? null : Node("core/gallery",
            new JsonObject { ["columns"] = images.Count }, images.Select(Image).ToArray()));
        Add("core/cover", Node("core/cover", new JsonObject
        {
            ["src"] = image,
            ["dimRatio"] = image is null ? 100 : 50,
            ["customOverlayColor"] = "#333333",
        }, Paragraph("Examples.SectionHeading")));
        Add("core/audio", Media("core/audio", audioUrl));
        Add("core/video", Media("core/video", video.Url, video.Poster));

        Add("core/group", Node("core/group", new JsonObject { ["layout"] = new JsonObject { ["type"] = "constrained" } },
            Node("core/heading", new JsonObject { ["text"] = Text("ThemeDesign.Layout"), ["level"] = 3 }),
            Paragraph("Examples.AGroupBringsSeveralBlocksTogetherWithSharedBackgroundSpacing")));
        var columns = Node("core/columns", null,
            Node("core/column", null, Paragraph("Examples.TextInTheLeftColumnYouCanPlaceAnyBlock")),
            Node("core/column", null, Paragraph("Examples.TextInTheRightColumnDisplayedAlongsideTheLeftColumn")));
        Add("core/columns", columns);
        Add("core/column", columns, target: ".np-column");

        var navigation = Node("core/navigation", new JsonObject { ["overlayMenu"] = "never" },
            Link("ThemeDesign.Home", "/"), Link("Common.Search", "/search"));
        Add("core/navigation", navigation);
        Add("core/navigation-link", navigation, target: ".np-navigation-item");
        Add("core/social-links", Node("core/social-links", null,
            Node("core/social-link", new JsonObject { ["service"] = "chain", ["url"] = "/" }),
            Node("core/social-link", new JsonObject { ["service"] = "wordpress", ["url"] = "/" })));

        Add("core/query-pagination", Query(Node("core/query-pagination", null,
            Node("core/query-pagination-numbers"), Node("core/query-pagination-next"))), target: ".np-query-pagination", contextual: true);

        var services = http.RequestServices;
        var cancellationToken = http.RequestAborted;
        var posts = await services.GetRequiredService<IContentStore>().QueryAsync(
            new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], PageSize = 5 }, cancellationToken);
        var post = posts.Items.FirstOrDefault(item => !item.IsProtected);
        var postUrl = post is null ? null : services.GetRequiredService<IPermalinkRouter>().PermalinkFor(post);
        var options = new BlockRenderOptions { Preview = true, ProcessShortcodes = false };
        var postOptions = post is null ? options with { UseTemplateExamples = true } : options with
        {
            UseTemplateExamples = true,
            Context = new Dictionary<string, object?>
            {
                [BlockContextKeys.ContentId] = post.Id,
                [BlockContextKeys.ContentType] = post.Type,
                [BlockContextKeys.ContentRef] = post.Ref,
                [BlockContextKeys.Content] = post,
            },
        };
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var sanitizer = services.GetRequiredService<IBlockSanitizer>();
        var assets = services.GetService<IAssetQueue>();
        var parser = new HtmlParser();
        var additional = WidgetSamples(translator, image, audio, postUrl, audioUrl)
            .Concat(ContentSamples(translator)).Concat(StructureSamples(translator));
        foreach (var sample in additional)
        {
            if (registry.Find(sample.Type) is not { } definition || !editable.ContainsKey(sample.Type))
                continue;
            string? markup = null;
            if (sample.Root is { } root)
            {
                var tree = sanitizer.Sanitize(new BlockTree { Blocks = [root] }, new SanitizeContext(false));
                var sampleOptions = sample.WithPost ? postOptions : options;
                if (sample.Type is "core/site-logo" or "core/site-tagline")
                {
                    sampleOptions = sampleOptions with
                    {
                        Context = new Dictionary<string, object?> { [BlockContextKeys.TemplatePartPreview] = true },
                    };
                }
                if (sample.PreviewPage > 1)
                {
                    sampleOptions = sampleOptions with
                    {
                        Context = new Dictionary<string, object?>(sampleOptions.Context)
                        {
                            [BlockContextKeys.QueryPreviewPage] = sample.PreviewPage,
                        },
                    };
                }
                var rendered = await renderer.RenderDocumentAsync(tree, sampleOptions, cancellationToken);
                using var document = parser.ParseDocument(rendered.Html.Value);
                if (document.QuerySelector(sample.Target) is not null)
                {
                    markup = rendered.Html.Value;
                    foreach (var style in rendered.Styles)
                        assets?.AddInlineStyle(style);
                }
                else if (sample.Type is "core/term-description" or "core/post-terms")
                {
                    var exampleTree = sample.Type == "core/term-description" ? new BlockTree { Blocks = [Node(sample.Type)] } : tree;
                    var example = await renderer.RenderDocumentAsync(exampleTree,
                        options with { UseTemplateExamples = true }, cancellationToken);
                    markup = example.Html.Value;
                    foreach (var style in example.Styles)
                        assets?.AddInlineStyle(style);
                }
            }
            samples.Add((sample.Type, SampleCategory(sample.Type, definition.Category), new Dictionary<string, object?>
            {
                ["type"] = sample.Type,
                ["label"] = translator[definition.Title].Value,
                ["editable"] = true,
                ["markup"] = markup,
                ["target"] = sample.Target,
                ["placeholder"] = markup is null ? sample.EmptyLabel ?? unavailable : null,
            }));
        }

        var typeLabel = translator["ThemeDesignVariations.Typography"].Value;
        var blocksLabel = translator["InserterLibrary.Blocks"].Value;
        var typographySamples = TypographySampleTypes.Join(samples, type => type, sample => sample.Type,
            (type, entry) => type == "core/heading" ? HeadingSpecimen(entry.Sample) : entry.Sample,
            StringComparer.Ordinal).ToArray();
        var overviewSamples = OverviewSampleTypes.Join(samples, type => type, sample => sample.Type,
            (_, entry) => entry.Sample, StringComparer.Ordinal).ToArray();
        var typographySpecimen = new BlockTree
        {
            Blocks =
            [
                Node("core/heading", new JsonObject
                {
                    ["text"] = WebUtility.HtmlEncode("AaBbCcDdEeFfGgHhIiJjKkLlMmNnOoPpQqRrSsTtUuVvWwXxYyZz0123456789X{(…)},.- ‹ ›?!*&:/A@HELFO™©"),
                    ["level"] = 1,
                }),
                Paragraph("Examples.WriteYourFirstParagraphHereParagraphsAreTheBasicBuilding"),
                Paragraph("Examples.AGroupBringsSeveralBlocksTogetherWithSharedBackgroundSpacing"),
            ],
        };
        var blockCategories = samples.GroupBy(sample => sample.Category, StringComparer.Ordinal)
            .OrderBy(category => CategoryOrder(category.Key))
            .ThenBy(category => category.Key, StringComparer.Ordinal)
            .Select(category => new Dictionary<string, object?>
            {
                ["slug"] = category.Key,
                ["label"] = CategoryLabel(category.Key),
                ["samples"] = category.Select(sample => sample.Sample).ToArray(),
            }).ToArray();
        var themeColors = new HashSet<string>(StringComparer.Ordinal);
        CollectColors(model.Parent?.Settings, themeColors);
        CollectColors(model.Theme.Settings, themeColors);
        return new Dictionary<string, object?>
        {
            ["title"] = translator["ThemeDesign.StyleBook"].Value,
            ["overviewLabel"] = translator["ThemeDesign.StyleBookOverview"].Value,
            ["blocksLabel"] = blocksLabel,
            ["categories"] = blockCategories,
            ["sampleGroups"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["kind"] = "overview-blocks",
                    ["categories"] = new[] { new Dictionary<string, object?> { ["samples"] = overviewSamples } },
                },
                new Dictionary<string, object?>
                {
                    ["kind"] = "typography-samples",
                    ["categories"] = new[] { new Dictionary<string, object?> { ["samples"] = typographySamples } },
                },
                new Dictionary<string, object?>
                {
                    ["kind"] = "blocks",
                    ["categories"] = blockCategories,
                },
            },
            ["colors"] = palette.Colors.Where(color => themeColors.Contains(color.Slug) ||
                color.Slug.StartsWith(ThemeSettingsService.CustomPalettePrefix, StringComparison.Ordinal)).Select(color => new Dictionary<string, object?>
                {
                    ["slug"] = color.Slug,
                    ["label"] = translator[color.Name].Value,
                }).ToArray(),
            ["colorLabel"] = translator["ThemeDesignVariations.Colors"].Value,
            ["colorsTitle"] = translator["SiteEditor.StyleColors"].Value,
            ["noColorsLabel"] = translator["ColorControl.TheThemeHasNoColorPalette"].Value,
            ["typeLabel"] = typeLabel,
            ["typographySpecimen"] = typographySpecimen.ToJson(),
        };

        void Add(string type, Block? block, string? target = null, bool contextual = false, string? boundary = null)
        {
            var tree = block is null ? BlockTree.Empty : new BlockTree { Blocks = [block] };
            if (registry.Find(type) is not { } definition || tree.Flatten().Any(node => registry.Find(node.Type) is null))
                return;

            samples.Add((type, SampleCategory(type, definition.Category), new Dictionary<string, object?>
            {
                ["type"] = type,
                ["label"] = translator[definition.Title].Value,
                ["editable"] = editable.TryGetValue(type, out var properties) && properties.Count > 0,
                ["tree"] = tree.ToJson(),
                ["target"] = target,
                ["contextual"] = contextual,
                ["boundary"] = boundary,
                ["placeholder"] = (block is null && boundary is null) || contextual ? unavailable : null,
            }));
        }

        Dictionary<string, object?> HeadingSpecimen(Dictionary<string, object?> sample) => new(sample)
        {
            ["label"] = translator["Toolsdialog.Headings"].Value,
            ["tree"] = new BlockTree
            {
                Blocks = Enumerable.Range(1, 6).Select(level => Heading(level, $"Editor.HeadingLevel{level}")).ToArray(),
            }.ToJson(),
        };

        string CategoryLabel(string category) => category switch
        {
            BlockCategories.Text => translator["Catalog.Text"].Value,
            BlockCategories.Media => translator["InserterLibrary.Media"].Value,
            BlockCategories.Design => translator["Catalog.Design"].Value,
            BlockCategories.Widgets => translator["Catalog.Widgets"].Value,
            BlockCategories.Theme => translator["Catalog.Themes"].Value,
            BlockCategories.Embed => translator["Embed.Embed"].Value,
            "site-identity" => translator["ThemeDesign.StyleBookSiteIdentity"].Value,
            "posts" => translator["Linkoptions.Posts"].Value,
            "comments" => translator["ThemeDesign.StyleBookComments"].Value,
            _ => category,
        };

        string Text(string key) => WebUtility.HtmlEncode(translator[key].Value);
        Block Paragraph(string key) => BlockTree.Paragraph(Text(key));
        Block Heading(int level, string key) => Node("core/heading", new JsonObject { ["text"] = Text(key), ["level"] = level });
        Block Link(string key, string url) => Node("core/navigation-link", new JsonObject { ["label"] = Text(key), ["url"] = url });
    }

    private static string SampleCategory(string type, string category) => type switch
    {
        "core/site-logo" or "core/site-title" or "core/site-tagline" => "site-identity",
        "core/navigation" or "core/avatar" or "core/post-time-to-read" => BlockCategories.Design,
        "core/post-title" or "core/post-excerpt" or "core/post-author" or "core/post-author-name" or "core/post-author-biography" or
        "core/post-date" or "core/post-terms" or "core/term-description" or "core/query-title" or "core/query-no-results" or
        "core/query-pagination" or "core/query-total" => "posts",
        "core/comments" or "core/comments-title" or "core/comments-pagination" or "core/comments-pagination-numbers" or
        "core/comments-pagination-next" or "core/comments-pagination-previous" or "core/comment-author-name" or "core/comment-content" or
        "core/comment-date" or "core/comment-edit-link" or "core/comment-reply-link" or "core/comment-template" or
        "core/post-comments-count" or "core/post-comments-link" or "core/post-comments-form" => "comments",
        "core/post-featured-image" => BlockCategories.Media,
        "core/html" => BlockCategories.Widgets,
        _ => category,
    };

    // 与原版手册顺序一致，仍可从目录进入本站已有的其余样例。
    private static int CategoryOrder(string category) => category switch
    {
        "site-identity" => 0,
        BlockCategories.Design => 1,
        "posts" => 2,
        "comments" => 3,
        BlockCategories.Media => 4,
        BlockCategories.Widgets => 5,
        BlockCategories.Embed => 6,
        BlockCategories.Text => 7,
        BlockCategories.Theme => 8,
        _ => 9,
    };

    private static void CollectColors(JsonElement? settings, HashSet<string> slugs)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("color", out var color)
            || color.ValueKind != JsonValueKind.Object || !color.TryGetProperty("palette", out var palette) || palette.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in palette.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String
                && slug.GetString() is { Length: > 0 } name)
            {
                slugs.Add(name);
            }
        }
    }

    private static Block Query(Block child) => Node("core/query", new JsonObject { ["perPage"] = 1 }, child);

    private static JsonObject Row(string first, string second) => new() { ["cells"] = new JsonArray(first, second) };

    private static Block Image(string source) => Node("core/image", new JsonObject { ["src"] = source, ["isDecorative"] = true });

    private static Block? Media(string type, string? url, string? poster = null)
    {
        if (string.IsNullOrEmpty(url))
            return null;
        var attrs = new JsonObject { ["src"] = url, ["preload"] = "none" };
        if (poster is not null)
            attrs["poster"] = poster;
        return Node(type, attrs);
    }

    private static Block ListItem(string text) => Node("core/list-item", new JsonObject { ["text"] = WebUtility.HtmlEncode(text) });

    private static Block Button(string text, string? style = null)
    {
        var attrs = new JsonObject { ["tagName"] = "button", ["text"] = WebUtility.HtmlEncode(text) };
        if (style is not null)
            attrs["style"] = style;
        return Node("core/button", attrs);
    }

    private static Block Node(string type, JsonObject? attrs = null, params Block[] children)
    {
        if (attrs is null)
            return new Block { Type = type, Children = children };

        using var json = JsonDocument.Parse(attrs.ToJsonString());
        return new Block { Type = type, Attrs = json.RootElement.Clone(), Children = children };
    }
}
