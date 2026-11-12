using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;
using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>HTML 转区块树时的回调。</summary>
public sealed record HtmlConvertOptions
{
    /// <summary>缺省：地址与媒体 ID 都原样。</summary>
    public static HtmlConvertOptions Default { get; } = new();

    /// <summary>改写图片 / 视频 / 链接地址（导入时把原站的附件地址换成本站的）；<see langword="null"/> 不改。</summary>
    public Func<string, string>? RewriteUrl { get; init; }

    /// <summary>把原站的附件 ID（<c>wp-image-123</c>、注释块里的 <c>id</c>）换成本站媒体 ID；换不出来给 <see langword="null"/>。</summary>
    public Func<long, long?>? MapMediaId { get; init; }

    /// <summary>把原站的内容 ID（同步样板 <c>wp:block</c> 的 <c>ref</c>）换成本站的；换不出来给 <see langword="null"/>（引用丢掉）。<see langword="null"/> 不换。</summary>
    public Func<long, long?>? MapContentId { get; init; }

    /// <summary>按原生分类法名和原站术语 ID 映射动态区块的筛选项；空表示保留 ID。</summary>
    public Func<string, long, long?>? MapTermId { get; init; }

    /// <summary>按原站用户 ID 映射作者筛选；空表示保留 ID。</summary>
    public Func<long, long?>? MapAuthorId { get; init; }

    /// <summary>WXR 在所有内容登记后再回填查询内容引用；普通转换仍立即使用映射回调。</summary>
    internal bool DeferQueryContentReferences { get; init; }

    /// <summary>样板和剪贴板保留作者明确登记的空段落。</summary>
    internal bool PreserveEmptyParagraphs { get; init; }

    /// <summary>剪贴板保留序列化区块周围的经典正文。</summary>
    internal bool PreserveFreeform { get; init; }
}

/// <summary>
/// 把 WordPress 正文转成 NetPress 的区块树。两种输入：带 <c>&lt;!-- wp:xxx --&gt;</c> 注释的 Gutenberg 内容按区块名一一对应（18 的核心区块能对上的对上，
/// 对不上的留成 HTML 区块或分组）；经典内容（没有注释）照 wpautop 分段，段落 / 标题 / 列表 / 引用 / 代码 / 图片 / 表格 / 分隔线 / 视频 / 嵌入各成区块，
/// <c>[caption]</c> / <c>[gallery]</c> / <c>[embed]</c> 三个常见短代码也认。富文本属性不在这里清洗——内容存储保存时按白名单清洗。
/// 任何一步出错都不抛：整段退成一个经典区块（<c>core/freeform</c>），内容不丢。
/// </summary>
public sealed partial class HtmlBlockConverter : IWordPressBlockReader
{
    BlockTree IWordPressBlockReader.Read(string markup) => Convert(markup);
    BlockTree IWordPressBlockReader.ReadClipboard(string markup) =>
        Convert(markup, new HtmlConvertOptions { PreserveEmptyParagraphs = true, PreserveFreeform = true });

