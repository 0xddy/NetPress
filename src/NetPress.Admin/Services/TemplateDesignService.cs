using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>整页设计使用模板专用样板，独立于普通区块插入器。</summary>
internal sealed class TemplateDesignService(IEnumerable<IBlockPatternSource> sources, IBlockPatternRegistry? registry = null)
{
    internal async Task<IReadOnlyList<BlockPattern>> ListAsync(string path, bool creating, CancellationToken cancellationToken)
    {
        var slug = Path.GetFileNameWithoutExtension(path);
        bool Matches(BlockPattern pattern) => !pattern.Content.IsEmpty && pattern.TemplateTypes.Any(type =>
            creating ? slug.StartsWith(type, StringComparison.Ordinal) : slug == type);

        var designs = registry?.All.Where(Matches).ToList() ?? [];
        foreach (var source in sources)
        {
            designs.AddRange((await source.GetPatternsAsync(cancellationToken).ConfigureAwait(false)).Where(Matches));
        }

        return [.. designs.DistinctBy(static pattern => pattern.Name, StringComparer.Ordinal)];
    }

    internal static JsonArray Write(IReadOnlyList<BlockPattern> designs, VisualTemplateDocument document) =>
        new([.. designs.Select(pattern => new JsonObject
        {
            ["name"] = pattern.Name,
            ["title"] = pattern.Title,
            ["description"] = pattern.Description,
            ["categories"] = new JsonArray([.. pattern.Categories.Select(static category => JsonValue.Create(category))]),
            ["keywords"] = new JsonArray([.. pattern.Keywords.Select(static keyword => JsonValue.Create(keyword))]),
            ["source"] = pattern.Source == BlockPatternSource.Theme ? "theme" : "plugin",
            ["synced"] = false,
            ["id"] = null,
            ["viewportWidth"] = pattern.ViewportWidth,
            ["content"] = JsonNode.Parse(Body(pattern, document).ToJson()),
        })]);

    private static BlockTree Body(BlockPattern pattern, VisualTemplateDocument document)
    {
        if (document.Frame != "twentytwentyfive")
            return pattern.Content;

        // 二〇二五的访客样式与跳转链接使用同一个 #main 外壳，整页样板已包含各自的页眉与页脚。
        return new BlockTree
        {
            IgnoredHookedBlocks = pattern.Content.IgnoredHookedBlocks,
            Blocks = [new Block
            {
                Id = "np-template-main",
                Type = "core/group",
                Attrs = JsonSerializer.SerializeToElement(new { anchor = "main", className = "np-template-main" }),
                Children = pattern.Content.Blocks,
            }],
        };
    }
}
