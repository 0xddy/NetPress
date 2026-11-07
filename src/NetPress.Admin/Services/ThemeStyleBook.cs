using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>为样式手册生成可由当前主题渲染的核心区块样例。</summary>
internal static class ThemeStyleBook
{
    /// <summary>构造样例；图片地址由调用方从可信资源中选择。</summary>
    internal static IReadOnlyDictionary<string, object?> Data(
        IBlockRegistry registry,
        IStringLocalizer translator,
        IReadOnlyDictionary<string, IReadOnlyList<string>> editable,
        IThemePalette palette,
        string? imageUrl)
    {
        var samples = new List<Dictionary<string, object?>>();
        Add("core/paragraph", BlockTree.Paragraph(WebUtility.HtmlEncode(
            translator["Examples.WriteYourFirstParagraphHereParagraphsAreTheBasicBuilding"].Value)));
        Add("core/heading", Node("core/heading", new JsonObject
        {
            ["text"] = WebUtility.HtmlEncode(translator["Examples.SectionHeading"].Value),
            ["level"] = 3,
        }));
        Add("core/code", Node("core/code", new JsonObject { ["text"] = "p {\n  color: currentColor;\n}" }));
        Add("core/list", Node("core/list", null,
            ListItem(translator["Examples.ListTheMainPoints"].Value),
            ListItem(translator["Examples.OneItemPerLine"].Value),
            ListItem(translator["Examples.TheOrderCanBeChanged"].Value)));
        Add("core/quote", Node("core/quote", new JsonObject { ["citation"] = translator["Examples.AWriter"].Value },
            BlockTree.Paragraph(WebUtility.HtmlEncode(translator["Examples.GoodWritingFeelsLikeSomeoneSittingBesideYouTalkingTo"].Value))));
        Add("core/separator", Node("core/separator"));

        // 单个按钮仍放在按钮组里，遵守区块父子关系。
        Add("core/button", Node("core/buttons", null, Button(translator["Examples.TakeAction"].Value)));
        Add("core/buttons", Node("core/buttons", null,
            Button(translator["Button.Fill"].Value), Button(translator["Button.Outline"].Value, "outline")));

        if (!string.IsNullOrWhiteSpace(imageUrl))
        {
            Add("core/image", Node("core/image", new JsonObject { ["src"] = imageUrl, ["isDecorative"] = true }));
        }
        else
        {
            Add("core/image", null, translator["InserterPreview.NoPreviewAvailable"].Value);
        }

        Add("core/group", Node("core/group", new JsonObject { ["layout"] = new JsonObject { ["type"] = "constrained" } },
            Node("core/heading", new JsonObject { ["text"] = WebUtility.HtmlEncode(translator["ThemeDesign.Layout"].Value), ["level"] = 3 }),
            BlockTree.Paragraph(WebUtility.HtmlEncode(translator["Examples.AGroupBringsSeveralBlocksTogetherWithSharedBackgroundSpacing"].Value))));

        return new Dictionary<string, object?>
        {
            ["title"] = translator["ThemeDesign.StyleBook"].Value,
            ["samples"] = samples,
            ["colors"] = palette.Colors.Select(color => new Dictionary<string, object?>
            {
                ["slug"] = color.Slug,
                ["label"] = translator[color.Name].Value,
            }).ToArray(),
            ["colorLabel"] = translator["ThemeDesignVariations.Colors"].Value,
            ["typeLabel"] = translator["ThemeDesignVariations.Typography"].Value,
        };

        void Add(string type, Block? block, string? placeholder = null)
        {
            var tree = block is null ? BlockTree.Empty : new BlockTree { Blocks = [block] };
            if (registry.Find(type) is not { } definition || tree.Flatten().Any(node => registry.Find(node.Type) is null))
                return;

            samples.Add(new Dictionary<string, object?>
            {
                ["type"] = type,
                ["label"] = translator[definition.Title].Value,
                ["editable"] = editable.TryGetValue(type, out var properties) && properties.Count > 0,
                ["tree"] = tree.ToJson(),
                ["placeholder"] = placeholder,
            });
        }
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
