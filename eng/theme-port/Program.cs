using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NetPress.Blocks;
using NetPress.Transfer.Html;

namespace NetPress.ThemePort;

/// <summary>把固定版本的官方主题资源离线转换成可编辑的 NetPress 区块树。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("用法：dotnet run --project eng/theme-port/ThemePort.csproj -- <sourceDir> <outputThemeDir>");
            return 2;
        }
        try
        {
            new Port(Path.GetFullPath(args[0]), Path.GetFullPath(args[1])).Run();
            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}

/// <summary>引用展开、属性核查和确定性资源输出。</summary>
internal sealed partial class Port(string sourceDirectory, string outputDirectory)
{
    internal const string ResourceRoot = "/_themes/twentytwentyfive/current";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HtmlBlockConverter _converter = new();
    private readonly Dictionary<string, SourceFile> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _patternKeys = new(StringComparer.Ordinal);
    private readonly JsonArray _files = [];
    private readonly Dictionary<string, int> _inputTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _outputTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _outputs = new(StringComparer.Ordinal);

    internal void Run()
    {
        Load("patterns", "*.php", 98);
        Load("parts", "*.html", 7);
        Load("templates", "*.html", 8);
        var templatePartAreas = LoadTemplatePartAreas();
        foreach (var source in _sources.Values.OrderBy(static item => item.Key, StringComparer.Ordinal))
            Convert(source, templatePartAreas);

        var report = new JsonObject
        {
            ["theme"] = "twentytwentyfive",
            ["upstreamVersion"] = "1.5",
            ["resourceRoot"] = ResourceRoot,
            ["counts"] = new JsonObject { ["patterns"] = 98, ["parts"] = 7, ["templates"] = 8, ["outputs"] = _outputs.Count },
            ["inputBlockTypes"] = Counts(_inputTypes),
            ["outputBlockTypes"] = Counts(_outputTypes),
            ["htmlBlocks"] = _outputTypes.GetValueOrDefault("core/html"),
            ["freeformBlocks"] = _outputTypes.GetValueOrDefault("core/freeform"),
            ["productDifferences"] = new JsonArray(),
            ["notes"] = Strings([
                "静态翻译函数保留上游英文 msgid；未连接 WordPress 翻译目录，也未声称已中文本地化。",
                "图案和模板部件引用递归展开为独立可编辑副本，不提供 WordPress 共享整站编辑实体。",
                "templates 正文最外层 header/footer 部件交给 Liquid 区域；图案内的部件仍完整展开。",
                "binding-format 使用当前文章的形式，导回 WordPress 时还原 twentytwentyfive/format 声明。",
                "已知 clamp 字号及局部链接颜色由 customCss 适配；100px 站点标题由主题类提供原版流体字号。",
                "运行时页脚的 WordPress 产品链接和名称改为 NetPress；原作者和来源署名保留在主题 UPSTREAM.txt。",
                "grid-videos 的六个空 figure 视频占位补成无源原生 video，保持可编辑的待上传状态。",
                "稳定主题资源路由以输出 assets 目录为根；上游 assets/images 对应 /current/images，不重复保留 assets 路径段。",
                "attributeProjection 列出未在候选别名位置找到等值输出的原属性；含受限属性与规范化，不能把每项都解释为视觉丢失。",
                "保留 WordPress 样板分类与预览排版宽度，wp_template 内容类型映射为 template。"
            ]),
            ["files"] = _files,
        };
        var reportDirectory = Path.Combine(RepositoryRoot(), "artifacts", "twentytwentyfive");
        // 所有输入先验证、转换成功再写文件，失败不会留下半批生成结果。
        foreach (var (relative, json) in _outputs)
        {
            var target = Path.Combine(outputDirectory, "patterns", relative + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, json, new UTF8Encoding(false));
        }
        Directory.CreateDirectory(reportDirectory);
        File.WriteAllText(Path.Combine(reportDirectory, "conversion.json"), report.ToJsonString(JsonOptions) + "\n", new UTF8Encoding(false));
        Console.WriteLine($"已生成 {_outputs.Count.ToString(CultureInfo.InvariantCulture)} 份区块树；HTML {_outputTypes.GetValueOrDefault("core/html").ToString(CultureInfo.InvariantCulture)}，经典 {_outputTypes.GetValueOrDefault("core/freeform").ToString(CultureInfo.InvariantCulture)}。报告：{Path.Combine(reportDirectory, "conversion.json")}");
    }