    /// <summary>按钮组仅保存两个轴的安全间距；旧版 WordPress 标量同时作用于两轴。</summary>
    internal static JsonObject? ButtonGap(JsonNode? source)
    {
        var result = new JsonObject();
        foreach (var axis in new[] { "top", "left" })
        {
            var value = source is JsonObject record ? record[axis] : source;
            if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && text.Length <= 128 && ButtonGapValue().IsMatch(text))
                result[axis] = text;
        }
        return result.Count == 0 ? null : result;
    }

    [GeneratedRegex(@"\A(?:var:preset\|spacing\|[a-z0-9][a-z0-9-]*|0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex ButtonGapValue();

    private static readonly HashSet<string> InlineTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "b", "bdo", "strong", "i", "em", "u", "s", "del", "ins", "code", "kbd", "samp", "var", "mark", "sub", "sup", "br", "span", "small", "q", "cite", "wbr", "time", "img", "font", "big", "tt", "label",
    };

    private static readonly HashSet<string> EmbedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com", "www.youtube.com", "youtu.be", "vimeo.com", "player.vimeo.com", "www.bilibili.com", "bilibili.com", "b23.tv", "www.youku.com", "v.qq.com", "soundcloud.com", "open.spotify.com",
    };

    private readonly HtmlParser _parser = new();
    private static readonly string[] AudioSources = ["src", "mp3", "m4a", "ogg", "wav", "wma"];

    /// <summary>转换。</summary>
    /// <param name="html">WordPress 的 <c>post_content</c>。</param>
    /// <param name="options">回调。</param>
    /// <returns>区块树；空白给空树。</returns>
    public BlockTree Convert(string html, HtmlConvertOptions? options = null) => Convert(html, options, null);

    internal BlockTree Convert(string html, HtmlConvertOptions? options, Action<Block, string, string?>? capture)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return BlockTree.Empty;
        }

        options ??= HtmlConvertOptions.Default;
        var source = html.Replace("\r\n", "\n", StringComparison.Ordinal);
        try
        {
            var blocks = source.Contains("<!-- wp:", StringComparison.Ordinal) ? ConvertGutenberg(source, options, capture) : ConvertClassic(source, options);
            var tree = blocks.Count == 0 ? BlockTree.Empty : new BlockTree { Blocks = blocks };
            if (options.MapMediaId is not null || options.RewriteUrl is not null)
                RemapBackgroundImages(tree, options.MapMediaId, options.RewriteUrl);
            return tree;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new BlockTree { Blocks = [Make("core/freeform", Attrs(("html", source)))] };
        }
    }

    /// <summary>映射基础与设备背景的媒体标识，并为未经平面字段转换的设备背景改写有效 URL。</summary>
    internal static void RemapBackgroundImages(BlockTree tree, Func<long, long?>? map, Func<string, string>? rewriteViewportUrl = null)
    {
        foreach (var block in tree.Flatten())
        {
            if (!block.Type.StartsWith("core/", StringComparison.Ordinal) || block.Attrs is not { ValueKind: JsonValueKind.Object } raw ||
                !raw.TryGetProperty("backgroundImage", out _) && !raw.TryGetProperty("viewportStyles", out _))
            {
                continue;
            }

            var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
            var changed = Remap(attrs["backgroundImage"]);
            if (attrs["viewportStyles"] is JsonObject styles)
            {
                foreach (var (name, value) in styles)
                {
                    if (value is not JsonObject style)
                        continue;
                    changed |= RemapViewport(style);
                    if (name is "@mobile" or "@tablet")
                    {
                        foreach (var (state, nested) in style)
                        {
                            if (state is ":hover" or ":focus" or ":focus-visible" or ":active" && nested is JsonObject pseudo)
                                changed |= RemapViewport(pseudo);
                        }
                    }
                }
            }
            if (changed)
                block.Attrs = JsonSerializer.SerializeToElement(attrs);
        }

        bool Remap(JsonNode? candidate)
        {
            if (map is null || candidate is not JsonObject image || image["id"] is not JsonValue id || !id.TryGetValue<long>(out var source) || source <= 0)
                return false;
            var target = map(source);
            if (target == source)
                return false;
            if (target is > 0)
                image["id"] = target.Value;
            else
                image.Remove("id");
            return true;
        }

        bool RemapViewport(JsonObject style)
        {
            if ((style["background"] as JsonObject)?["backgroundImage"] is not JsonObject image)
                return false;
            var changed = Remap(image);
            if (rewriteViewportUrl is not null && image["url"] is JsonValue source &&
                source.TryGetValue<string>(out var url) && url is not null && InlineImage.IsSafeSource(url))
            {
                var rewritten = rewriteViewportUrl(url);
                if (rewritten != url && InlineImage.IsSafeSource(rewritten))
                {
                    image["url"] = rewritten;
                    changed = true;
                }
            }
            return changed;
        }
    }

    // ---------- Gutenberg 注释块 ----------

    /// <summary>一个还没合上的注释块。</summary>
    private sealed class Frame(string name, string? attributes, int start)
    {
        public string Name { get; } = name;

        public string? AttributeMarkup { get; } = attributes;

        public JsonObject? Attributes { get; } = ParseAttributes(attributes);

        public int Start { get; } = start;

        public List<StringBuilder> Parts { get; } = [new()];
        public string Inner => string.Concat(Parts.Select(static part => part.ToString()));

        public List<Block> Children { get; } = [];

        /// <summary>内层出现过的注释块（容器）。</summary>
        public List<Frame> ChildFrames { get; } = [];

        private static JsonObject? ParseAttributes(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(json) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    private List<Block> ConvertGutenberg(string source, HtmlConvertOptions options, Action<Block, string, string?>? capture)
    {
        var root = new List<Block>();
        var stack = new Stack<Frame>();
        var position = 0;
        foreach (Match match in DelimiterPattern().Matches(source))
        {
            var text = source[position..match.Index];
            AppendText(stack, root, text, options);
            position = match.Index + match.Length;

            var closer = match.Groups["closer"].Success;
            var name = (match.Groups["ns"].Success ? match.Groups["ns"].Value : "core/") + match.Groups["name"].Value;
            var isVoid = match.Groups["void"].Success;
            if (closer)
            {
                if (stack.Count == 0)
                {
                    continue;
                }

                var frame = stack.Pop();
                Emit(frame, source[frame.Start..position], stack, root, options, capture);
                continue;
            }

            var opened = new Frame(name, match.Groups["attrs"].Success ? match.Groups["attrs"].Value : null, match.Index);
            if (isVoid)
            {
                Emit(opened, match.Value, stack, root, options, capture);
                continue;
            }

            stack.Push(opened);
        }

        AppendText(stack, root, source[position..], options);
        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            Emit(frame, source[frame.Start..], stack, root, options, capture);
        }

        return root;
    }

    /// <summary>注释块之间的文字：在容器里是包装 HTML（留给容器用），在最外层是经典内容（按经典规则转）。</summary>
    private void AppendText(Stack<Frame> stack, List<Block> root, string text, HtmlConvertOptions options)
    {
        if (stack.Count > 0)
        {
            stack.Peek().Parts[^1].Append(text);
        }
        else if (!string.IsNullOrWhiteSpace(text))
        {
            if (!options.PreserveFreeform)
            {
                root.AddRange(ConvertClassic(text, options));
                return;
            }

            var body = Body(text);
            foreach (var meta in body.QuerySelectorAll("meta"))
                meta.Remove();
            if (body.Children.Length > 0 || !string.IsNullOrWhiteSpace(body.TextContent))
                root.Add(Make("core/freeform", Attrs(("html", body.InnerHtml.Trim()))));
        }
    }

    private void Emit(Frame frame, string outer, Stack<Frame> stack, List<Block> root, HtmlConvertOptions options, Action<Block, string, string?>? capture)
    {
        var blocks = MapFrame(frame, outer, options);
        // 统一入口覆盖叶子和嵌套容器；未知块的降级结果不继承外来布局属性。
        foreach (var block in blocks)
        {
            if (block.Type == frame.Name || frame.Name == "core/block" && block.Type == PatternContent.RefBlock)
            {
                GridSpanTransfer.Import(block, frame.Attributes);
                ViewportStyleTransfer.Import(block, frame.Attributes);
                BindingTransfer.Import(block, frame.Attributes);
            }
        }
        if (stack.Count > 0)
        {
            var parent = stack.Peek();
            // 图片无图注转换为封面时，WordPress 仍保存一个空段落作为盖字编辑入口。
            if (parent.Name == "core/cover" && frame.Name == "core/paragraph" && blocks.Count == 0)
            {
                blocks.Add(Make("core/paragraph", TextBlockTransfer.Import(frame.Attributes, Body(frame.Inner).QuerySelector("p"), "", heading: false)));
                GridSpanTransfer.Import(blocks[0], frame.Attributes);
                ViewportStyleTransfer.Import(blocks[0], frame.Attributes);
            }
            parent.Children.AddRange(blocks);
            foreach (var _ in blocks)
                parent.Parts.Add(new StringBuilder());
            parent.ChildFrames.Add(frame);
        }
        else
        {
            root.AddRange(blocks);
        }
        if (capture is not null && blocks.Count == 1)
            capture(blocks[0], outer, ContainerMarkup(frame));
    }

    // 仅这些容器的直属子块连续排列，前后包装可独立于子块比对。
    private static string? ContainerMarkup(Frame frame)
    {
        if (frame.Name is not ("core/group" or "core/columns" or "core/column" or "core/buttons") ||
            frame.Parts.Count < 2 || frame.ChildFrames.Count != frame.Children.Count ||
            frame.Parts.Skip(1).Take(frame.Parts.Count - 2).Any(static part => !string.IsNullOrWhiteSpace(part.ToString())))
        {
            return null;
        }

        return string.Join('\0', frame.Name, frame.AttributeMarkup?.Trim(), frame.Parts[0].ToString().Trim(), frame.Parts[^1].ToString().Trim());
    }

    /// <summary>一个注释块 → 零到多个区块。</summary>
    private List<Block> MapFrame(Frame frame, string outer, HtmlConvertOptions options)
    {
        var attrs = frame.Attributes;
        if (WordPressFallback.IsPluginType(frame.Name))
        {
            var saved = attrs?.DeepClone().AsObject() ?? new JsonObject();
            saved[WordPressFallback.Attribute] = new JsonArray(frame.Parts.Select(static part => JsonValue.Create(part.ToString())).ToArray());
            return [Make(frame.Name, saved, frame.Children)];
        }
        if (CommentsBlockTransfer.Matches(frame.Name))
            return [Make(frame.Name == "core/post-comments" ? "core/comments" : frame.Name, CommentsBlockTransfer.Import(frame.Name, attrs), frame.Children)];
        if (SocialLinksTransfer.Matches(frame.Name))
            return [Make(frame.Name, SocialLinksTransfer.Import(attrs), frame.Children)];
        if (AudioPlaylistTransfer.Matches(frame.Name))
            return [Make(frame.Name, AudioPlaylistTransfer.Import(frame.Name, attrs, Body(frame.Inner), options), frame.Children)];
        var inner = frame.Inner;
        var body = Body(inner);
        if (FiniteTransfer.Matches(frame.Name))
            return [FiniteTransfer.ImportBlock(frame.Name, attrs, body.FirstElementChild, options, frame.Children)];
        if (frame.Name == "core/file")
            return [FileTransfer.Import(attrs, body.FirstElementChild, options)];
        switch (frame.Name)
        {
            case "core/page-list":
                return [Make(frame.Name, PageListTransfer.Import(attrs))];

            case "core/navigation-overlay-close":
                return [Make(frame.Name, Attrs(("displayMode", QuoteTransfer.Text(attrs, "displayMode")), ("text", QuoteTransfer.Text(attrs, "text")),
                    ("className", QuoteTransfer.Text(attrs, "className")), ("anchor", QuoteTransfer.Text(attrs, "anchor"))))];

            case "core/navigation":
            case "core/navigation-link":
            case "core/navigation-submenu":
                return [Make(frame.Name, NavigationTransfer.Import(frame.Name, attrs, options), frame.Children)];

            case "core/home-link":
                return [Make(frame.Name, NavigationTransfer.Import(frame.Name, attrs, options))];

            case "core/site-title":
            case "core/site-tagline":
            case "core/site-logo":
                return [Make(frame.Name, SiteIdentityTransfer.Import(frame.Name, attrs, body.QuerySelector("h1,h2,h3,h4,h5,h6,p")))];

            case "core/post-date":
                return [Make(frame.Name, PostDateTransfer.Import(attrs))];

            case "core/footnotes":
                return [Make("core/footnotes", new JsonObject { ["notes"] = new JsonArray() })];
            case "core/paragraph":
            {
                var p = body.QuerySelector("p");
                var text = (p?.InnerHtml ?? inner).Trim();
                return text.Length == 0 && !options.PreserveEmptyParagraphs && BindingTransfer.Declarations(attrs) is not { Count: > 0 }
                    ? [] : [Make("core/paragraph", TextBlockTransfer.Import(attrs, p, RewriteInline(text, options), heading: false))];
            }

            case "core/heading":
            {
                var h = body.QuerySelector("h1,h2,h3,h4,h5,h6");
                var level = Int(attrs, "level") ?? (h is not null && h.LocalName.Length == 2 ? h.LocalName[1] - '0' : 2);
                var text = (h?.InnerHtml ?? inner).Trim();
                return text.Length == 0 && BindingTransfer.Declarations(attrs) is not { Count: > 0 } ? [] : [Make("core/heading", TextBlockTransfer.Import(attrs, h, RewriteInline(text, options), heading: true, level))];
            }

            case "core/list":
            {
                var list = body.QuerySelector("ul,ol");
                var items = frame.ChildFrames.Count > 0 ? frame.Children : list is null ? [] : ListItems(list, options);
                return items.Count == 0 ? [] : [Make("core/list", TextBlockTransfer.ImportList(attrs, list), items)];
            }

            case "core/list-item":
            {
                var li = body.QuerySelector("li");
                return li is null ? [] : [ListItem(li, frame.Children.Count > 0 ? frame.Children : null, options, attrs)];
            }

            case "core/math":
            {
                var math = body.QuerySelector("math");
                return [Make(frame.Name, MathBlockTransfer.Import(attrs, math?.ParentElement is { LocalName: "div" } shell ? shell : math, math))];
            }

            case "core/quote":
            {
                // 纯注释子块复用已转换结果；经典内容混排时才重新解析完整保存 HTML。
                var shell = body.QuerySelector("blockquote");
                var children = frame.ChildFrames.Count > 0 && shell is not null && shell.Children.All(static child => child.LocalName is "cite" or "footer") ? frame.Children : null;
                return Quote(Body(outer).QuerySelector("blockquote") ?? body, options, attrs, children);
            }

            case "core/pullquote":
            {
                var figure = body.QuerySelector("figure");
                var quote = figure?.QuerySelector("blockquote") ?? body.QuerySelector("blockquote");
                return [Pullquote(attrs, figure, quote, options)];
            }

            case "core/read-more":
                return [Make(frame.Name, ReadMoreTransfer.Import(attrs))];
            case "core/categories":
                return [Make(frame.Name, CategoriesTransfer.Import(attrs))];
            case "core/icon":
                return [Make(frame.Name, IconBlockTransfer.Import(attrs))];
            case "core/latest-posts":
                return [Make(frame.Name, LatestPostsTransfer.Import(attrs, options))];
            case "core/tag-cloud":
                return [Make(frame.Name, TagCloudTransfer.Import(attrs))];
            case "core/post-comments-count":
            case "core/post-comments-link":
            case "core/post-comments-form":
                return [Make(frame.Name, PostCommentsTransfer.Import(attrs))];
            case "core/post-time-to-read":
                return [Make(frame.Name, PostTimeToReadTransfer.Import(attrs))];
            case "core/post-featured-image":
                return [Make(frame.Name, FeaturedImageTransfer.Import(attrs))];
            case "core/post-title":
            case "core/post-excerpt":
            case "core/post-author":
            case "core/post-author-name":
                return [Make(frame.Name, PostLeafTransfer.Import(frame.Name, attrs))];
            case "core/post-navigation-link":
            case "core/post-content":
            case "core/query-title":
            case "core/loginout":
            case "core/search":
            case "core/archives":
            case "core/calendar":
            case "core/breadcrumbs":
            case "core/rss":
                return [Make(frame.Name, ContextualBlockTransfer.Import(attrs, frame.Name == "core/post-navigation-link", regularAlign: frame.Name is "core/search" or "core/archives" or "core/calendar" or "core/breadcrumbs" or "core/rss" or "core/post-content"))];
            case "core/post-author-biography":
                return [Make(frame.Name, PostAuthorBiographyTransfer.Import(attrs))];
            case "core/avatar":
                return [Make(frame.Name, AvatarTransfer.Import(attrs, options))];
            case "core/post-terms":
            {
                var values = PostTermsTransfer.Import(attrs);
                foreach (var key in new[] { "prefix", "suffix" })
                    values[key] = RewriteInline(QuoteTransfer.Text(values, key) ?? "", options);
                return [Make(frame.Name, values)];
            }
            case "core/terms-query":
            case "core/term-template":
            case "core/term-name":
            case "core/term-count":
            case "core/term-description":
                return [Make(frame.Name, TermsQueryTransfer.Import(frame.Name, attrs, options), frame.Children)];

            case "core/query":
            case "core/query-pagination":
            case "core/query-pagination-previous":
            case "core/query-pagination-numbers":
            case "core/query-pagination-next":
            case "core/query-no-results":
            case "core/post-template":
                return [Make(frame.Name, QueryTransfer.Import(frame.Name, attrs, options), frame.Children)];

            case "core/query-total":
                return [Make(frame.Name, QueryTransfer.Import(frame.Name, attrs, options))];

            case "core/code":
            {
                var pre = body.QuerySelector("pre");
                var code = pre?.QuerySelector("code") ?? body.QuerySelector("code") ?? pre ?? body;
                return [Make("core/code", ImportCode(attrs, pre ?? code, code, options))];
            }

            case "core/preformatted":
            case "core/verse":
            {
                var pre = body.QuerySelector("pre") ?? body;
                return [Preformatted(frame.Name, attrs, pre, options)];
            }

            case "core/image":
            {
                var img = body.QuerySelector("img");
                if (img is null)
                {
                    return [];
                }

                var figure = body.QuerySelector("figure");
                long? media = attrs?["id"] is JsonValue value && long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
                return [Image(img, img.ParentElement is { LocalName: "a" } a ? a : null, body.QuerySelector("figcaption")?.InnerHtml.Trim(), attrs?["align"]?.GetValue<string>() ?? AlignFromClasses(figure ?? img), media, attrs?["sizeSlug"]?.GetValue<string>(), options, Bool(attrs, "isDecorative"), attrs)];
            }

            case "core/gallery":
            {
                return [Gallery(attrs, body.QuerySelector("figure,ul,figcaption"), frame.Children, options)];
            }

            case "core/video":
            {
                var video = body.QuerySelector("video");
                if (video is not null)
                    return [Video(video, options, Int(attrs, "id"), attrs)];
                if (body.FirstElementChild is not { LocalName: "figure" } figure || !figure.ClassList.Contains("wp-block-video") ||
                    figure.NextElementSibling is not null || figure.Children.Length > 0 || !string.IsNullOrWhiteSpace(figure.TextContent))
                {
                    return [Make("core/html", Attrs(("html", inner.Trim())))];
                }
                var appearance = RootAuthoringTransfer.Import("core/video", attrs, figure);
                appearance["keepEmptyFrame"] = true;
                appearance["playsInline"] = false;
                return [Make("core/video", appearance)];
            }

            case "core/embed":
            case var embed when embed.StartsWith("core-embed/", StringComparison.Ordinal):
            {
                var provider = QuoteTransfer.Text(attrs, "providerNameSlug");
                var wrapperUrl = body.QuerySelector(".wp-block-embed__wrapper")?.TextContent.Trim();
                var wrapperProvider = InferEmbedProvider(wrapperUrl);
                var url = attrs?["url"]?.GetValue<string>() ??
                    ((wrapperProvider is "speaker-deck" or "flickr" or "cloudup" || PublicationEmbedSource.IsProvider(wrapperProvider)) &&
                        (provider is null || provider == RootAuthoringTransfer.NativeEmbedProviderSlug(wrapperProvider!)) ? wrapperUrl : null) ??
                    body.QuerySelector("iframe")?.GetAttribute("src") ?? body.TextContent.Trim();
                return string.IsNullOrWhiteSpace(url) ? [] : [Embed(url, provider, attrs, body.QuerySelector("figure,p"))];
            }

            case "core/separator":
                return [Make("core/separator", SeparatorTransfer.Import(attrs, body.QuerySelector("hr,div.wp-block-separator,div.np-separator")))];

            case "core/spacer":
                return [Make("core/spacer", SpacerTransfer.Import(attrs, body.QuerySelector("div")))];

            case "core/more":
                var marker = MoreCommentPattern().Match(inner);
                return [Make("core/more", Attrs(("customText", QuoteTransfer.Text(attrs, "customText") ?? (marker.Success ? marker.Groups[1].Value.Trim() : "")),
                    ("noTeaser", attrs?["noTeaser"]?.GetValue<bool>() ?? inner.Contains("<!--noteaser-->", StringComparison.Ordinal))))];
            case "core/nextpage":
            case "core/page-break":
                return [Make("core/nextpage", null)];

            case "core/buttons":
                return [Make("core/buttons", RootAuthoringTransfer.Import("core/buttons", attrs, body.QuerySelector(".wp-block-buttons,div")), frame.Children)];

            case "core/button":
            {
                var a = body.QuerySelector("a,button");
                var text = (a?.InnerHtml ?? body.TextContent).Trim();
                return [Button(attrs, body.QuerySelector(".wp-block-button"), a, text, options)];
            }

            case "core/columns":
                return [Make("core/columns", ColumnsTransfer.Import(attrs, body.FirstElementChild), frame.Children)];

            case "core/column":
                return [Make("core/column", ColumnsTransfer.Import(attrs, body.FirstElementChild), frame.Children)];

            case "core/media-text":
            {
                var shell = body.FirstElementChild;
                var children = frame.ChildFrames.Count > 0 ? frame.Children : ConvertClassic(shell?.QuerySelector(".wp-block-media-text__content, .np-media-text__content")?.InnerHtml ?? "", options);
                return [Make("core/media-text", MediaTextTransfer.Import(attrs, shell, options), children)];
            }

            case "core/cover":
            {
                var shell = body.FirstElementChild;
                var children = frame.ChildFrames.Count > 0 ? frame.Children : ConvertClassic(shell?.QuerySelector(".wp-block-cover__inner-container")?.InnerHtml ?? "", options);
                return [Make("core/cover", CoverTransfer.Import(attrs, shell, options), children)];
            }

            case "core/group":
            {
                var children = frame.ChildFrames.Count > 0 ? frame.Children : ConvertClassic(inner, options);
                return [Make("core/group", TextBlockTransfer.ImportGroup(attrs, body.FirstElementChild), children)];
            }

            case "core/table":
            {
                var table = body.QuerySelector("table");
                return table is null ? [] : [Table(table, body.QuerySelector("figcaption")?.InnerHtml.Trim(), attrs)];
            }

            case "core/html":
                return string.IsNullOrWhiteSpace(inner) ? [] : [Make("core/html", Attrs(("html", inner.Trim())))];

            case "core/block":
                return PatternReferenceTransfer.Import(attrs, options) is { } reference ? [reference] : [];

            case "core/freeform":
                return string.IsNullOrWhiteSpace(inner) ? [] : [Make("core/freeform", Attrs(("html", inner.Trim())))];

            case "core/shortcode":
                return [ShortcodeTransfer.Import(attrs, inner, options)];

            default:
                // 没有对应物：有子块的当分组，没有的整块 HTML 留着（保存时按块级白名单清洗）
                if (frame.Children.Count > 0)
                {
                    return [Make("core/group", null, frame.Children)];
                }

                var html = StripDelimiters(outer).Trim();
                return html.Length == 0 ? [] : [Make("core/html", Attrs(("html", html)))];
        }
    }

    private static string StripDelimiters(string html) => DelimiterPattern().Replace(html, "");

    // ---------- 经典内容 ----------

    [GeneratedRegex(@"<!--more(.*?)-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex MoreCommentPattern();

    private List<Block> ConvertClassic(string html, HtmlConvertOptions options)
    {
        var blocks = new List<Block>();
        var body = Body(html);
        var inline = new StringBuilder();
        foreach (var node in body.ChildNodes)
        {
            if (node.NodeType == NodeType.Comment)
            {
                var text = ((IComment)node).Data.Trim();
                if (text == "nextpage" || text == "more" || text.StartsWith("more ", StringComparison.Ordinal))
                {
                    Flush(inline, blocks, options);
                    blocks.Add(text == "nextpage" ? Make("core/nextpage", null) : Make("core/more", Attrs(("customText", text.Length > 4 ? text[4..].Trim() : ""), ("noTeaser", false))));
                }
                else if (text == "noteaser" && blocks.LastOrDefault() is { Type: "core/more" } more)
                {
                    more.Attrs = JsonSerializer.SerializeToElement(Attrs(("customText", more.GetString("customText") ?? ""), ("noTeaser", true)));
                }
                continue;
            }

            if (node is IElement element && !InlineTags.Contains(element.LocalName))
            {
                Flush(inline, blocks, options);
                blocks.AddRange(ConvertElement(element, options));
            }
            else if (node.NodeType == NodeType.Text)
            {
                inline.Append(node.TextContent);
            }
            else if (node is IElement inlineElement)
            {
                inline.Append(inlineElement.OuterHtml);
            }
        }

        Flush(inline, blocks, options);
        return blocks;
    }

    /// <summary>顶层的行内内容照 wpautop：空行分段、单个换行成 <c>&lt;br&gt;</c>；整段只有一张图就是图片块，只有一个地址就是嵌入，短代码各有去处。</summary>
    private void Flush(StringBuilder inline, List<Block> blocks, HtmlConvertOptions options)
    {
        if (inline.Length == 0)
        {
            return;
        }

        var text = inline.ToString();
        inline.Clear();
        foreach (var chunk in BlankLinePattern().Split(text))
        {
            var trimmed = chunk.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            blocks.AddRange(ConvertChunk(trimmed, options));
        }
    }

    private List<Block> ConvertChunk(string chunk, HtmlConvertOptions options)
    {
        // [caption]…[/caption]
        var caption = CaptionPattern().Match(chunk);
        if (caption.Success)
        {
            var result = new List<Block>();
            var before = chunk[..caption.Index].Trim();
            if (before.Length > 0)
            {
                result.AddRange(ConvertChunk(before, options));
            }

            var inner = Body(caption.Groups["inner"].Value);
            var img = inner.QuerySelector("img");
            var captionText = img is null ? inner.TextContent.Trim() : CaptionTextAfter(inner, img);
            if (img is not null)
            {
                result.Add(Image(img, img.ParentElement is { LocalName: "a" } a ? a : null, captionText.Length == 0 ? null : captionText, ShortcodeAttribute(caption.Groups["attrs"].Value, "align")?.Replace("align", "", StringComparison.Ordinal), null, null, options));
            }

            var after = chunk[(caption.Index + caption.Length)..].Trim();
            if (after.Length > 0)
            {
                result.AddRange(ConvertChunk(after, options));
            }

            return result;
        }

        var audio = AudioShortcodePattern().Match(chunk);
        if (audio.Success)
        {
            var attrs = audio.Groups["attrs"].Value;
            var src = AudioSources.Select(name => ShortcodeAttribute(attrs, name)).FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
            if (src is not null)
            {
                var result = new List<Block>();
                var before = chunk[..audio.Index].Trim();
                if (before.Length > 0)
                    result.AddRange(ConvertChunk(before, options));
                var preload = ShortcodeAttribute(attrs, "preload");
                result.Add(Make("core/audio", Attrs(("src", Rewrite(src, options)),
                    ("autoplay", AudioFlag("autoplay")), ("loop", AudioFlag("loop")),
                    ("preload", preload is "none" or "metadata" or "auto" ? preload : null))));
                var after = chunk[(audio.Index + audio.Length)..].Trim();
                if (after.Length > 0)
                    result.AddRange(ConvertChunk(after, options));
                return result;

                bool AudioFlag(string name) => ShortcodeAttribute(attrs, name)?.ToLowerInvariant() is "true" or "1" or "on" or "yes";
            }
        }

        var gallery = GalleryPattern().Match(chunk);
        if (gallery.Success)
        {
            var ids = (ShortcodeAttribute(gallery.Groups["attrs"].Value, "ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? (options.MapMediaId is { } map ? map(n) : n) : null)
                .Where(static id => id is > 0)
                .Select(static id => id!.Value)
                .ToList();
            var rest = chunk.Remove(gallery.Index, gallery.Length).Trim();
            var result = ids.Count == 0 ? new List<Block>() : [Make("core/gallery", Attrs(("items", ids), ("columns", int.TryParse(ShortcodeAttribute(gallery.Groups["attrs"].Value, "columns"), NumberStyles.None, CultureInfo.InvariantCulture, out var columns) ? columns : null)))];
            if (rest.Length > 0)
            {
                result.AddRange(ConvertChunk(rest, options));
            }

            return result;
        }

        var embed = EmbedShortcodePattern().Match(chunk);
        if (embed.Success)
        {
            var result = new List<Block>();
            var rest = chunk.Remove(embed.Index, embed.Length).Trim();
            result.Add(Embed(embed.Groups["url"].Value.Trim(), null));
            if (rest.Length > 0)
            {
                result.AddRange(ConvertChunk(rest, options));
            }

            return result;
        }

        // 单独一行的地址：WordPress 会自动嵌入
        if (Uri.TryCreate(chunk, UriKind.Absolute, out var bare) && !chunk.Contains('<', StringComparison.Ordinal) && !chunk.Any(char.IsWhiteSpace) && IsEmbedUrl(bare))
        {
            return [Embed(chunk, null)];
        }

        // 整段只有一张图（可带链接）
        var fragment = Body(chunk);
        var elements = fragment.Children;
        if (elements.Length == 1 && fragment.ChildNodes.All(static n => n.NodeType != NodeType.Text || n.TextContent.Trim().Length == 0))
        {
            var only = elements[0];
            if (only.LocalName == "img")
            {
                return [Image(only, null, null, AlignFromClasses(only), null, null, options)];
            }

            if (only.LocalName == "a" && only.Children.Length == 1 && only.Children[0].LocalName == "img" && only.TextContent.Trim().Length == 0)
            {
                return [Image(only.Children[0], only, null, AlignFromClasses(only.Children[0]), null, null, options)];
            }
        }

        return [Make("core/paragraph", Attrs(("text", RewriteInline(chunk.Replace("\n", "<br>", StringComparison.Ordinal), options))))];
    }

    private List<Block> ConvertElement(IElement element, HtmlConvertOptions options)
    {
        if (element.ClassList.Contains("wp-block-file"))
            return [FileTransfer.Import(null, element, options)];
        if (FiniteTransfer.TypeOf(element) is { } finite)
        {
            var shell = (IElement)element.Clone();
            if (finite == "core/details")
                shell.Children.FirstOrDefault(static child => child.LocalName == "summary")?.Remove();
            return [FiniteTransfer.ImportBlock(finite, null, element, options, FiniteTransfer.HasChildren(finite) ? Children(shell, options) : [])];
        }
        if (element.ClassList.Contains("wp-block-gallery"))
            return [Gallery(null, element, [], options)];
        switch (element.LocalName)
        {
            case "p":
            {
                var text = element.InnerHtml.Trim();
                if (text.Length == 0)
                {
                    return [];
                }

                var children = element.Children;
                if (children.Length == 1 && children[0].LocalName == "img" && element.TextContent.Trim().Length == 0)
                {
                    return [Image(children[0], null, null, AlignFromClasses(children[0]), null, null, options)];
                }

                if (children.Length == 1 && children[0].LocalName == "a" && children[0].Children.Length == 1 && children[0].Children[0].LocalName == "img" && element.TextContent.Trim().Length == 0)
                {
                    return [Image(children[0].Children[0], children[0], null, AlignFromClasses(children[0].Children[0]), null, null, options)];
                }

                if (children.Length == 0 && Uri.TryCreate(text, UriKind.Absolute, out var bare) && IsEmbedUrl(bare))
                {
                    return [Embed(text, null)];
                }

                return [Make("core/paragraph", TextBlockTransfer.Import(null, element, RewriteInline(text, options), heading: false))];
            }

            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
            {
                var text = element.InnerHtml.Trim();
                return text.Length == 0 ? [] : [Make("core/heading", TextBlockTransfer.Import(null, element, text, heading: true, element.LocalName[1] - '0'))];
            }

            case "ul" or "ol":
            {
                var items = ListItems(element, options);
                return items.Count == 0 ? [] : [Make("core/list", TextBlockTransfer.ImportList(null, element), items)];
            }

            case "blockquote":
                return Quote(element, options);

            case "pre":
            {
                var verse = element.ClassList.Contains("wp-block-verse") || element.ClassList.Contains("np-block-verse");
                var preformatted = element.ClassList.Contains("wp-block-preformatted") || element.ClassList.Contains("np-block-preformatted");
                if (verse || preformatted || element.Children.Length != 1 || element.FirstChild is not IElement { LocalName: "code" })
                    return [Preformatted(verse ? "core/verse" : "core/preformatted", null, element, options)];
                var code = element.QuerySelector("code") ?? element;
                return [Make("core/code", ImportCode(null, element, code, options))];
            }

            case "hr":
                return [Make("core/separator", SeparatorTransfer.Import(null, element))];

            case "img":
                return [Image(element, null, null, AlignFromClasses(element), null, null, options)];

            case "figure":
            {
                if (element.ClassList.Contains("wp-block-embed") && element.QuerySelector(".wp-block-embed__wrapper")?.TextContent.Trim() is { Length: > 0 } embedUrl)
                    return [Embed(embedUrl, null, null, element)];
                if (element.ClassList.Contains("wp-block-pullquote") || element.ClassList.Contains("np-block-pullquote"))
                    return [Pullquote(null, element, element.QuerySelector("blockquote"), options)];
                if (element.QuerySelector("table") is { } table)
                {
                    return [Table(table, element.QuerySelector("figcaption")?.InnerHtml.Trim())];
                }

                if (element.QuerySelector("video") is { } video)
                {
                    return [Video(video, options)];
                }

                if (element.QuerySelector("audio") is not null)
                    return [Make("core/audio", AudioPlaylistTransfer.Import("core/audio", null, element, options))];
                if (element.QuerySelector("iframe") is { } iframe && iframe.GetAttribute("src") is { Length: > 0 } src)
                {
                    return [Embed(src, null, null, element)];
                }

                if (element.QuerySelector("img") is { } img)
                {
                    return [Image(img, img.ParentElement is { LocalName: "a" } a ? a : null, element.QuerySelector("figcaption")?.InnerHtml.Trim(), AlignFromClasses(element) ?? AlignFromClasses(img), null, null, options)];
                }

                if (element.QuerySelector("blockquote") is { } quote)
                {
                    return Quote(quote, options);
                }

                return Children(element, options);
            }

            case "table":
                return [Table(element, element.QuerySelector("caption")?.InnerHtml.Trim())];

            case "video":
                return [Video(element, options)];

            case "audio":
                return [Make("core/audio", AudioPlaylistTransfer.Import("core/audio", null, element, options))];

            case "iframe":
            {
                var src = element.GetAttribute("src");
                return !string.IsNullOrEmpty(src) && Uri.TryCreate(src, UriKind.Absolute, out var uri) && IsEmbedUrl(uri) ? [Embed(src, null)] : [Make("core/html", Attrs(("html", element.OuterHtml)))];
            }

            case "div" or "section" or "article" or "aside" or "main" or "header" or "footer" or "nav" or "center":
            {
                if (element.ClassList.Contains("wp-block-buttons"))
                {
                    var buttons = element.Children.Where(static child => child.ClassList.Contains("wp-block-button")).SelectMany(child => ConvertElement(child, options)).ToList();
                    return [Make("core/buttons", RootAuthoringTransfer.Import("core/buttons", null, element), buttons)];
                }
                if (element.ClassList.Contains("wp-block-button") && element.QuerySelector("a,button") is { } button)
                    return [Button(null, element, button, button.InnerHtml.Trim(), options)];
                if (element.LocalName == "div" && (element.ClassList.Contains("wp-block-separator") || element.ClassList.Contains("np-separator")) && element.Children.Length == 0 && string.IsNullOrWhiteSpace(element.TextContent))
                {
                    return [Make("core/separator", SeparatorTransfer.Import(null, element))];
                }

                if (element.ClassList.Contains("wp-caption") && element.QuerySelector("img") is { } captioned)
                {
                    var text = element.QuerySelector(".wp-caption-text")?.InnerHtml.Trim();
                    return [Image(captioned, captioned.ParentElement is { LocalName: "a" } a ? a : null, text, AlignFromClasses(element), null, null, options)];
                }

                return Children(element, options);
            }

            default:
                return [Make("core/html", Attrs(("html", element.OuterHtml)))];
        }
    }

    private Block Button(JsonObject? attrs, IElement? wrapper, IElement? link, string text, HtmlConvertOptions options)
    {
        var result = TextBlockTransfer.ImportButton(attrs, wrapper, link, RewriteInline(text, options));
        if (result["tagName"]?.GetValue<string>() == "button")
            return Make("core/button", result);
        var url = Rewrite(link?.GetAttribute("href"), options);
        if (SafeLink(url))
            result["url"] = url;
        if (link?.GetAttribute("target") is { } target)
            result["target"] = target;
        if (link?.GetAttribute("rel") is { } rel)
            result["rel"] = rel;
        return Make("core/button", result);
    }

    /// <summary>容器元素：子节点按经典规则各自成块。</summary>
    private List<Block> Children(IElement element, HtmlConvertOptions options)
    {
        var blocks = new List<Block>();
        var inline = new StringBuilder();
        foreach (var node in element.ChildNodes)
        {
            if (node is IElement child && !InlineTags.Contains(child.LocalName))
            {
                Flush(inline, blocks, options);
                blocks.AddRange(ConvertElement(child, options));
            }
            else if (node.NodeType == NodeType.Text)
            {
                inline.Append(node.TextContent);
            }
            else if (node is IElement inlineElement)
            {
                inline.Append(inlineElement.OuterHtml);
            }
        }

        Flush(inline, blocks, options);
        return blocks;
    }

    private List<Block> ListItems(IElement list, HtmlConvertOptions options) =>
        [.. list.Children.Where(static c => c.LocalName == "li").Select(li => ListItem(li, null, options))];

    /// <summary>列表项：自己的文字（不含嵌套列表）做 text，嵌套的 <c>ul</c> / <c>ol</c> 做子块。</summary>
    private Block ListItem(IElement li, List<Block>? childBlocks, HtmlConvertOptions options, JsonObject? source = null)
    {
        var text = new StringBuilder();
        var children = childBlocks ?? [];
        foreach (var node in li.ChildNodes)
        {
            if (node is IElement { LocalName: "ul" or "ol" } nested)
            {
                if (childBlocks is null)
                {
                    var items = ListItems(nested, options);
                    if (items.Count > 0)
                    {
                        children.Add(Make("core/list", TextBlockTransfer.ImportList(null, nested), items));
                    }
                }
            }
            else if (node is IElement element)
            {
                text.Append(element.OuterHtml);
            }
            else if (node.NodeType == NodeType.Text)
            {
                text.Append(WebUtility.HtmlEncode(node.TextContent));
            }
        }

        var appearance = RootAuthoringTransfer.Import("core/list-item", source, li);
        appearance["text"] = RewriteInline(text.ToString().Trim(), options);
        return Make("core/list-item", appearance, children.Count == 0 ? null : children);
    }

    private Block Preformatted(string name, JsonObject? attrs, IElement pre, HtmlConvertOptions options) =>
        Make(name, PreformattedTransfer.Import(attrs, pre, ProjectInline(pre, options) ?? RewriteInline(pre.InnerHtml, options), options.RewriteUrl));

    private Block Pullquote(JsonObject? attrs, IElement? figure, IElement? quote, HtmlConvertOptions options)
    {
        var result = QuoteTransfer.Import(attrs, figure, options.RewriteUrl, pullquote: true);
        result.Remove("allowedBlocks");
        if (attrs?["metadata"] is JsonObject metadata)
            result["metadata"] = metadata.DeepClone();
        result["value"] = RewriteInline(quote?.QuerySelector("p")?.InnerHtml ?? QuoteTransfer.Text(attrs, "value") ?? "", options);
        result["citation"] = RewriteInline(quote?.QuerySelector("cite,footer")?.InnerHtml ?? QuoteTransfer.Text(attrs, "citation") ?? "", options);
        return Make("core/pullquote", result);
    }

    private List<Block> Quote(IElement quote, HtmlConvertOptions options, JsonObject? attrs = null, IReadOnlyList<Block>? framedChildren = null)
    {
        var clone = (IElement)quote.Clone();
        var cite = clone.Children.FirstOrDefault(static child => child.LocalName is "cite" or "footer");
        var citation = cite?.TextContent ?? QuoteTransfer.Text(attrs, "citation");
        cite?.Remove();
        var children = (framedChildren ?? Convert(clone.InnerHtml, options).Blocks).ToList();
        var text = QuoteTransfer.Text(attrs, "text") ?? "";
        if (children.FirstOrDefault() is { Type: "core/paragraph", Attrs: { ValueKind: JsonValueKind.Object } paragraph } lead)
        {
            // 仅折叠纯正文段落。带排版或绑定的首段保留为可编辑的子区块。
            text = "";
            if (lead.Name is null && lead.Visibility is null && lead.Bindings is null && lead.IgnoredHookedBlocks is null &&
                paragraph.EnumerateObject().All(static property => property.NameEquals("text")))
            {
                text = lead.GetString("text") ?? "";
                children.RemoveAt(0);
            }
        }
        var result = QuoteTransfer.Import(attrs, quote, options.RewriteUrl);
        result["text"] = text;
        var formattedCitation = cite?.LocalName == "cite" ? ProjectInline(cite, options, preserveBreakElements: true) : null;
        if (!string.IsNullOrWhiteSpace(citation) || formattedCitation is not null && cite?.QuerySelector("img,math") is not null)
        {
            if (cite is not null)
            {
                result["citation"] = formattedCitation ?? WebUtility.HtmlEncode(citation);
                result["citationFormat"] = "html";
            }
            else
            {
                result["citation"] = citation;
            }
        }
        return [Make("core/quote", result, children.Count == 0 ? null : children)];
    }

    private static Block Gallery(JsonObject? source, IElement? shell, IReadOnlyList<Block> nested, HtmlConvertOptions options)
    {
        var children = nested.Where(static child => child.Type == "core/image").ToList();
        // 嵌套块已经完成映射，不能重新从包装 HTML 扫描或二次映射附件。
        if (children.Count == 0 && shell is not null)
        {
            foreach (var img in shell.QuerySelectorAll("img"))
            {
                var figure = img.Closest("figure");
                var item = img.Closest("li");
                var caption = figure != shell ? figure?.Children.FirstOrDefault(static c => c.LocalName == "figcaption")?.InnerHtml.Trim() : null;
                caption ??= item?.QuerySelector("figcaption")?.InnerHtml.Trim();
                children.Add(Image(img, img.ParentElement is { LocalName: "a" } anchor ? anchor : null, caption, null, long.TryParse(img.GetAttribute("data-id"), NumberStyles.None, CultureInfo.InvariantCulture, out var legacyId) && legacyId > 0 ? legacyId : null,
                    source?["sizeSlug"]?.GetValue<string>(), options));
            }
        }
        var ids = children.Select(ImageTransfer.MediaId).Where(static id => id > 0).ToList();
        if (children.Count == 0 && source?["ids"] is JsonArray oldIds)
        {
            foreach (var node in oldIds)
            {
                if (node is JsonValue value && value.TryGetValue<long>(out var raw) && raw > 0 &&
                    (options.MapMediaId is { } map ? map(raw) : raw) is > 0 and var mapped)
                {
                    ids.Add(mapped);
                }
            }
        }
        var columns = Int(source, "columns");
        if (columns is null && shell?.ClassList.FirstOrDefault(static c => c.StartsWith("columns-", StringComparison.Ordinal)) is { } columnClass &&
            int.TryParse(columnClass.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            columns = parsed;
        }

        var attrs = Attrs(("items", ids.Count > 0 ? ids : null), ("columns", columns),
            ("caption", shell?.LocalName == "figcaption" ? shell.InnerHtml.Trim() : shell?.Children.FirstOrDefault(static child => child.LocalName == "figcaption")?.InnerHtml.Trim()),
            ("align", source?["align"]?.GetValue<string>() ?? (shell is null ? null : AlignFromClasses(shell)))) ?? new JsonObject();
        foreach (var key in new[] { "linkTo", "linkTarget", "navigationButtonType", "imageCrop", "randomOrder", "fixedHeight", "sizeSlug", "aspectRatio", "dynamicContent" })
        {
            if (source?[key] is { } value)
                attrs[key] = value.DeepClone();
        }

        if (source?["imageCrop"] is null && shell is not null && shell.LocalName != "figcaption" && !shell.ClassList.Contains("is-cropped"))
            attrs["imageCrop"] = false;
        foreach (var field in RootAuthoringTransfer.Import("core/gallery", source, shell))
            attrs[field.Key] = field.Value?.DeepClone();
        return Make("core/gallery", attrs, children);
    }

    private static Block Image(IElement img, IElement? anchor, string? caption, string? align, long? wpId, string? sizeSlug, HtmlConvertOptions options, bool decorative = false, JsonObject? wpAttrs = null)
    {
        decorative |= img.GetAttribute("role") is "none" or "presentation";
        var id = wpId ?? WpImageId(img);
        long? media = id is { } raw ? options.MapMediaId is { } map ? map(raw) : raw : null;
        var size = sizeSlug ?? img.ClassList.FirstOrDefault(static c => c.StartsWith("size-", StringComparison.Ordinal))?["size-".Length..];
        var href = anchor?.GetAttribute("href");
        var attributes = Attrs(
            ("media", media),
            ("src", Rewrite(img.GetAttribute("src"), options)),
            ("alt", decorative ? "" : img.GetAttribute("alt") ?? ""),
            ("title", img.GetAttribute("title")),
            ("isDecorative", decorative ? true : null),
            ("caption", decorative || string.IsNullOrWhiteSpace(caption) ? null : caption),
            ("width", int.TryParse(img.GetAttribute("width"), NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width > 0 ? width : null),
            ("height", int.TryParse(img.GetAttribute("height"), NumberStyles.None, CultureInfo.InvariantCulture, out var height) && height > 0 ? height : null),
            ("align", align is "left" or "center" or "right" or "wide" or "full" ? align : null),
            ("link", decorative || string.IsNullOrEmpty(href) ? null : Rewrite(href, options)),
            ("size", size is "thumbnail" or "medium" or "large" or "full" ? size : null));
        ImageTransfer.Import(attributes ??= new JsonObject(), wpAttrs, img, decorative ? null : anchor);
        return Make("core/image", attributes);
    }

    private static Block Video(IElement video, HtmlConvertOptions options, long? wpId = null, JsonObject? source = null)
    {
        var src = video.GetAttribute("src") ?? video.QuerySelector("source")?.GetAttribute("src");
        var tracks = new JsonArray();
        var hasDefault = false;
        foreach (var item in video.Children.Where(static child => child.LocalName == "track"))
        {
            var kind = item.GetAttribute("kind") ?? "subtitles";
            var url = Rewrite(item.GetAttribute("src"), options);
            if (string.IsNullOrWhiteSpace(url) || kind is not ("captions" or "subtitles" or "chapters" or "descriptions" or "metadata") ||
                url.Any(char.IsControl) || url.Contains('\\', StringComparison.Ordinal) ||
                !Uri.TryCreate(new Uri("https://netpress.invalid/"), url, out var resolved) || resolved.Scheme is not ("http" or "https"))
            {
                continue;
            }

            var selected = !hasDefault && item.HasAttribute("default");
            tracks.Add(Attrs(("src", url), ("kind", kind), ("label", item.GetAttribute("label")),
                ("srcLang", item.GetAttribute("srclang")), ("default", selected ? true : null)));
            hasDefault |= selected;
        }

        var appearance = RootAuthoringTransfer.Import("core/video", source, video.Closest("figure") ?? video);
        var media = Attrs(
            ("media", wpId is { } id ? options.MapMediaId?.Invoke(id) : null),
            ("caption", video.Closest("figure")?.QuerySelector("figcaption")?.InnerHtml.Trim()),
            ("tracks", tracks.Count > 0 ? tracks : null),
            ("preload", video.GetAttribute("preload") is "auto" or "metadata" or "none" ? video.GetAttribute("preload") : null),
            ("playsInline", video.HasAttribute("playsinline")),
            ("src", Rewrite(src, options)),
            ("poster", Rewrite(video.GetAttribute("poster"), options)),
            ("width", Int(source, "width") is > 0 and var savedWidth ? savedWidth :
                int.TryParse(video.GetAttribute("width"), NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width > 0 ? width : null),
            ("height", Int(source, "height") is > 0 and var savedHeight ? savedHeight :
                int.TryParse(video.GetAttribute("height"), NumberStyles.None, CultureInfo.InvariantCulture, out var height) && height > 0 ? height : null),
            ("autoplay", video.HasAttribute("autoplay") ? true : null),
            ("loop", video.HasAttribute("loop") ? true : null),
            ("muted", video.HasAttribute("muted") ? true : null),
            ("controls", video.HasAttribute("controls") ? null : false));
        foreach (var field in media!)
            appearance[field.Key] = field.Value?.DeepClone();
        return Make("core/video", appearance);
    }

    private static Block Embed(string url, string? provider, JsonObject? source = null, IElement? shell = null)
    {
        if (provider is null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            provider = InferEmbedProvider(uri) ?? ProviderOf(uri.Host);
        provider = provider switch
        {
            "wordpress-tv-embed" => "wordpress-tv",
            "reverbnation-embed" => "reverbnation",
            "bluesky-social" => "bluesky",
            "x" => "twitter",
            "amazon" when PublicationEmbedSource.Find(url)?.Provider == "amazon-kindle" => "amazon-kindle",
            _ => provider,
        };
        url = NormalizeEmbedUrl(url, provider);
        var appearance = RootAuthoringTransfer.Import("core/embed", source, shell);
        var responsive = source?["allowResponsive"] is JsonValue flag && flag.TryGetValue<bool>(out var value) ? (bool?)value : null;
        var slug = QuoteTransfer.Text(source, "providerNameSlug") ?? (provider switch
        {
            "wordpress-tv" or "reverbnation" or "bluesky" or "twitter" or "amazon-kindle" => RootAuthoringTransfer.NativeEmbedProviderSlug(provider),
            "canva" or "issuu" or "scribd" or "pinterest" => provider,
            "soundcloud" or "ted" or "videopress" or "pocket-casts" or "mixcloud" or "speaker-deck" or "flickr" or "cloudup" or "tiktok" or "reddit" or "tumblr" => provider,
            _ => null,
        });
        if (slug is not null && QuoteTransfer.Text(appearance, "className") is { } classes)
        {
            // 原生保存自动生成类型和提供者类，显式作者类与比例类保留。
            var providerClass = "is-provider-" + slug;
            var nativeType = QuoteTransfer.Text(source, "type") ?? (slug switch
            {
                "soundcloud" or "pocket-casts" or "mixcloud" or "reverbnation" or "reverbnation-embed" or "reddit" or "bluesky" or "bluesky-social" or "tumblr" or "twitter" or "x" => "rich",
                "ted" or "videopress" or "wordpress-tv" or "wordpress-tv-embed" or "tiktok" => "video",
                "canva" or "issuu" or "scribd" or "pinterest" or "amazon" => "rich",
                _ => NativeVisualEmbedType(url, slug),
            });
            var typeClass = nativeType is null ? null : "is-type-" + nativeType;
            var declared = QuoteTransfer.Text(source, "className")?.Split(' ') ?? [];
            // 原生比例类由提供者和缩放设置决定，导出时重新生成。
            var defaultRatio = typeClass == "is-type-video" && slug is "youtube" or "vimeo" &&
                source?["responsive"] is JsonValue support && support.TryGetValue<bool>(out var enabled) && enabled &&
                declared.Contains("wp-embed-aspect-16-9", StringComparer.Ordinal) && declared.Contains("wp-has-aspect-ratio", StringComparer.Ordinal);
            var providerRatio = provider is "mixcloud" or "reverbnation" or "flickr" or "cloudup" ||
                provider == "speaker-deck" && responsive == false || PublicationEmbedSource.IsProvider(provider);
            var custom = string.Join(' ', classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(token =>
                (!defaultRatio || token is not ("wp-embed-aspect-16-9" or "wp-has-aspect-ratio")) &&
                (!providerRatio || token != "wp-has-aspect-ratio" && !token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal)) &&
                ((token != providerClass && token != typeClass) || declared.Contains(token, StringComparer.Ordinal))));
            if (custom.Length == 0)
                appearance.Remove("className");
            else
                appearance["className"] = custom;
        }
        appearance["url"] = url;
        appearance["provider"] = provider;
        if (provider is "spotify" or "canva" && QuoteTransfer.Text(source, "type") == "video")
        {
            // 原生保存壳只保留类型及比例类，没有播放器宽高。
            appearance["playback"] = new JsonObject { ["url"] = url, ["width"] = 0, ["height"] = 0, ["kind"] = "video" };
        }
        if (shell?.Children.FirstOrDefault(static child => child.LocalName == "figcaption")?.InnerHtml.Trim() is { } caption)
            appearance["caption"] = caption;
        if (responsive is { } allowResponsive)
            appearance["allowResponsive"] = allowResponsive;
        return Make("core/embed", appearance);
    }

    private static Block Table(IElement table, string? caption, JsonObject? source = null)
    {
        var rows = new JsonArray();
        var headerCount = 0;
        var footerCount = 0;
        var sections = table.QuerySelectorAll("tr").Where(tr => tr.Closest("table") == table)
            .GroupBy(static tr => tr.ParentElement)
            .OrderBy(static section => section.Key?.LocalName switch { "thead" => 0, "tfoot" => 2, _ => 1 });
        foreach (var section in sections)
        {
            var sectionRows = section.ToArray();
            var coveredThrough = -1;
            for (var index = 0; index < sectionRows.Length; index++)
            {
                var tr = sectionRows[index];
                var elements = tr.Children.Where(static c => c.LocalName is "td" or "th").ToArray();
                if (elements.Length == 0 && index > coveredThrough)
                {
                    continue;
                }

                var nativeHeader = section.Key?.LocalName == "thead";
                var footer = section.Key?.LocalName == "tfoot";
                var inferredHeader = !nativeHeader && !footer && rows.Count == 0 && elements.All(static cell => cell.LocalName == "th");
                if (nativeHeader || inferredHeader)
                    headerCount++;
                if (footer)
                    footerCount++;

                var cells = new JsonArray();
                var alignments = new JsonArray();
                var spans = new JsonArray();
                foreach (var cell in elements)
                {
                    cells.Add(cell.InnerHtml.Trim());
                    alignments.Add(TextAlign(null, cell, tableCell: true));
                    var span = new JsonObject();
                    var width = ReadSpan(cell, "colspan", 1000);
                    var height = ReadSpan(cell, "rowspan", inferredHeader ? 1 : Math.Min(65534, sectionRows.Length - index));
                    if (width > 1)
                    {
                        span["colspan"] = width;
                    }
                    if (height > 1)
                    {
                        span["rowspan"] = height;
                        coveredThrough = Math.Max(coveredThrough, index + height - 1);
                    }

                    spans.Add(span.Count == 0 ? null : span);
                }

                var row = new JsonObject { ["cells"] = cells };
                if (alignments.Any(static item => item is not null))
                {
                    row["alignments"] = alignments;
                }

                if (spans.Any(static item => item is not null))
                {
                    row["spans"] = spans;
                }

                rows.Add(row);
            }
        }

        var attrs = TableTransfer.Import(source, table);
        attrs["rows"] = rows;
        if (headerCount > 0)
            attrs["hasHeader"] = true;
        if (headerCount > 1)
            attrs["headerRowCount"] = headerCount;
        attrs["footerRowCount"] = footerCount;
        caption ??= table.QuerySelector("caption")?.InnerHtml;
        if (!string.IsNullOrWhiteSpace(caption))
            attrs["caption"] = caption;
        return Make("core/table", attrs);
    }

    private static int ReadSpan(IElement cell, string attribute, int maximum)
    {
        if (!int.TryParse(cell.GetAttribute(attribute)?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
        {
            return 1;
        }

        return size == 0 && attribute == "rowspan" ? maximum : Math.Clamp(size, 1, maximum);
    }

    // ---------- 小工具 ----------

    /// <summary>仅将编辑器已建模的标记投影为可选格式；源码本身始终保留 DOM 字面文本。</summary>
    private static JsonObject ImportCode(JsonObject? attrs, IElement pre, IElement code, HtmlConvertOptions options)
    {
        var literal = code.TextContent;
        if (code.QuerySelector("math[data-latex], br") is not null)
        {
            var clone = (IElement)code.Clone();
            foreach (var math in clone.QuerySelectorAll("math[data-latex]"))
                math.Parent!.ReplaceChild(code.Owner!.CreateTextNode(math.GetAttribute("data-latex")!), math);
            foreach (var lineBreak in clone.QuerySelectorAll("br"))
                lineBreak.Parent!.ReplaceChild(code.Owner!.CreateTextNode("\n"), lineBreak);
            literal = clone.TextContent;
        }
        var result = TextBlockTransfer.ImportCode(attrs, pre, code, literal);
        if (pre.LocalName != "pre" || code.ChildElementCount == 0 ||
            code != pre && (code.LocalName != "code" || code.ParentElement != pre))
        {
            return result;
        }
        if (ProjectInline(code, options) is { } formatted && formatted.Contains('<'))
            result["formattedText"] = formatted;
        return result;
    }

    /// <summary>按编辑器已建模的标记复用安全投影；任何无法表达的节点使整个格式降级为字面文本。</summary>
    private static string? ProjectInline(IElement source, HtmlConvertOptions options, bool preserveBreakElements = false)
    {
        var formatted = new StringBuilder();
        return Append(source, formatted) ? formatted.ToString() : null;

        bool Append(INode parent, StringBuilder html)
        {
            foreach (var node in parent.ChildNodes)
            {
                if (node is IText text)
                {
                    html.Append(HtmlMarkupFormatter.Instance.Text(text));
                    continue;
                }
                if (node is IElement { LocalName: "br" })
                {
                    if (preserveBreakElements)
                        html.Append("<br>");
                    else
                        html.Append('\n');
                    continue;
                }
                if (node is IElement { LocalName: "img" } image)
                {
                    if (InlineImageMarkup(image, options) is not { } markup)
                        return false;
                    html.Append(markup);
                    continue;
                }
                if (node is IElement { LocalName: "math" } math)
                {
                    if (InlineMath.Markup(math.OuterHtml) is not { } markup)
                        return false;
                    html.Append(markup);
                    continue;
                }
                if (node is IElement { LocalName: "sup" } footnote && int.TryParse(footnote.TextContent, out var number) &&
                    BlockFootnotes.Reference(footnote.GetAttribute("data-fn"), number) is { } reference)
                {
                    html.Append(reference);
                    continue;
                }
                if (node is not IElement element || element.LocalName is not ("a" or "strong" or "b" or "bdo" or "kbd" or "em" or "i" or "u" or "s" or "del" or "code" or "mark" or "sub" or "sup"))
                    return false;
                var tag = element.LocalName switch { "b" => "strong", "i" => "em", "del" => "s", var name => name };
                html.Append('<').Append(tag);
                if (tag == "bdo")
                {
                    if (element.GetAttribute("lang") is { } language)
                        html.Append(" lang=\"").Append(WebUtility.HtmlEncode(language)).Append('"');
                    if (element.GetAttribute("dir") is "ltr" or "rtl")
                        html.Append(" dir=\"").Append(element.GetAttribute("dir")).Append('"');
                }
                if (tag == "a")
                {
                    var href = element.GetAttribute("href");
                    if (!SafeLink(href))
                        return false;
                    href = Rewrite(href, options);
                    if (!SafeLink(href))
                        return false;
                    html.Append(" href=\"").Append(WebUtility.HtmlEncode(href)).Append('"');
                    if (element.GetAttribute("title") is { } title)
                        html.Append(" title=\"").Append(WebUtility.HtmlEncode(title)).Append('"');
                    var newTab = element.GetAttribute("target") == "_blank";
                    var relations = (element.GetAttribute("rel") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Select(static token => token.ToLowerInvariant())
                        .Where(token => (!newTab || token != "opener") && token.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'));
                    if (newTab)
                    {
                        html.Append(" target=\"_blank\"");
                        relations = relations.Append("noopener");
                    }
                    var rel = string.Join(' ', relations.Distinct(StringComparer.Ordinal));
                    if (rel.Length > 0)
                        html.Append(" rel=\"").Append(WebUtility.HtmlEncode(rel)).Append('"');
                }
                html.Append('>');
                if (!Append(element, html))
                    return false;
                html.Append("</").Append(tag).Append('>');
            }
            return true;
        }

    }

    internal static bool SafeLink(string? href) => !string.IsNullOrWhiteSpace(href) &&
        !href.Contains('\\', StringComparison.Ordinal) && !href.Any(char.IsControl) &&
        Uri.TryCreate(new Uri("https://netpress.invalid/"), href, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel";

    private IElement Body(string html) => _parser.ParseDocument("<!doctype html><html><body>" + html + "</body></html>").Body!;

    private static string CaptionTextAfter(IElement container, IElement img)
    {
        var text = new StringBuilder();
        var passed = false;
        foreach (var node in container.ChildNodes)
        {
            if (node == img || (node is IElement element && element.Contains(img)))
            {
                passed = true;
                continue;
            }

            if (passed)
            {
                text.Append(node.TextContent);
            }
        }

        return text.ToString().Trim();
    }

    private static string? ShortcodeAttribute(string attrs, string name)
    {
        var match = Regex.Match(attrs, name + @"\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>\S+))", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return match.Success ? match.Groups["v"].Value : null;
    }

    private static long? WpImageId(IElement img) =>
        img.ClassList.Select(static c => c.StartsWith("wp-image-", StringComparison.Ordinal) && long.TryParse(c["wp-image-".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (long?)null).FirstOrDefault(static id => id is not null);

    private static string? AlignFromClasses(IElement element)
    {
        foreach (var name in element.ClassList)
        {
            switch (name)
            {
                case "alignleft":
                    return "left";
                case "aligncenter":
                    return "center";
                case "alignright":
                    return "right";
                case "alignwide":
                    return "wide";
                case "alignfull":
                    return "full";
            }
        }

        return null;
    }

    /// <summary>文字对齐：注释属性优先，再看样式类与内联样式。表格还认旧 align 属性，并保留显式左对齐（表头默认通常居中）。</summary>
    private static string? TextAlign(string? fromAttributes, IElement? element, bool tableCell = false, bool allowLeft = false)
    {
        var align = fromAttributes;
        if (align is null && element is not null)
        {
            align = element.ClassList.FirstOrDefault(static c => c.StartsWith("has-text-align-", StringComparison.Ordinal))?["has-text-align-".Length..];
            if (align is null && element.GetAttribute("style") is { } style)
            {
                var match = Regex.Match(style, @"text-align\s*:\s*(left|center|right)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                align = match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
            }
        }

        if (tableCell && align is null)
        {
            align = element?.GetAttribute("align")?.Trim().ToLowerInvariant();
        }

        return align is "center" or "right" || ((tableCell || allowLeft) && align == "left") ? align : null;
    }

    private static bool IsEmbedUrl(Uri url) => url.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" && IsYouTubePlaylistPath(url)
        ? InferEmbedProvider(url) == "youtube"
        : EmbedHosts.Contains(url.Host) || url.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) || InferEmbedProvider(url) is not null;

    internal static string? InferEmbedProvider(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        ? InferEmbedProvider(uri) : null;

    private static string? InferEmbedProvider(Uri url) => url.Scheme is "http" or "https" ? url.Host.ToLowerInvariant() switch
    {
        "youtube.com" or "www.youtube.com" or "m.youtube.com" when IsYouTubeShare(url) => "youtube",
        "youtu.be" when url.IsDefaultPort && url.UserInfo.Length == 0 && YouTubeShortLinkPath().IsMatch(url.AbsolutePath) => "youtube",
        "tiktok.com" or "www.tiktok.com" when url.IsDefaultPort && url.UserInfo.Length == 0 && TikTokVideoPath().IsMatch(url.AbsolutePath) => "tiktok",
        "soundcloud.com" or "www.soundcloud.com" or "m.soundcloud.com" => "soundcloud",
        "ted.com" or "www.ted.com" or "embed.ted.com" when TedUrlPattern().IsMatch(url.OriginalString) => "ted",
        "videopress.com" or "video.wordpress.com" when VideoPressUrlPattern().IsMatch(url.OriginalString) => "videopress",
        "wordpress.tv" when url.IsDefaultPort && url.UserInfo.Length == 0 && WordPressTvPathPattern().IsMatch(url.AbsolutePath) => "wordpress-tv",
        "pca.st" when PocketCastsUrlPattern().IsMatch(url.OriginalString) => "pocket-casts",
        "mixcloud.com" or "www.mixcloud.com" when MixcloudUrlPattern().IsMatch(url.OriginalString) => "mixcloud",
        "reverbnation.com" or "www.reverbnation.com" or "legacy.reverbnation.com" when ReverbNationSharePath(url) => "reverbnation",
        "reddit.com" or "www.reddit.com" when PublicEmbedAddress(url) && RedditPostPath().IsMatch(url.AbsolutePath.TrimEnd('/')) => "reddit",
        "bsky.app" when PublicEmbedAddress(url) && BlueskyPostPath().IsMatch(url.AbsolutePath.TrimEnd('/')) => "bluesky",
        "twitter.com" or "www.twitter.com" or "x.com" or "www.x.com" when PublicEmbedAddress(url) && TwitterPostPath().IsMatch(url.AbsolutePath.TrimEnd('/')) => "twitter",
        "tumblr.com" or "www.tumblr.com" when PublicEmbedAddress(url) && TumblrModernPath().IsMatch(url.AbsolutePath.TrimEnd('/')) => "tumblr",
        _ when PublicEmbedAddress(url) && TumblrHost().IsMatch(url.Host) && TumblrPostPath().IsMatch(url.AbsolutePath.TrimEnd('/')) => "tumblr",
        _ => IdentifyVisualEmbed(url)?.Provider ?? PublicationEmbedSource.Find(url.OriginalString)?.Provider,
    } : null;

    /// <summary>按公开分享地址区分演示、相册和照片。</summary>
    internal static string? NativeVisualEmbedType(string? url, string provider) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        IdentifyVisualEmbed(uri) is { } media && media.Provider == provider ? media.Type : null;

    private static (string Provider, string Type)? IdentifyVisualEmbed(Uri url)
    {
        if (!url.IsDefaultPort || url.UserInfo.Length != 0 || url.Scheme is not ("http" or "https"))
        {
            return null;
        }

        // 这里只识别可编辑的公开分享地址，路径与核心解析器的入口保持一致。
        var path = url.AbsolutePath.TrimEnd('/');
        return url.Host switch
        {
            "speakerdeck.com" or "www.speakerdeck.com" when SpeakerDeckSharePath().IsMatch(path) && !path.StartsWith("/player/", StringComparison.OrdinalIgnoreCase) => ("speaker-deck", "rich"),
            "flickr.com" or "www.flickr.com" when FlickrAlbumSharePath().IsMatch(path) => ("flickr", "rich"),
            "flickr.com" or "www.flickr.com" when FlickrPhotoSharePath().IsMatch(path) => ("flickr", "photo"),
            "flic.kr" when FlickrShortPhotoSharePath().IsMatch(path) => ("flickr", "photo"),
            "cloudup.com" when CloudupPhotoSharePath().IsMatch(path) => ("cloudup", "photo"),
            _ => null,
        };
    }

    /// <summary>生成原生区块保存时使用的公共分享地址。</summary>
    internal static string NormalizeEmbedUrl(string url, string? provider)
    {
        if (PublicationEmbedSource.IsProvider(provider) && PublicationEmbedSource.Find(url) is { } publication && publication.Provider == provider)
            return publication.Url;
        if (provider == "ted")
            return NormalizeTedEmbedUrl(url);
        if (provider is "twitter" or "x" && Uri.TryCreate(url, UriKind.Absolute, out var post) && InferEmbedProvider(post) == "twitter")
        {
            var match = TwitterPostPath().Match(post.AbsolutePath.TrimEnd('/'));
            return $"https://twitter.com/{match.Groups["user"].Value}/status/{match.Groups["id"].Value}";
        }
        // 旧域名也可能用于分享，播放器地址不会替代可编辑的艺人或歌曲地址。
        if (provider is "reverbnation" or "reverbnation-embed" && Uri.TryCreate(url, UriKind.Absolute, out var uri) && InferEmbedProvider(uri) == "reverbnation")
            return "https://www.reverbnation.com" + uri.AbsolutePath.TrimEnd('/');
        return url;
    }

    /// <summary>双段分享地址为节目，单段地址为资料卡。</summary>
    internal static bool IsMixcloudShow(string? url) => url is not null && MixcloudUrlPattern().Match(url).Groups["show"].Success;

    private static bool ReverbNationSharePath(Uri url) => url.IsDefaultPort && url.UserInfo.Length == 0 && ReverbNationSharePathPattern().IsMatch(url.AbsolutePath);

    // 原生 WordPress 保存 TED 的公共演讲地址，播放器地址只用于播放。
    private static string NormalizeTedEmbedUrl(string url)
    {
        var match = TedUrlPattern().Match(url);
        if (match.Groups["language"] is { Success: true } language)
            return $"https://www.ted.com/talks/{match.Groups["slug"].Value}?language={language.Value.ToLowerInvariant()}";

        return match.Groups["player"].Success ? "https://www.ted.com" + match.Groups["path"].Value : url;
    }

    private static bool IsYouTubePlaylistPath(Uri url) => url.AbsolutePath.TrimEnd('/') == "/playlist";

    private static bool PublicEmbedAddress(Uri url) => url.IsDefaultPort && url.UserInfo.Length == 0;

    [GeneratedRegex(@"\A/r/[a-z0-9_]{2,32}/comments/[a-z0-9]{3,16}(?:/[a-z0-9_-]{1,300}(?:/[a-z0-9]{3,16})?)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RedditPostPath();

    [GeneratedRegex(@"\A/profile/[a-z0-9.:-]{3,253}/post/[a-z0-9_-]{1,64}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlueskyPostPath();

    [GeneratedRegex(@"\A/(?<user>[a-z0-9_]{1,15})/status(?:es)?/(?<id>[0-9]{1,20})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TwitterPostPath();

    [GeneratedRegex(@"\A[a-z0-9-]{1,63}\.tumblr\.com\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrHost();

    [GeneratedRegex(@"\A/post/[0-9]{1,20}(?:/[a-z0-9_-]{1,240})?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrPostPath();

    [GeneratedRegex(@"\A/[a-z0-9-]{1,63}/[0-9]{1,20}(?:/[a-z0-9_-]{1,240})?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TumblrModernPath();

    private static bool IsYouTubeShare(Uri url) => url.IsDefaultPort && url.UserInfo.Length == 0 &&
        (IsYouTubePlaylistPath(url) ? HttpUtility.ParseQueryString(url.Query).GetValues("list") is [var id] && YouTubeListId().IsMatch(id)
            : YouTubeSharePath().IsMatch(url.AbsolutePath));

    [GeneratedRegex(@"\A/(?:watch|(?:shorts|live)/[a-z0-9_-]{11})/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeSharePath();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{10,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeListId();

    [GeneratedRegex(@"\A/[a-z0-9_-]{11}/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeShortLinkPath();

    [GeneratedRegex(@"\A/@[a-z0-9._]{2,24}/video/[0-9]{19}/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TikTokVideoPath();

    [GeneratedRegex(@"\Ahttps?://(?:(?<player>embed\.)|www\.)?ted\.com(?<path>/talks/(?:lang/(?<language>(?-i:[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8}){0,2}))/)?(?<slug>[a-z0-9_-]{1,160})/?(?:[?#].*)?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TedUrlPattern();

    [GeneratedRegex(@"\Ahttps?://(?:videopress\.com/v|(?:videopress\.com|video\.wordpress\.com)/embed)/[a-z0-9]{8}/?(?:\?[^#]*)?(?:#.*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VideoPressUrlPattern();

    [GeneratedRegex(@"\A/[0-9]{4}/[0-9]{2}/[0-9]{2}/(?:[a-z0-9_-]|%[0-9a-f]{2}){1,200}/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordPressTvPathPattern();

    [GeneratedRegex(@"\Ahttps?://pca\.st/(?:embed/)?[a-z0-9]{4,16}/?(?:[?#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PocketCastsUrlPattern();

    [GeneratedRegex(@"\Ahttps?://(?:www\.)?mixcloud\.com/[a-z0-9_-]{1,100}(?:/(?<show>[a-z0-9_-]{1,160}))?/?(?:[?#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MixcloudUrlPattern();

    [GeneratedRegex(@"\A/[a-z0-9_-]{1,100}(?:/song/[0-9]{1,12}(?:-[a-z0-9_-]{1,160})?)?/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReverbNationSharePathPattern();

    [GeneratedRegex(@"\A/[a-z0-9_-]{1,80}/[a-z0-9_-]{1,160}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpeakerDeckSharePath();

    [GeneratedRegex(@"\A/photos/[a-z0-9_@-]{1,100}/(?:albums|sets)/[0-9]{1,24}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlickrAlbumSharePath();

    [GeneratedRegex(@"\A/photos/[a-z0-9_@-]{1,100}/[0-9]{1,24}(?:/in/(?:album-[0-9]{1,24}|photostream))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlickrPhotoSharePath();

    [GeneratedRegex(@"\A/p/[a-z0-9]{1,22}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlickrShortPhotoSharePath();

    [GeneratedRegex(@"\A/[ci][a-zA-Z0-9_-]{10}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CloudupPhotoSharePath();

    private static string? ProviderOf(string host)
    {
        var lower = host.ToLowerInvariant();
        if (lower.Contains("youtu", StringComparison.Ordinal))
        {
            return "youtube";
        }

        if (lower.Contains("vimeo", StringComparison.Ordinal))
        {
            return "vimeo";
        }

        if (lower.Contains("bilibili", StringComparison.Ordinal) || lower == "b23.tv")
        {
            return "bilibili";
        }

        if (lower.Contains("twitter", StringComparison.Ordinal) || lower == "x.com")
        {
            return "twitter";
        }

        return null;
    }

    private static string? Rewrite(string? url, HtmlConvertOptions options) => string.IsNullOrEmpty(url) ? null : options.RewriteUrl?.Invoke(url) ?? url;

    /// <summary>行内 HTML 里的 <c>src</c> / <c>href</c> 也换地址。</summary>
    internal string RewriteInline(string html, HtmlConvertOptions options)
    {
        if (html.Contains("<img", StringComparison.OrdinalIgnoreCase))
        {
            var root = Body(html);
            foreach (var image in root.QuerySelectorAll("img"))
            {
                if (InlineImageMarkup(image, options) is { } markup)
                    image.OuterHtml = markup;
                else
                    image.Remove();
            }
            if (options.RewriteUrl is not null)
            {
                foreach (var anchor in root.QuerySelectorAll("a[href]"))
                {
                    var href = anchor.GetAttribute("href");
                    if (SafeLink(href) && Rewrite(href, options) is { } next && SafeLink(next))
                        anchor.SetAttribute("href", next);
                    else
                        anchor.RemoveAttribute("href");
                }
            }
            return root.InnerHtml;
        }
        if (options.RewriteUrl is null || !html.Contains('=', StringComparison.Ordinal))
        {
            return html;
        }

        return UrlAttributePattern().Replace(html, m => m.Groups["attr"].Value + "=\"" + options.RewriteUrl(m.Groups["url"].Value) + "\"");
    }

    private static string? InlineImageMarkup(IElement image, HtmlConvertOptions options)
    {
        var src = image.GetAttribute("src");
        if (!InlineImage.IsSafeSource(src))
            return null;
        var sourceId = WpImageId(image);
        var localId = sourceId is { } id && options.MapMediaId is not null ? options.MapMediaId(id) : sourceId;
        var classes = localId is > 0 ? "wp-image-" + localId.Value.ToString(CultureInfo.InvariantCulture) : null;
        return InlineImage.Markup(Rewrite(src, options), image.GetAttribute("alt"), classes, image.GetAttribute("style"));
    }

    private static int? Int(JsonObject? attrs, string name)
    {
        if (attrs?[name] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static bool Bool(JsonObject? attrs, string name) => attrs?[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    /// <summary>属性对象：值为 <see langword="null"/> 的不写。</summary>
    internal static JsonObject? Attrs(params (string Key, object? Value)[] pairs)
    {
        var attrs = new JsonObject();
        foreach (var (key, value) in pairs)
        {
            switch (value)
            {
                case null:
                    continue;
                case JsonNode node:
                    attrs[key] = node;
                    break;
                case string text:
                    attrs[key] = text;
                    break;
                case bool flag:
                    attrs[key] = flag;
                    break;
                case int number:
                    attrs[key] = number;
                    break;
                case long number:
                    attrs[key] = number;
                    break;
                case IEnumerable<long> ids:
                    attrs[key] = new JsonArray(ids.Select(static id => (JsonNode)id).ToArray());
                    break;
                default:
                    attrs[key] = value.ToString();
                    break;
            }
        }

        return attrs.Count == 0 ? null : attrs;
    }

    /// <summary>造一个区块。</summary>
    internal static Block Make(string type, JsonObject? attrs, List<Block>? children = null)
    {
        JsonElement? element = null;
        if (attrs is not null)
        {
            using var document = JsonDocument.Parse(attrs.ToJsonString());
            element = document.RootElement.Clone();
        }

        return new Block { Type = type, Attrs = element, Children = children ?? [] };
    }

    [GeneratedRegex(@"<!--\s+(?<closer>/)?wp:(?<ns>[a-z][a-z0-9_-]*/)?(?<name>[a-z][a-z0-9_-]*)(?:\s+(?<attrs>\{.*?\}))?\s*(?<void>/)?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DelimiterPattern();

    [GeneratedRegex(@"\n\s*\n", RegexOptions.CultureInvariant)]
    private static partial Regex BlankLinePattern();

    [GeneratedRegex(@"\[caption(?<attrs>[^\]]*)\](?<inner>.*?)\[/caption\]", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CaptionPattern();

    [GeneratedRegex(@"\[gallery(?<attrs>[^\]]*)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GalleryPattern();

    [GeneratedRegex(@"\[audio(?<attrs>[^\]]*)\](?:\s*\[/audio\])?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AudioShortcodePattern();

    [GeneratedRegex(@"\[embed[^\]]*\](?<url>.*?)\[/embed\]", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmbedShortcodePattern();

    [GeneratedRegex(@"(?<attr>\b(?:src|href))=""(?<url>[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlAttributePattern();
}

/// <summary>引用复用文本外观投影，同时保留独立的摆放、文字对齐和引文身份。</summary>
internal static partial class QuoteTransfer
{
    internal static readonly (string Key, string Css)[] BackgroundFields = [
        ("backgroundImage", "background-image"), ("backgroundSize", "background-size"),
        ("backgroundPosition", "background-position"), ("backgroundAttachment", "background-attachment"),
        ("backgroundRepeat", "background-repeat"),
    ];

    internal static string? Text(JsonObject? attrs, string key) => attrs?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    internal static JsonObject Import(JsonObject? attrs, IElement? element, Func<string, string>? rewriteUrl = null, bool pullquote = false)
    {
        var result = TextBlockTransfer.Import(attrs, element, "", heading: false, quote: true);
        foreach (var key in new[] { "text", "align", "dropCap", "blockWidth" })
            result.Remove(key);
        if (!pullquote && Text(result, "style") is not ("plain" or "default"))
            result.Remove("style");
        var tokens = ((Text(attrs, "className") ?? "") + " " + element?.ClassName).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var align = Text(attrs, "align") ?? tokens.FirstOrDefault(static token => token is "alignleft" or "alignright" or "aligncenter" or "alignwide" or "alignfull")?[5..];
        if (align is "left" or "right" or "center" or "wide" or "full")
            result["align"] = align;
        var textAlign = Text(attrs, "textAlign") ?? Text((attrs?["style"] as JsonObject)?["typography"] as JsonObject, "textAlign") ?? tokens.FirstOrDefault(static token => token.StartsWith("has-text-align-", StringComparison.Ordinal))?[15..] ??
            element?.GetAttribute("style")?.Split(';').Select(static item => item.Split(':', 2)).Where(static pair => pair.Length == 2 && pair[0].Trim().Equals("text-align", StringComparison.OrdinalIgnoreCase)).Select(static pair => pair[1].Trim()).LastOrDefault();
        if (textAlign is "left" or "center" or "right")
            result["textAlign"] = textAlign;
        var anchor = Text(attrs, "anchor") ?? element?.Id;
        if (anchor is not null && Anchor().IsMatch(anchor))
            result["anchor"] = anchor;
        var custom = (Text(result, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static token => ClassToken().IsMatch(token) && token is not ("wp-block-quote" or "np-block-quote" or "np-quote" or "wp-block-pullquote" or "np-block-pullquote" or "alignleft" or "alignright" or "aligncenter")).ToArray();
        result.Remove("className");
        if (custom.Length > 0)
            result["className"] = string.Join(' ', custom);
        // 缺省与显式空数组含义不同；未知插件名称可保留，但不据此实例化或放宽清洗。
        if (attrs?["allowedBlocks"] is JsonArray allowed)
        {
            var names = allowed.OfType<JsonValue>().Select(static value => value.TryGetValue<string>(out var name) ? name : null)
                .Where(static name => name is not null && BlockName().IsMatch(name)).Distinct(StringComparer.Ordinal);
            result["allowedBlocks"] = new JsonArray(names.Select(static name => (JsonNode?)JsonValue.Create(name)).ToArray());
        }
        // 仅从结构化属性恢复元素设置，不从外部样式表或标记类猜测内部链接、标题的颜色。
        if ((attrs?["elements"] ?? (attrs?["style"] as JsonObject)?["elements"]) is { } elements &&
            BlockElements.Normalize(JsonSerializer.SerializeToElement(elements)) is { } normalizedElements)
        {
            result["elements"] = normalizedElements;
        }
        var background = (attrs?["style"] as JsonObject)?["background"] as JsonObject;
        foreach (var (key, property) in BackgroundFields)
        {
            // 注释优先于经典内联声明；不把任意 CSS 简写或转义解释成媒体 URL。
            var raw = attrs?[key] ?? background?[key];
            if (raw is null && element is not null)
            {
                var css = element.GetAttribute("style")?.Split(';').Select(static item => item.Split(':', 2))
                    .LastOrDefault(pair => pair.Length == 2 && pair[0].Trim().Equals(property, StringComparison.OrdinalIgnoreCase))?[1].Trim();
                if (css is not null)
                {
                    if (key == "backgroundImage")
                    {
                        var match = BackgroundUrl().Match(css);
                        if (match.Success)
                            raw = new JsonObject { ["url"] = match.Groups["url"].Value };
                    }
                    else
                    {
                        raw = JsonValue.Create(css);
                    }
                }
            }
            if (raw is null || BlockBackground.Read(key, JsonSerializer.SerializeToElement(raw)) is not { } value)
                continue;
            if (key == "backgroundImage")
            {
                var image = JsonNode.Parse(value)!.AsObject();
                if (rewriteUrl is not null)
                    image["url"] = rewriteUrl(image["url"]!.GetValue<string>());
                if (BlockBackground.Read(key, JsonSerializer.SerializeToElement(image)) is { } rewritten)
                    result[key] = JsonNode.Parse(rewritten);
            }
            else
            {
                result[key] = value;
            }
        }
        return result;
    }

    internal static (string? Attributes, string Html) Export(Block block, string children, string? renderedCitation = null)
    {
        var html = children;
        if (block.GetString("citation") is { } citation && !string.IsNullOrWhiteSpace(citation))
            html += "<cite>" + (block.GetString("citationFormat") == "html" ? renderedCitation ?? WebUtility.HtmlEncode(citation) : WebUtility.HtmlEncode(citation)) + "</cite>";
        return TextBlockTransfer.Export(block, quoteContent: html);
    }

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_-]*\z")]
    private static partial Regex ClassToken();
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]*\z")]
    private static partial Regex Anchor();
    [GeneratedRegex(@"\A[a-z][a-z0-9_-]*/[a-z][a-z0-9_-]*\z")]
    private static partial Regex BlockName();
    [GeneratedRegex("\\Aurl\\((?:\"(?<url>[^\"'()\\\\\\s]+)\"|'(?<url>[^\"'()\\\\\\s]+)'|(?<url>[^\"'()\\\\\\s]+))\\)\\z", RegexOptions.IgnoreCase)]
    private static partial Regex BackgroundUrl();
}

/// <summary>分隔符的 WordPress 投影：只接受核心契约支持的元素、样式、类名、纯色和渐变。</summary>
internal static partial class SeparatorTransfer
{
    internal static JsonObject Import(JsonObject? attrs, IElement? element)
    {
        var result = new JsonObject();
        var tag = Text(attrs, "tagName");
        result["tagName"] = tag is "hr" or "div" ? tag : element?.LocalName == "div" ? "div" : "hr";
        var opacity = Text(attrs, "opacity");
        result["opacity"] = opacity is "css" or "alpha-channel" ? opacity : element?.ClassList.Contains("has-css-opacity") == true ? "css" : "alpha-channel";
        var tokens = (Text(attrs, "className") ?? element?.ClassName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var variant = Text(attrs, "style");
        variant = variant is "wide" or "dots" ? variant : tokens.Contains("is-style-dots", StringComparer.Ordinal) ? "dots" : tokens.Contains("is-style-wide", StringComparer.Ordinal) ? "wide" : null;
        if (variant is not null)
            result["style"] = variant;
        var custom = tokens.Where(static token => ClassToken().IsMatch(token) && !IsGeneratedClass(token) && !token.StartsWith("is-style-", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
        if (custom.Length > 0)
            result["className"] = string.Join(' ', custom);
        var anchor = Text(attrs, "anchor") ?? element?.Id;
        if (anchor is not null && Anchor().IsMatch(anchor))
            result["anchor"] = anchor;
        var align = Text(attrs, "align") ?? element?.ClassList.FirstOrDefault(static token => token is "alignleft" or "aligncenter" or "alignright" or "alignwide" or "alignfull")?[5..];
        if (align is "left" or "center" or "right" or "wide" or "full")
            result["align"] = align;
        var preset = Text(attrs, "backgroundColor") ?? element?.ClassList.FirstOrDefault(static token => token.Length > 21 && token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-background-color", StringComparison.Ordinal))?[4..^17];
        preset ??= element?.ClassList.FirstOrDefault(static token => token.Length > 10 && token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-color", StringComparison.Ordinal) && token != "has-text-color" && !token.EndsWith("-background-color", StringComparison.Ordinal))?[4..^6];
        if (preset is not null && Slug().IsMatch(preset))
            result["backgroundColor"] = preset;
        var color = Text(attrs, "customBackgroundColor");
        if (color is null && attrs?["style"] is JsonObject style && style["color"] is JsonObject colors)
            color = Text(colors, "background");
        color ??= CssValue(element, "background-color");
        if (color is not null && Hex().IsMatch(color))
            result["customBackgroundColor"] = color;
        var gradient = Text(attrs, "gradient") ?? element?.ClassList.FirstOrDefault(static token => token.Length > 24 && token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-gradient-background", StringComparison.Ordinal))?[4..^20];
        if (gradient is not null && Slug().IsMatch(gradient))
            result["gradient"] = gradient;
        var customGradient = Text(attrs, "customGradient");
        if (customGradient is null && attrs?["style"] is JsonObject gradientStyle && gradientStyle["color"] is JsonObject gradientColors)
            customGradient = Text(gradientColors, "gradient");
        customGradient ??= CssValue(element, "background");
        customGradient ??= CssValue(element, "background-image");
        if (BlockGradient.IsValid(customGradient))
            result["customGradient"] = customGradient;
        var customCss = Text(attrs, "customCss");
        if (customCss is null && attrs?["style"] is JsonObject cssStyle)
            customCss = Text(cssStyle, "css");
        if (BlockCss.IsSupported(customCss))
            result["customCss"] = customCss;
        foreach (var side in new[] { "top", "bottom" })
        {
            var suffix = side == "top" ? "Top" : "Bottom";
            var marginPreset = Text(attrs, "margin" + suffix);
            var margin = Text(attrs, "customMargin" + suffix);
            if (attrs?["style"] is JsonObject wpStyle && wpStyle["spacing"] is JsonObject spacing && spacing["margin"] is JsonObject margins)
                margin ??= Text(margins, side);
            margin ??= CssValue(element, "margin-" + side);
            if (margin?.StartsWith("var:preset|spacing|", StringComparison.Ordinal) == true)
                marginPreset ??= margin[19..];
            if (margin?.StartsWith("var(--wp--preset--spacing--", StringComparison.Ordinal) == true && margin.EndsWith(')'))
                marginPreset ??= margin[27..^1];
            marginPreset ??= element?.ClassList.FirstOrDefault(token => token.StartsWith("has-margin-" + side + "-", StringComparison.Ordinal))?[(12 + side.Length)..];
            if (marginPreset is not null && Slug().IsMatch(marginPreset))
                result["margin" + suffix] = marginPreset;
            if (margin is not null && SignedLength().IsMatch(margin))
                result["customMargin" + suffix] = margin;
        }
        return result;
    }

    internal static (string? Attributes, string Html) Export(Block block)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } attrs ? JsonNode.Parse(attrs.GetRawText()) as JsonObject : null;
        var normalized = Import(source, null);
        var wp = new JsonObject();
        var tag = Text(normalized, "tagName")!;
        var opacity = Text(normalized, "opacity")!;
        if (opacity != "alpha-channel")
            wp["opacity"] = opacity;
        if (tag != "hr")
            wp["tagName"] = tag;
        var align = Text(normalized, "align");
        if (align is not null)
            wp["align"] = align;
        var preset = Text(normalized, "backgroundColor");
        var color = Text(normalized, "customBackgroundColor");
        var gradient = Text(normalized, "gradient");
        var customGradient = Text(normalized, "customGradient");
        if (preset is not null)
            wp["backgroundColor"] = preset;
        if (gradient is not null)
            wp["gradient"] = gradient;
        var styles = new JsonObject();
        var customCss = Text(normalized, "customCss");
        if (customCss is not null)
            styles["css"] = customCss;
        var declarations = new List<string>();
        if (color is not null)
            styles["color"] = new JsonObject { ["background"] = color };
        if (customGradient is not null)
        {
            if (styles["color"] is not JsonObject)
                styles["color"] = new JsonObject();
            styles["color"]!["gradient"] = customGradient;
        }
        var margins = new JsonObject();
        foreach (var side in new[] { "top", "bottom" })
        {
            var suffix = side == "top" ? "Top" : "Bottom";
            if (Text(normalized, "margin" + suffix) is { } marginPreset)
            {
                margins[side] = "var:preset|spacing|" + marginPreset;
                declarations.Add("margin-" + side + ":var(--wp--preset--spacing--" + marginPreset + ")");
            }
            else if (Text(normalized, "customMargin" + suffix) is { } margin)
            {
                margins[side] = margin;
                declarations.Add("margin-" + side + ":" + margin);
            }
        }
        if (margins.Count > 0)
            styles["spacing"] = new JsonObject { ["margin"] = margins };
        if (styles.Count > 0)
            wp["style"] = styles;
        var custom = Text(normalized, "className");
        if (Text(normalized, "style") is { } variant)
            custom = custom is null ? "is-style-" + variant : custom + " is-style-" + variant;
        if (custom is not null)
            wp["className"] = custom;
        var anchor = Text(normalized, "anchor");
        if (anchor is not null)
            wp["anchor"] = anchor;
        var classes = new List<string> { "wp-block-separator" };
        if (align is not null)
            classes.Add("align" + align);
        if (preset is not null || color is not null)
        {
            classes.Add("has-text-color");
            if (preset is not null)
                classes.Add("has-" + preset + "-color");
        }
        classes.Add("has-" + opacity + "-opacity");
        if (preset is not null && gradient is null && customGradient is null)
            classes.Add("has-" + preset + "-background-color");
        if (gradient is not null)
            classes.Add("has-" + gradient + "-gradient-background");
        if (preset is not null || color is not null || gradient is not null || customGradient is not null)
            classes.Add("has-background");
        if (custom is not null)
            classes.Add(custom);
        if (customCss is not null)
            classes.Add("has-custom-css");
        var html = "<" + tag + " class=\"" + WebUtility.HtmlEncode(string.Join(' ', classes)) + "\"";
        if (anchor is not null)
            html += " id=\"" + WebUtility.HtmlEncode(anchor) + "\"";
        if (color is not null)
        {
            declarations.Insert(0, "background-color:" + color);
            if (preset is null)
                declarations.Add("color:" + color);
        }
        if (declarations.Count > 0)
            html += " style=\"" + string.Join(';', declarations) + "\"";
        html += tag == "hr" ? "/>" : "></div>";
        return (wp.Count == 0 ? null : wp.ToJsonString(), html);
    }

    private static string? Text(JsonObject? attrs, string name) => attrs?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>只提取白名单属性的独立声明；调用方还须校验值，不执行其余 CSS。</summary>
    private static string? CssValue(IElement? element, string property) => element?.GetAttribute("style")?.Split(';').Select(static declaration => declaration.Split(':', 2)).Where(pair => pair.Length == 2 && pair[0].Trim().Equals(property, StringComparison.OrdinalIgnoreCase)).Select(static pair => pair[1].Trim()).LastOrDefault();

    private static bool IsGeneratedClass(string token) => BlockCss.IsScopeClass(token) || token is "has-custom-css" or "wp-block-separator" or "np-separator" or "has-alpha-channel-opacity" or "has-css-opacity" or "has-background" or "has-text-color" or "alignleft" or "aligncenter" or "alignright" or "alignwide" or "alignfull" || token.StartsWith("has-", StringComparison.Ordinal) && (token.EndsWith("-color", StringComparison.Ordinal) || token.EndsWith("-gradient-background", StringComparison.Ordinal)) || token.StartsWith("has-margin-top-", StringComparison.Ordinal) || token.StartsWith("has-margin-bottom-", StringComparison.Ordinal);

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_-]*\z")]
    private static partial Regex ClassToken();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]*\z")]
    private static partial Regex Anchor();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex Hex();

    [GeneratedRegex(@"\A(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex SignedLength();
}
