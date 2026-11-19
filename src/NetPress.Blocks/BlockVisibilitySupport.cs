using System.Text.Json;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NetPress.Blocks;

/// <summary>WordPress 式区块可见性：完全省略与按设备隐藏使用不同的输出路径。</summary>
internal static class BlockVisibilitySupport
{
    // 沿用 WordPress 默认断点，三个区间不重叠；三项全选仍保留 HTML。
    internal const string Css = "@media(width <= 480px){.np-block-hidden-mobile{display:none!important}}"
        + "@media(480px < width <= 782px){.np-block-hidden-tablet{display:none!important}}"
        + "@media(width > 782px){.np-block-hidden-desktop{display:none!important}}";

    internal static bool IsOmitted(Block block) => block.Visibility is { ValueKind: JsonValueKind.False };

    internal static IReadOnlyList<string> HiddenViewports(Block block)
    {
        if (block.Visibility is not { ValueKind: JsonValueKind.Object } visibility
            || !visibility.TryGetProperty("viewport", out var viewport)
            || viewport.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return [.. ((string[])["desktop", "tablet", "mobile"])
            .Where(name => viewport.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False)];
    }

    /// <summary>缓存命中时子区块不会重跑渲染，仍按原树收集其响应式样式。</summary>
    internal static bool NeedsStyle(Block block, IBlockRegistry registry)
        => !IsOmitted(block) && ((registry.Find(block.Type)?.Supports.Visibility == true && HiddenViewports(block).Count > 0)
            || block.Children.Any(child => NeedsStyle(child, registry)));

    /// <summary>与 WordPress 一样把隐藏类加到第一个根元素，不增加影响布局的包装。</summary>
    internal static Html Apply(Html html, Block block, bool preview = false)
    {
        var viewports = HiddenViewports(block);
        var omittedPreview = preview && IsOmitted(block);
        if ((!omittedPreview && viewports.Count == 0) || string.IsNullOrEmpty(html.Value))
        {
            return html;
        }

        var parser = new HtmlParser();
        using var document = parser.ParseDocument("");
        var nodes = parser.ParseFragment(html.Value, document.Body!);
        if (nodes.OfType<IElement>().FirstOrDefault() is not { } root)
        {
            return html;
        }

        foreach (var viewport in viewports)
        {
            root.ClassList.Add("np-block-hidden-" + viewport);
        }

        if (omittedPreview)
        {
            root.ClassList.Add("np-block-omitted");
        }

        // 隐藏图片不应抢占首屏图片的下载优先级。
        foreach (var image in root.QuerySelectorAll("img").Prepend(root).Where(element => element.LocalName == "img"))
        {
            image.SetAttribute("fetchpriority", "auto");
        }

        return new Html(string.Concat(nodes.Select(node => node.ToHtml())));
    }

    /// <summary>自动摘要跳过完全省略的区块及其子树；设备隐藏的文字仍属于发布内容。</summary>
    internal static IEnumerable<Block> PublishedBlocks(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (IsOmitted(block))
            {
                continue;
            }

            yield return block;
            foreach (var child in PublishedBlocks(block.Children))
            {
                yield return child;
            }
        }
    }
}