    private void Load(string directory, string filter, int expected)
    {
        var files = Directory.GetFiles(Path.Combine(sourceDirectory, directory), filter).Order(StringComparer.Ordinal).ToArray();
        if (files.Length != expected)
            throw new InvalidDataException($"{directory} 应有 {expected.ToString(CultureInfo.InvariantCulture)} 个源文件，实际 {files.Length.ToString(CultureInfo.InvariantCulture)}。");
        foreach (var file in files)
        {
            var raw = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
            var name = Path.GetFileNameWithoutExtension(file);
            var headers = Header().Matches(raw).ToDictionary(static match => match.Groups[1].Value.Trim(), static match => match.Groups[2].Value.Trim(), StringComparer.OrdinalIgnoreCase);
            var slug = directory == "patterns" ? headers.GetValueOrDefault("Slug") : null;
            if (directory == "patterns" && (slug is null || !PatternSlug().IsMatch(slug)))
                throw new InvalidDataException($"源 slug 不合法：{file}。");
            var key = directory + "/" + name;
            if (slug is not null)
                _patternKeys.Add(slug, key);
            var markup = StaticPhp.Render(raw);
            markup = markup.Replace(ResourceRoot + "/assets/", ResourceRoot + "/", StringComparison.Ordinal);
            markup = markup.Replace("<figure class=\"wp-block-video\"></figure>", "<figure class=\"wp-block-video\"><video controls></video></figure>", StringComparison.Ordinal);
            if (directory == "patterns" && name.StartsWith("footer", StringComparison.Ordinal))
                markup = markup.Replace("<a href=\"https://wordpress.org\" rel=\"nofollow\">WordPress</a>", "<a href=\"https://github.com/netpress/netpress\" rel=\"nofollow\">NetPress</a>", StringComparison.Ordinal);
            if (markup.Contains("<?", StringComparison.Ordinal))
                throw new InvalidDataException($"{key} 有未解释的 PHP。");
            _sources.Add(key, new SourceFile(key, directory, name, markup, headers));
        }
    }

