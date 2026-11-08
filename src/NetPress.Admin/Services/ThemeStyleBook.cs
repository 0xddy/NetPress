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
    private sealed record BookSample(string Type, Block? Root, string Target, bool WithPost = false, int PreviewPage = 1);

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
        long? video,
        string? audioUrl)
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
        Add("core/audio", Media("core/audio", audio));
        Add("core/video", Media("core/video", video));

        Add("core/group", Node("core/group", new JsonObject { ["layout"] = new JsonObject { ["type"] = "constrained" } },
            Node("core/heading", new JsonObject { ["text"] = Text("ThemeDesign.Layout"), ["level"] = 3 }),
            Paragraph("Examples.AGroupBringsSeveralBlocksTogetherWithSharedBackgroundSpacing")));
        var columns = Node("core/columns", null,
            Node("core/column", null, Paragraph("Examples.TextInTheLeftColumnYouCanPlaceAnyBlock")),
            Node("core/column", null, Paragraph("Examples.TextInTheRightColumnDisplayedAlongsideTheLeftColumn")));
        Add("core/columns", columns);
        Add("core/column", columns, target: ".np-column");

        Add("core/site-title", Node("core/site-title", new JsonObject { ["level"] = 3 }), contextual: true);
        Add("core/site-tagline", Node("core/site-tagline"), contextual: true);
        var navigation = Node("core/navigation", new JsonObject { ["overlayMenu"] = "never" },
            Link("ThemeDesign.Home", "/"), Link("Common.Search", "/search"));
        Add("core/navigation", navigation);
        Add("core/navigation-link", navigation, target: ".np-navigation-item");
        Add("core/social-links", Node("core/social-links", null,
            Node("core/social-link", new JsonObject { ["service"] = "chain", ["url"] = "/" }),
            Node("core/social-link", new JsonObject { ["service"] = "wordpress", ["url"] = "/" })));

        AddPost("core/post-title", ".np-post-title", new JsonObject { ["level"] = 3, ["isLink"] = true });
        AddPost("core/post-date", ".np-post-date");
        AddPost("core/post-excerpt", ".np-post-excerpt");
        AddPost("core/post-featured-image", ".np-post-featured-image", new JsonObject { ["size"] = "medium" });
        AddPost("core/read-more", ".np-block-read-more");
        Add("core/query-pagination", Query(Node("core/query-pagination", null,
            Node("core/query-pagination-numbers"), Node("core/query-pagination-next"))), target: ".np-query-pagination", contextual: true);

        var services = http.RequestServices;
        var cancellationToken = http.RequestAborted;
        var posts = await services.GetRequiredService<IContentStore>().QueryAsync(
            new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], PageSize = 5 }, cancellationToken);
        var post = posts.Items.FirstOrDefault(item => !item.IsProtected);
        var postUrl = post is null ? null : services.GetRequiredService<IPermalinkRouter>().PermalinkFor(post);
        var options = new BlockRenderOptions { Preview = true, ProcessShortcodes = false };
        var postOptions = post is null ? options : options with
        {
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
            }
            samples.Add((sample.Type, definition.Category, new Dictionary<string, object?>
            {
                ["type"] = sample.Type,
                ["label"] = translator[definition.Title].Value,
                ["editable"] = true,
                ["markup"] = markup,
                ["target"] = sample.Target,
                ["placeholder"] = markup is null ? unavailable : null,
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
                    ["label"] = blocksLabel,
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

        void Add(string type, Block? block, string? target = null, bool contextual = false)
        {
            var tree = block is null ? BlockTree.Empty : new BlockTree { Blocks = [block] };
            if (registry.Find(type) is not { } definition || tree.Flatten().Any(node => registry.Find(node.Type) is null))
                return;

            samples.Add((type, definition.Category, new Dictionary<string, object?>
            {
                ["type"] = type,
                ["label"] = translator[definition.Title].Value,
                ["editable"] = editable.TryGetValue(type, out var properties) && properties.Count > 0,
                ["tree"] = tree.ToJson(),
                ["target"] = target,
                ["contextual"] = contextual,
                ["placeholder"] = block is null || contextual ? unavailable : null,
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
            _ => category,
        };

        void AddPost(string type, string target, JsonObject? attrs = null) =>
            Add(type, Query(Node("core/post-template", null, Node(type, attrs))), target, contextual: true);

        string Text(string key) => WebUtility.HtmlEncode(translator[key].Value);
        Block Paragraph(string key) => BlockTree.Paragraph(Text(key));
        Block Heading(int level, string key) => Node("core/heading", new JsonObject { ["text"] = Text(key), ["level"] = level });
        Block Link(string key, string url) => Node("core/navigation-link", new JsonObject { ["label"] = Text(key), ["url"] = url });
    }

    // 与编辑器插入器保持一致；其他分类按名称排在核心分类后面。
    private static int CategoryOrder(string category) => category switch
    {
        BlockCategories.Text => 0,
        BlockCategories.Media => 1,
        BlockCategories.Design => 2,
        BlockCategories.Widgets => 3,
        BlockCategories.Theme => 4,
        BlockCategories.Embed => 5,
        _ => 6,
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

    private static Block? Media(string type, long? media) => media is { } id
        ? Node(type, new JsonObject { ["media"] = id, ["preload"] = "none" }) : null;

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
