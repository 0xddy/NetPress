using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;

namespace NetPress.Admin.Services;

internal static partial class ThemeStyleBook
{
    /// <summary>生成小工具和补充媒体、文本区块的样例；动态数据由当前站点的区块渲染器读取。</summary>
    private static IEnumerable<BookSample> WidgetSamples(IStringLocalizer translator, string? image, long? audio, string? postUrl, string? audioUrl)
    {
        yield return new("core/archives", Node("core/archives"), ".np-block-archives");
        yield return new("core/calendar", Node("core/calendar"), ".np-block-calendar", WithPost: true);
        yield return new("core/categories", Node("core/categories", new JsonObject { ["showEmpty"] = true }), ".np-block-categories");
        yield return new("core/latest-comments", Node("core/latest-comments", new JsonObject
        {
            ["commentsToShow"] = 3,
            ["displayAvatar"] = false,
        }), ".np-block-latest-comments");
        yield return new("core/latest-posts", Node("core/latest-posts", new JsonObject
        {
            ["postsToShow"] = 3,
            ["displayPostDate"] = true,
        }), ".np-block-latest-posts", EmptyLabel: translator["LatestPosts.NoPosts"].Value);
        yield return new("core/page-list", Node("core/page-list"), ".np-page-list", EmptyLabel: translator["PageList.Empty"].Value);
        // 未配置订阅地址时，渲染器输出自己的错误态，订阅读取器在访问网络前拒绝空地址。
        yield return new("core/rss", Node("core/rss"), ".np-block-rss");
        yield return new("core/tag-cloud", Node("core/tag-cloud", new JsonObject { ["numberOfTags"] = 12 }), ".np-block-tag-cloud");

        yield return new("core/embed", string.IsNullOrWhiteSpace(postUrl) ? null : Node("core/embed", new JsonObject
        {
            ["url"] = postUrl,
        }), ".np-embed, p");

        var fileUrl = image ?? audioUrl;
        yield return new("core/file", fileUrl is null ? null : Node("core/file", new JsonObject
        {
            ["href"] = fileUrl,
            ["fileName"] = Text(image is null ? "Audio.Title" : "Image.Image"),
            ["downloadButtonText"] = Text("FileBlock.Download"),
            ["displayPreview"] = false,
        }), ".wp-block-file");
        yield return new("core/math", Node("core/math", new JsonObject
        {
            ["latex"] = "a^2 + b^2 = c^2",
            ["mathML"] = "<msup><mi>a</mi><mn>2</mn></msup><mo>+</mo><msup><mi>b</mi><mn>2</mn></msup><mo>=</mo><msup><mi>c</mi><mn>2</mn></msup>",
        }), ".np-block-math");
        yield return new("core/media-text", image is null ? null : Node("core/media-text", new JsonObject
        {
            ["mediaType"] = "image",
            ["mediaUrl"] = image,
        }, BlockTree.Paragraph(Text("Examples.WriteYourFirstParagraphHereParagraphsAreTheBasicBuilding"))), ".np-media-text");
        yield return new("core/playlist", audio is > 0 && !string.IsNullOrWhiteSpace(audioUrl)
            ? Node("core/playlist", null, Node("core/playlist-track", new JsonObject
            {
                ["media"] = audio.Value,
                ["src"] = audioUrl,
                ["title"] = translator["Audio.Title"].Value,
            })) : null, ".np-playlist");

        const string noteId = "45ebac68-3821-4d99-9776-95147b595bdc";
        // 清洗器根据正文引用重排脚注，引用与注释必须同属一棵树。
        yield return new("core/footnotes", Node("core/group", null,
            BlockTree.Paragraph(Text("Examples.SectionHeading") + BlockFootnotes.Reference(noteId, 1)),
            Node("core/footnotes", new JsonObject
            {
                ["notes"] = new JsonArray(new JsonObject { ["id"] = noteId, ["content"] = Text("Examples.ListTheMainPoints") }),
            })), ".np-block-footnotes");
        yield return new("core/icon", Node("core/icon", new JsonObject { ["icon"] = "core/info", ["width"] = "48px" }), ".np-block-icon");

        string Text(string key) => WebUtility.HtmlEncode(translator[key].Value);
    }
}