    /// <summary>从上游主题登记读取模板部件所属区域。</summary>
    private Dictionary<string, string> LoadTemplatePartAreas()
    {
        var theme = JsonNode.Parse(File.ReadAllText(Path.Combine(sourceDirectory, "theme.json")));
        if (theme?["templateParts"] is not JsonArray parts)
            throw new InvalidDataException("上游主题缺少模板部件登记。");

        var areas = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (part?["name"]?.GetValue<string>() is not { Length: > 0 } name
                || part["area"]?.GetValue<string>() is not { Length: > 0 } area
                || !areas.TryAdd(name, area))
            {
                throw new InvalidDataException($"上游模板部件登记无效：{part}。");
            }
        }
        return areas;
    }

    private void Convert(SourceFile source, IReadOnlyDictionary<string, string> templatePartAreas)
    {
        var templateTypes = Split(source.Headers.GetValueOrDefault("Template Types"));
        var templateRoots = source.Directory == "patterns" && templateTypes.Length > 0
            ? ParseBlocks(source.Markup).Where(static block => block.Indices.Length == 1).ToArray()
            : [];
        var references = new JsonArray();
        var expanded = Expand(source, [], references, source.Directory == "templates");
        var sourceBlocks = ParseBlocks(expanded);
        var tree = _converter.Convert(expanded);
        var relative = source.Directory == "patterns" ? source.Headers["Slug"]["twentytwentyfive/".Length..] : source.Key;
        SetIds(tree.Blocks, relative, "");
        var differences = new JsonArray();
        var adaptations = new JsonArray();
        foreach (var block in sourceBlocks)
        {
            Increment(_inputTypes, block.Type);
            var matched = MatchBlock(tree.Blocks, block.Indices);
            Adapt(block, matched, expanded, relative, adaptations);
            Audit(block, expanded, differences, matched, adaptations);
        }
        AdaptTemplateLayout(relative, tree.Blocks, templateRoots, templatePartAreas);
        AdaptQueryPatternIdentity(relative, tree);
        PreservePartPattern(source, tree);
        foreach (var block in tree.Flatten())
        {
            Increment(_outputTypes, block.Type);
            ValidateResources(block);
        }
        var json = JsonNode.Parse(tree.ToJson())!.AsObject();
        var categories = Split(source.Headers.GetValueOrDefault("Categories"));
        json["slug"] = "twentytwentyfive/" + relative;
        json["title"] = source.Headers.GetValueOrDefault("Title") ?? source.Name;
        if (source.Headers.GetValueOrDefault("Description") is { } description)
            json["description"] = description;
        json["categories"] = Strings(categories);
        json["keywords"] = Strings(source.Headers.GetValueOrDefault("Keywords")?.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []);
        json["contentTypes"] = Strings(Split(source.Headers.GetValueOrDefault("Post Types")).Select(static type => type == "wp_template" ? "template" : type));
        json["blockTypes"] = Strings(Split(source.Headers.GetValueOrDefault("Block Types")));
        if (source.Directory == "patterns" && source.Name != relative)
        {
            json["catalogOrderKey"] = "twentytwentyfive/" + source.Name;
        }
        if (source.Headers.GetValueOrDefault("Viewport width") is { } viewportWidth)
        {
            json["viewportWidth"] = int.Parse(viewportWidth, CultureInfo.InvariantCulture);
        }
        var sourceInserter = source.Directory == "patterns" && source.Headers.GetValueOrDefault("Inserter") is not ("no" or "false");
        json["inserter"] = sourceInserter;
        json["upstream"] = new JsonObject
        {
            ["file"] = source.Key + (source.Directory == "patterns" ? ".php" : ".html"),
            ["categories"] = Strings(categories),
            ["templateTypes"] = Strings(templateTypes),
            ["viewportWidth"] = source.Headers.GetValueOrDefault("Viewport width"),
            ["inserter"] = sourceInserter,
        };
        var text = json.ToJsonString(JsonOptions) + "\n";
        _ = BlockTree.Parse(text);
        if (text.Contains("<?php", StringComparison.Ordinal) || tree.Flatten().Any(static block => block.Type is "core/pattern" or "core/template-part"))
            throw new InvalidDataException($"{source.Key} 存在未解析引用或 PHP。");
        _outputs.Add(relative, text);
        _files.Add(new JsonObject
        {
            ["source"] = source.Key,
            ["output"] = "patterns/" + relative + ".json",
            ["inputBlocks"] = sourceBlocks.Count,
            ["outputBlocks"] = tree.Flatten().Count(),
            ["references"] = references,
            ["attributeProjection"] = differences,
            ["customCssAdaptations"] = adaptations,
            ["bindingFormatInert"] = expanded.Contains("twentytwentyfive/format", StringComparison.Ordinal),
        });
    }

    // WordPress 的 resolve_pattern_blocks 只给单根展开结果附加样板信息。
    private void PreservePartPattern(SourceFile source, BlockTree tree)
    {
        if (source.Directory != "parts" || tree.Blocks.Count != 1 ||
            ParseBlocks(source.Markup) is not [{ Type: "core/pattern" } reference] ||
            reference.Attributes["slug"]?.GetValue<string>() is not { } slug)
        {
            return;
        }

        var pattern = _sources[_patternKeys[slug]];
        var block = tree.Blocks[0];
        var attrs = block.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        var metadata = attrs["metadata"] as JsonObject ?? new JsonObject();
        metadata["patternName"] = slug;
        if (pattern.Headers.GetValueOrDefault("Title") is { Length: > 0 } title)
            block.Name = title;
        if (pattern.Headers.GetValueOrDefault("Description") is { Length: > 0 } description)
            metadata["description"] = description;
        if (Split(pattern.Headers.GetValueOrDefault("Categories")) is { Length: > 0 } categories)
            metadata["categories"] = Strings(categories);
        if (attrs["metadata"] is not JsonObject)
            attrs["metadata"] = metadata;
        block.Attrs = JsonSerializer.SerializeToElement(attrs);
    }

    private string Expand(SourceFile source, HashSet<string> stack, JsonArray references, bool stripRegions = false)
    {
        if (!stack.Add(source.Key))
            throw new InvalidDataException($"引用循环：{string.Join(" → ", stack)} → {source.Key}");
        var result = new StringBuilder();
        var position = 0;
        var depth = 0;
        foreach (Match match in Delimiter().Matches(source.Markup))
        {
            result.Append(source.Markup, position, match.Index - position);
            position = match.Index + match.Length;
            var name = match.Groups["name"].Value;
            var closing = match.Groups["close"].Success;
            var selfClosing = match.Groups["void"].Success;
            if (!closing && name is "pattern" or "template-part")
            {
                if (!selfClosing)
                    throw new InvalidDataException($"{source.Key} 有非自闭合引用。");
                var attrs = JsonNode.Parse(match.Groups["attrs"].Value)!.AsObject();
                var slug = attrs["slug"]?.GetValue<string>() ?? throw new InvalidDataException($"{source.Key} 引用没有 slug。");
                var target = name == "pattern" && _patternKeys.TryGetValue(slug, out var key)
                    ? key
                    : name == "template-part" ? "parts/" + slug : slug;
                if (!_sources.TryGetValue(target, out var referenced))
                    throw new InvalidDataException($"{source.Key} 未知引用：{slug}");
                var removed = stripRegions && depth == 0 && name == "template-part" && slug is "header" or "footer";
                references.Add(new JsonObject { ["from"] = source.Key, ["to"] = target, ["action"] = removed ? "liquid-region" : "expanded-copy" });
                if (!removed)
                {
                    // 本版官方引用只携带 slug；新增属性必须先审核其复制语义。
                    if (attrs.Any(static pair => pair.Key != "slug"))
                        throw new InvalidDataException($"{source.Key} 引用存在未处理属性：{attrs.ToJsonString()}");
                    result.Append(Expand(referenced, stack, references));
                }
            }
            else
            {
                result.Append(match.Value);
                depth += closing ? -1 : selfClosing ? 0 : 1;
                if (depth < 0)
                    throw new InvalidDataException($"{source.Key} 区块边界不平衡。");
            }
        }
        result.Append(source.Markup, position, source.Markup.Length - position);
        if (depth != 0)
            throw new InvalidDataException($"{source.Key} 区块边界不平衡。");
        stack.Remove(source.Key);
        return result.ToString();
    }

    private static List<SourceBlock> ParseBlocks(string markup)
    {
        var result = new List<SourceBlock>();
        var stack = new Stack<SourceBlock>();
        var rootIndex = 0;
        foreach (Match match in Delimiter().Matches(markup))
        {
            var type = match.Groups["name"].Value;
            type = type.Contains('/', StringComparison.Ordinal) ? type : "core/" + type;
            if (match.Groups["close"].Success)
            {
                if (!stack.TryPop(out var parent) || parent.Type != type)
                    throw new InvalidDataException($"区块闭合不匹配：{type}");
                parent.Length = match.Index + match.Length - parent.Start;
                continue;
            }
            var attrs = match.Groups["attrs"].Success ? JsonNode.Parse(match.Groups["attrs"].Value)!.AsObject() : new JsonObject();
            int[] indices = stack.TryPeek(out var container) ? [.. container.Indices, container.ChildCount++] : [rootIndex++];
            var block = new SourceBlock(type, attrs, match.Index, match.Length, indices);
            result.Add(block);
            if (!match.Groups["void"].Success)
                stack.Push(block);
        }
        if (stack.Count != 0)
            throw new InvalidDataException("区块未闭合。");
        return result;
    }

    /// <summary>按原始层级和同级序号定位结果，拒绝把样式贴到同类型的另一个节点。</summary>
    private static Block? MatchBlock(IReadOnlyList<Block> roots, int[] indices)
    {
        var siblings = roots;
        Block? block = null;
        foreach (var index in indices)
        {
            if (index >= siblings.Count)
                return null;
            block = siblings[index];
            siblings = block.Children;
        }
        return block;
    }

    /// <summary>补齐官方 1.5 中已核实的表现，区块仍使用原生编辑能力。</summary>
    private static void Adapt(SourceBlock source, Block? target, string markup, string relative, JsonArray adaptations)
    {
        if (relative == "footer-social" && source.Type == "core/group"
            && At(source.Attributes, "style.spacing.blockGap")?.ToString() == "var:preset|spacing|10")
        {
            // 上游样式没有声明间距 10，弹性容器在原版计算为零间距。
            AdaptPresentation(source, target, adaptations, "style.spacing.blockGap", "var:preset|spacing|10", attrs =>
            {
                attrs.Remove("blockGap");
                attrs["customBlockGap"] = "0";
            });
            return;
        }
        var font = At(source.Attributes, "style.typography.fontSize")?.ToString();
        if (source.Type == "core/site-title" && font == "100px")
        {
            AdaptLargeSiteTitle(source, target, adaptations);
            return;
        }
        if (source.Type == "core/video" && markup.AsSpan(source.Start, source.Length)
            .Contains("<figure class=\"wp-block-video\"><video controls></video></figure>", StringComparison.Ordinal))
        {
            AdaptPresentation(source, target, adaptations, "emptyFigure", true, attrs =>
            {
                attrs["keepEmptyFrame"] = true;
                // 原版从 video 元素读取 controls。空 figure 插入媒体后仍保持关闭。
                attrs["controls"] = false;
            });
            return;
        }
        if (source.Type == "core/image" && target?.GetString("src") == ResourceRoot + "/images/location.webp"
            && At(source.Attributes, "aspectRatio")?.ToString() == "1" && At(source.Attributes, "scale")?.ToString() == "cover")
        {
            // 这个样板的保存标记没有输出裁切。原版区块编辑器按 img 样式读取比例和填充。
            var saved = markup.AsSpan(source.Start, source.Length);
            if (!saved.Contains("aspect-ratio:", StringComparison.OrdinalIgnoreCase)
                && !saved.Contains("object-fit:", StringComparison.OrdinalIgnoreCase))
            {
                AdaptPresentation(source, target, adaptations, "aspectRatio", "1", attrs => attrs.Remove("aspectRatio"));
                AdaptPresentation(source, target, adaptations, "scale", "cover", attrs => attrs.Remove("scale"));
            }
            return;
        }
        if (source.Type == "core/heading")
        {
            var fluidClass = font switch
            {
                "9.6rem" => "is-tt5-fluid-product-title",
                "22rem" => "is-tt5-fluid-bio-title",
                _ => null,
            };
            if (fluidClass is not null)
            {
                AdaptPresentation(source, target, adaptations, "style.typography.fontSize", font!, attrs =>
                {
                    attrs.Remove("customFontSize");
                    AppendClass(attrs, fluidClass);
                });
                return;
            }
            if (At(source.Attributes, "fontSize")?.ToString() == "x-small"
                && target?.GetString("style") == "text-annotation")
            {
                AdaptPresentation(source, target, adaptations, "fontSize", "x-small",
                    attrs => attrs.Remove("fontSize"));
            }
        }
        if (source.Type is not ("core/heading" or "core/paragraph" or "core/button"))
            return;
        var link = At(source.Attributes, "style.elements.link.color.text")?.ToString();
        var rules = new List<(string Path, string Css)>();
        if (source.Type is "core/heading" or "core/paragraph" && font?.StartsWith("clamp(", StringComparison.Ordinal) == true)
        {
            if (font != "clamp(1rem, 380px, 24vw)")
                throw new InvalidDataException($"未审核的 clamp 表达式：{font}");
            rules.Add(("style.typography.fontSize", "&{font-size:" + font + ";}"));
        }
        if (source.Type is "core/paragraph" or "core/button" && link is not null)
        {
            var preset = ColorPreset().Match(link);
            if (!preset.Success)
                throw new InvalidDataException($"未审核的文本链接颜色：{link}");
            rules.Add(("style.elements.link.color.text", "& a{color:var(--np-color-" + preset.Groups[1].Value + ");}"));
        }
        if (rules.Count == 0)
            return;
        if (target is null || target.Type != source.Type)
            throw new InvalidDataException($"不能唯一匹配待适配节点：{source.Type}，偏移 {source.Start.ToString(CultureInfo.InvariantCulture)}。");
        var attrs = target.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        var css = attrs["customCss"]?.GetValue<string>() ?? "";
        foreach (var rule in rules)
        {
            css = css.Length == 0 ? rule.Css : css + "\n" + rule.Css;
            adaptations.Add(new JsonObject
            {
                ["type"] = source.Type,
                ["offset"] = source.Start,
                ["blockId"] = target.Id,
                ["sourcePath"] = rule.Path,
                ["sourceValue"] = At(source.Attributes, rule.Path)?.DeepClone(),
                ["customCss"] = rule.Css,
                ["nativeControlExtended"] = false,
            });
        }
        if (!BlockCss.IsSupported(css))
            throw new InvalidDataException($"现有局部 CSS 能力不支持：{css}");
        attrs["customCss"] = css;
        target.Attrs = JsonSerializer.SerializeToElement(attrs);
    }

    private static void AdaptPresentation(SourceBlock source, Block? target, JsonArray adaptations,
        string path, JsonNode value, Action<JsonObject> adapt)
    {
        if (target?.Type != source.Type || target.Attrs is not { } raw)
            throw new InvalidDataException($"不能唯一匹配待适配节点：{source.Type}，偏移 {source.Start.ToString(CultureInfo.InvariantCulture)}。");
        var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
        adapt(attrs);
        target.Attrs = JsonSerializer.SerializeToElement(attrs);
        adaptations.Add(new JsonObject
        {
            ["type"] = source.Type,
            ["offset"] = source.Start,
            ["blockId"] = target.Id,
            ["sourcePath"] = path,
            ["sourceValue"] = value,
            ["nativeControlExtended"] = false,
        });
    }

    /// <summary>恢复展开模板部件时丢失的地标与整页布局标记，保留已分配的区块 ID。</summary>
    private static void AdaptTemplateLayout(string relative, IReadOnlyList<Block> blocks,
        IReadOnlyList<SourceBlock> templateRoots, IReadOnlyDictionary<string, string> templatePartAreas)
    {
        AdaptInnerTemplateLayout(relative, blocks);

        if (relative is "template-home-news-blog" or "template-home-posts-grid-news-blog"
            or "template-home-with-sidebar-news-blog" or "template-archive-news-blog" or "template-search-news-blog")
        {
            if (blocks.FirstOrDefault(static block => block.Type == "core/group" && block.GetString("tagName") == "main")
                is not { Attrs: { } mainRaw } main)
            {
                throw new InvalidDataException($"不能匹配新闻列表主容器：{relative}。");
            }

            var attrs = JsonNode.Parse(mainRaw.GetRawText())!.AsObject();
            AppendClass(attrs, "is-tt5-news-layout");
            main.Attrs = JsonSerializer.SerializeToElement(attrs);
        }

        if (templateRoots is [.., var last] && IsTemplatePartArea(last, "footer", templatePartAreas))
        {
            if (blocks is not [.., { Type: "core/group", Attrs: { } footerRaw } footer])
                throw new InvalidDataException($"不能匹配页脚组：{relative}。");

            var attrs = JsonNode.Parse(footerRaw.GetRawText())!.AsObject();
            attrs["tagName"] = "footer";
            footer.Attrs = JsonSerializer.SerializeToElement(attrs);
        }

        var headerClass = relative switch
        {
            "template-single-offset" => "is-tt5-offset-header",
            "post-with-left-aligned-content" => "is-tt5-left-header",
            "template-search-news-blog" => "is-tt5-news-search-header",
            _ => null,
        };
        var largeNewsHeader = relative is "template-home-news-blog" or "template-home-posts-grid-news-blog"
            or "template-home-with-sidebar-news-blog" or "template-archive-news-blog" or "template-single-news-blog";
        if (templateRoots is [var first, ..] && IsTemplatePartArea(first, "header", templatePartAreas))
        {
            if (blocks is not [{ Type: "core/group", Attrs: { } headerRaw } header, ..])
            {
                throw new InvalidDataException($"不能匹配页眉组：{relative}。");
            }
            var attrs = JsonNode.Parse(headerRaw.GetRawText())!.AsObject();
            attrs["tagName"] = "header";
            if (headerClass is not null)
                AppendClass(attrs, headerClass);
            if (largeNewsHeader)
            {
                // 页眉边框延伸到视口边缘，标题与导航仍位于全站横向留白内。
                attrs["align"] = "full";
                attrs["paddingLeft"] = "50";
                attrs["paddingRight"] = "50";
            }
            header.Attrs = JsonSerializer.SerializeToElement(attrs);
            return;
        }

        if (!relative.StartsWith("template-", StringComparison.Ordinal)
            || !relative.EndsWith("-vertical-header-blog", StringComparison.Ordinal)
            || relative == "template-query-loop-vertical-header-blog")
        {
            return;
        }
        if (blocks is not [{ Type: "core/columns", Attrs: { } columnsRaw } columns, ..]
            || columns.GetBoolean("isStackedOnMobile", true)
            || columns.Children is not [{ Type: "core/column" } headerColumn, { Type: "core/column" }]
            || headerColumn.Children is not [{ Type: "core/group" } sticky]
            || sticky.GetString("position") != "sticky")
        {
            throw new InvalidDataException($"不能匹配纵向版式：{relative}。");
        }

        var columnAttrs = JsonNode.Parse(columnsRaw.GetRawText())!.AsObject();
        AppendClass(columnAttrs, "is-tt5-vertical-layout");
        columns.Attrs = JsonSerializer.SerializeToElement(columnAttrs);
        // 原版的 header 与粘性组等高，粘性组不能在整个左列内滚动。
        headerColumn.Children =
        [
            new Block
            {
                Id = BlockId(relative, "/0/0/header", "core/group"),
                Type = "core/group",
                Attrs = JsonSerializer.SerializeToElement(new JsonObject
                {
                    ["tagName"] = "header",
                    ["layout"] = new JsonObject { ["type"] = "default" },
                }),
                Children = [sticky],
            },
        ];
    }

    /// <summary>通过未展开的部件引用查询其登记区域。</summary>
    private static void AdaptInnerTemplateLayout(string relative, IReadOnlyList<Block> blocks)
    {
        if (relative == "template-single-photo-blog")
        {
            var main = blocks.Single(static block => block.Type == "core/group" && block.GetString("tagName") == "main");
            var metadataGroups = new BlockTree { Blocks = main.Children }.Flatten()
                .Where(static block => block.Type == "core/group" && block.GetString("blockGap") == "10").ToArray();
            if (metadataGroups.Length != 2)
                throw new InvalidDataException($"不能匹配摄影文章的元信息组：{relative}。");

            // 原版主题没有 10 号间距，变量未定义时这两个组的子块间距为零。
            foreach (var group in metadataGroups)
            {
                var attrs = JsonNode.Parse(group.Attrs!.Value.GetRawText())!.AsObject();
                attrs.Remove("blockGap");
                attrs["customBlockGap"] = "0px";
                group.Attrs = JsonSerializer.SerializeToElement(attrs);
            }
        }

        if (relative is "template-single-news-blog" or "template-single-vertical-header-blog" or "template-page-vertical-header-blog")
        {
            var sidebar = new BlockTree { Blocks = blocks }.Flatten().Single(static block => block.Type == "core/column" &&
                block.Children is [{ Type: "core/heading" }, { Type: "core/spacer" }, { Type: "core/query" }]);
            var attrs = sidebar.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
            AppendClass(attrs, "is-tt5-inner-sidebar");
            sidebar.Attrs = JsonSerializer.SerializeToElement(attrs);
        }
    }

    private static bool IsTemplatePartArea(SourceBlock source, string area, IReadOnlyDictionary<string, string> templatePartAreas)
        => source.Type == "core/template-part"
            && source.Attributes["slug"]?.GetValue<string>() is { } slug
            && templatePartAreas.GetValueOrDefault(slug) == area;

    /// <summary>恢复已核对的单根查询样板身份，让展开的区段仍可切换内容与设计编辑。</summary>
    private void AdaptQueryPatternIdentity(string relative, BlockTree tree)
    {
        var pattern = relative switch
        {
            "templates/home" or "templates/index" or "templates/archive" or "template-query-loop" => "template-query-loop",
            "template-home-text-blog" or "template-archive-text-blog" or "template-query-loop-text-blog" => "template-query-loop-text-blog",
            "template-home-photo-blog" or "template-archive-photo-blog" or "template-query-loop-photo-blog" => "template-query-loop-photo-blog",
            "template-archive-news-blog" or "template-search-news-blog" or "template-query-loop-news-blog" => "template-query-loop-news-blog",
            "template-home-vertical-header-blog" or "template-archive-vertical-header-blog" or "template-search-vertical-header-blog"
                or "template-query-loop-vertical-header-blog" => "template-query-loop-vertical-header-blog",
            _ => null,
        };
        if (pattern is null)
            return;

        var slug = "twentytwentyfive/" + pattern;
        var source = _sources[_patternKeys[slug]];
        var queries = tree.Flatten().Where(static block => block.Type == "core/query").ToArray();
        if (queries is not [{ } query] || !source.Headers.TryGetValue("Title", out var title))
            throw new InvalidDataException($"不能匹配单根查询样板：{relative}。");

        var attrs = query.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        var metadata = attrs["metadata"] as JsonObject ?? new JsonObject();
        metadata["patternName"] = slug;
        if (source.Headers.GetValueOrDefault("Description") is { Length: > 0 } description)
            metadata["description"] = description;
        var categories = Split(source.Headers.GetValueOrDefault("Categories"));
        if (categories.Length > 0)
            metadata["categories"] = Strings(categories);
        if (attrs["metadata"] is not JsonObject)
            attrs["metadata"] = metadata;
        query.Name = title;
        query.Attrs = JsonSerializer.SerializeToElement(attrs);
    }

    /// <summary>用主题样式映射原版启用流体排版的 100px 站点标题，作者仍可在字号控件里覆盖主题值。</summary>
    private static void AdaptLargeSiteTitle(SourceBlock source, Block? target, JsonArray adaptations)
    {
        if (target?.Type != source.Type || target.Attrs is not { } raw)
            throw new InvalidDataException("不能唯一匹配大字号站点标题。");
        const string titleClass = "is-tt5-large-site-title";
        var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
        if (attrs["customFontSize"]?.GetValue<string>() != "100px")
            throw new InvalidDataException("大字号站点标题的原始字号不一致。");
        attrs.Remove("customFontSize");
        AppendClass(attrs, titleClass);
        target.Attrs = JsonSerializer.SerializeToElement(attrs);
        adaptations.Add(new JsonObject
        {
            ["type"] = source.Type,
            ["offset"] = source.Start,
            ["blockId"] = target.Id,
            ["sourcePath"] = "style.typography.fontSize",
            ["sourceValue"] = "100px",
            ["className"] = titleClass,
            ["nativeControlExtended"] = false,
        });
    }

    private static void AppendClass(JsonObject attrs, string className) =>
        attrs["className"] = attrs["className"] is { } classes ? $"{classes.GetValue<string>()} {className}" : className;

    private void Audit(SourceBlock source, string markup, JsonArray differences, Block? matched, JsonArray adaptations)
    {
        var output = _converter.Convert(markup.Substring(source.Start, source.Length)).Blocks;
        if (output.Count != 1 || output[0].Type != source.Type)
        {
            differences.Add(new JsonObject { ["type"] = source.Type, ["offset"] = source.Start, ["kind"] = "block-shape-changed", ["outputTypes"] = Strings(output.Select(static item => item.Type)) });
        }
        if (matched?.Type != source.Type)
        {
            differences.Add(new JsonObject
            {
                ["type"] = source.Type,
                ["offset"] = source.Start,
                ["kind"] = "source-block-not-in-final-tree",
                ["sourceAttributes"] = source.Attributes.DeepClone(),
                ["reason"] = "源子块被转换器合入父块或改变结构；源属性未保证保留，不能按独立转换成功认定无损。",
            });
        }
        var block = matched?.Type == source.Type ? matched : null;
        var target = block?.Attrs is { } attrs ? JsonNode.Parse(attrs.GetRawText())!.AsObject() : new JsonObject();
        foreach (var (path, value) in Leaves(source.Attributes, ""))
        {
            if (adaptations.Any(item => item is JsonObject adaptation && adaptation["offset"]?.GetValue<int>() == source.Start && adaptation["sourcePath"]?.GetValue<string>() == path))
                continue;
            var candidates = Candidates(path).ToArray();
            if (candidates.Any(candidate => Equivalent(At(target, candidate), value)))
                continue;
            // metadata.name 提升成 SDK 的 Name；绑定声明转移到惰性字段，不是丢失。
            if (path == "metadata.name" && block?.Name == value?.ToString() || path.StartsWith("metadata.bindings.", StringComparison.Ordinal))
                continue;
            differences.Add(new JsonObject
            {
                ["type"] = source.Type,
                ["offset"] = source.Start,
                ["kind"] = "attribute-not-matched",
                ["path"] = path,
                ["source"] = value?.DeepClone(),
                ["candidatePaths"] = Strings(candidates),
            });
        }
    }

    private static IEnumerable<string> Candidates(string path)
    {
        yield return path;
        if (path.StartsWith("style.typography.", StringComparison.Ordinal))
        {
            var property = path["style.typography.".Length..];
            yield return property;
            if (property == "fontSize")
                yield return "customFontSize";
        }
        if (path.StartsWith("style.spacing.", StringComparison.Ordinal))
        {
            var pieces = path["style.spacing.".Length..].Split('.');
            var name = pieces[0] + (pieces.Length > 1 ? Upper(pieces[1]) : "");
            yield return name;
            yield return "custom" + Upper(name);
        }
        if (path.StartsWith("style.dimensions.", StringComparison.Ordinal))
            yield return path["style.dimensions.".Length..];
        if (path.StartsWith("style.border.", StringComparison.Ordinal))
        {
            yield return "border." + path["style.border.".Length..];
            var rest = path["style.border.".Length..];
            var separator = rest.IndexOf('.', StringComparison.Ordinal);
            var side = separator < 0 ? rest : rest[..separator];
            if (side is "top" or "right" or "bottom" or "left" or "radius")
                yield return "border" + Upper(side) + (separator < 0 ? "" : rest[separator..]);
        }
        if (path.StartsWith("style.elements.", StringComparison.Ordinal))
            yield return path["style.".Length..];
        if (path is "style.color.text" or "style.color.background")
        {
            var name = path["style.color.".Length..] + "Color";
            yield return name;
            yield return "custom" + Upper(name);
        }
        if (path == "style.color.gradient")
        {
            yield return "gradient";
            yield return "customGradient";
        }
        if (path == "align")
            yield return "blockWidth";
        if (path == "textAlign")
            yield return "align";
        if (path == "verticalAlignment")
            yield return "verticalAlign";
        if (path == "url")
            yield return "src";
        if (path.StartsWith("style.layout.", StringComparison.Ordinal))
        {
            var property = path["style.layout.".Length..];
            yield return "gridSpan." + property;
            yield return "gridPosition." + property;
            yield return "flexItem." + property;
        }
        if (path == "style.position.type")
            yield return "position";
        if (path == "style.shadow")
            yield return "shadow";
        if (path == "style.css")
            yield return "customCss";
        if (path == "id")
            yield return "media";
        if (path == "sizeSlug")
            yield return "size";
    }

    private static string Upper(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static bool Equivalent(JsonNode? target, JsonNode? source)
    {
        if (JsonNode.DeepEquals(target, source))
            return true;
        if (target is null || source is null)
            return false;
        var value = source.ToString();
        return target.ToString() == value || value.StartsWith("var:preset|", StringComparison.Ordinal) && target.ToString() == value[(value.LastIndexOf('|') + 1)..];
    }

    private static JsonNode? At(JsonNode node, string path)
    {
        JsonNode? current = node;
        foreach (var segment in path.Split('.'))
            current = current is JsonObject item ? item[segment] : null;
        return current;
    }

    private static IEnumerable<(string Path, JsonNode? Value)> Leaves(JsonObject node, string prefix)
    {
        foreach (var (key, value) in node)
        {
            var path = prefix.Length == 0 ? key : prefix + "." + key;
            if (value is JsonObject nested && nested.Count > 0)
            {
                foreach (var leaf in Leaves(nested, path))
                    yield return leaf;
            }
            else
            {
                yield return (path, value);
            }
        }
    }

    private void ValidateResources(Block block)
    {
        if (block.Type == "core/image" && block.GetString("src") is { } image && !image.StartsWith(ResourceRoot + "/", StringComparison.Ordinal))
            throw new InvalidDataException($"图片未指向稳定主题路由：{image}");
        if (block.Attrs is not { } attrs)
            return;
        foreach (Match match in AssetUrl().Matches(attrs.GetRawText()))
        {
            var relative = match.Groups[1].Value;
            if (relative.Contains("..", StringComparison.Ordinal) || !File.Exists(Path.Combine(sourceDirectory, "assets", relative.Replace('/', Path.DirectorySeparatorChar))))
                throw new InvalidDataException($"主题资源不存在：{relative}");
        }
    }

    private static void SetIds(IReadOnlyList<Block> blocks, string file, string prefix)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var path = prefix + "/" + i.ToString(CultureInfo.InvariantCulture);
            block.Id = BlockId(file, path, block.Type);
            SetIds(block.Children, file, path);
        }
    }

    private static string BlockId(string file, string path, string type) =>
        System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file + ":" + path + ":" + type)))[..32];

    private string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(outputDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
                return directory.FullName;
        }
        throw new InvalidDataException("输出目录必须位于 NetPress 仓库内。");
    }

    private static string[] Split(string? text) => text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray());
    private static void Increment(Dictionary<string, int> counts, string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
    private static JsonObject Counts(Dictionary<string, int> values) => new(values.OrderBy(static item => item.Key, StringComparer.Ordinal).Select(static pair => KeyValuePair.Create<string, JsonNode?>(pair.Key, JsonValue.Create(pair.Value))));

    [GeneratedRegex(@"^\s*\*\s*([A-Za-z ]+):\s*(.*?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    [GeneratedRegex(@"\Atwentytwentyfive/[a-z0-9-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PatternSlug();

    [GeneratedRegex(@"\Avar:preset\|color\|([a-z0-9][a-z0-9-]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPreset();

    [GeneratedRegex(@"<!--\s+(?<close>/)?wp:(?<name>[a-z][a-z0-9_/-]*)(?:\s+(?<attrs>\{.*?\}))?\s*(?<void>/)?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Delimiter();

    [GeneratedRegex("/_themes/twentytwentyfive/current/([^\\\"\\s<>]+)", RegexOptions.CultureInvariant)]
    private static partial Regex AssetUrl();

    private sealed record SourceFile(string Key, string Directory, string Name, string Markup, Dictionary<string, string> Headers);

    private sealed class SourceBlock(string type, JsonObject attributes, int start, int length, int[] indices)
    {
        internal string Type { get; } = type;
        internal JsonObject Attributes { get; } = attributes;
        internal int Start { get; } = start;
        internal int Length { get; set; } = length;
        internal int[] Indices { get; } = indices;
        internal int ChildCount { get; set; }
    }
}
