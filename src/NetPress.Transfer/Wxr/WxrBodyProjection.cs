using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NetPress.Blocks;
using NetPress.Transfer.Html;

namespace NetPress.Transfer.Wxr;

// 把公开正文和私有备份绑定在同一次导出。指纹只用于比对，无需再保存一份正文。
internal sealed record WxrBodyProjection(int Version, string? Html, string? Snapshot, WxrBlockProjection?[]? Roots)
{
    private const int CurrentVersion = 1;

    public static string Create(HtmlBlockConverter converter, BlockTree tree, string snapshot, string html, IReadOnlyList<int> offsets)
    {
        var roots = new WxrBlockProjection?[tree.Blocks.Count];
        for (var i = 0; i < roots.Length; i++)
        {
            var start = Math.Min(offsets[i], html.Length);
            var end = i + 1 < offsets.Count ? Math.Min(offsets[i + 1], html.Length) : html.Length;
            var (converted, markup) = Capture(converter, html[start..end]);
            if (converted.Blocks.Count == 1)
                roots[i] = Describe(tree.Blocks[i], converted.Blocks[0], markup);
        }

        var projection = new WxrBodyProjection(CurrentVersion, Digest(html), Digest(snapshot), roots);
        return JsonSerializer.Serialize(projection, WxrBodyProjectionJson.Default.WxrBodyProjection);
    }

    public static WxrBodyProjection? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            var projection = JsonSerializer.Deserialize(json, WxrBodyProjectionJson.Default.WxrBodyProjection);
            return projection is { Version: CurrentVersion, Html.Length: 64, Snapshot.Length: 64, Roots: not null } ? projection : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool MatchesHtml(string html) => Html == Digest(html);

    public bool MatchesSnapshot(string snapshot) => Snapshot == Digest(snapshot);

    public BlockTree Merge(HtmlBlockConverter converter, BlockTree snapshot, string source, string rewritten, HtmlConvertOptions options)
    {
        // 比对来源标记，保存经过本站地址与引用映射的区块。
        var sameSource = source == rewritten;
        var (current, markup) = Capture(converter, source, sameSource ? options : null);
        var mapped = sameSource ? current : converter.Convert(rewritten, options);
        if (Roots?.Length != snapshot.Blocks.Count || mapped.IsEmpty)
            return mapped;

        return new BlockTree
        {
            Blocks = MergeChildren(Roots, snapshot.Blocks, current.Blocks, mapped.Blocks, markup),
            IgnoredHookedBlocks = snapshot.IgnoredHookedBlocks,
        };
    }

    private static (BlockTree Tree, Dictionary<Block, Markup> Markup) Capture(HtmlBlockConverter converter, string html, HtmlConvertOptions? options = null)
    {
        var markup = new Dictionary<Block, Markup>();
        var tree = converter.Convert(html, options, (block, full, shell) => markup[block] = new Markup(Digest(full), shell is null ? null : Digest(shell)));
        return (tree, markup);
    }

    private static WxrBlockProjection? Describe(Block snapshot, Block converted, Dictionary<Block, Markup> markup)
    {
        if (snapshot.Type != converted.Type || !markup.TryGetValue(converted, out var saved))
            return null;

        if (saved.Shell is null || !SameTypes(snapshot.Children, converted.Children))
            return new WxrBlockProjection(saved.Full, null, null);

        var children = new WxrBlockProjection?[snapshot.Children.Count];
        for (var i = 0; i < children.Length; i++)
            children[i] = Describe(snapshot.Children[i], converted.Children[i], markup);
        return new WxrBlockProjection(saved.Full, saved.Shell, children);
    }

    private static IReadOnlyList<Block> MergeChildren(WxrBlockProjection?[] previous, IReadOnlyList<Block> snapshot, IReadOnlyList<Block> current,
        IReadOnlyList<Block> mapped, Dictionary<Block, Markup> markup)
    {
        if (!SameTypes(current, mapped))
            return mapped;

        var output = mapped.ToArray();
        var used = new bool[previous.Length];
        var matched = new bool[current.Count];
        Match(containers: false);
        Match(containers: true);
        return output;

        void Match(bool containers)
        {
            // 同层只配对唯一指纹，保留公开正文当前的顺序。
            var oldKeys = UniqueKeys(previous.Length, i => used[i] ? null : containers ? previous[i]?.Shell : previous[i]?.Full);
            var newKeys = UniqueKeys(current.Count, i => !matched[i] && markup.TryGetValue(current[i], out var item) ? containers ? item.Shell : item.Full : null);
            foreach (var (key, target) in newKeys)
            {
                if (!oldKeys.TryGetValue(key, out var origin) || snapshot[origin].Type != current[target].Type)
                    continue;

                var block = snapshot[origin];
                if (containers)
                {
                    if (previous[origin]?.Children is not { } children || children.Length != block.Children.Count)
                        continue;
                    block.Children = MergeChildren(children, block.Children, current[target].Children, mapped[target].Children, markup);
                }
                output[target] = block;
                used[origin] = true;
                matched[target] = true;
            }
        }
    }

    private static Dictionary<string, int> UniqueKeys(int count, Func<int, string?> getKey) =>
        Enumerable.Range(0, count).Select(i => (Key: getKey(i), Index: i)).Where(static item => !string.IsNullOrEmpty(item.Key))
            .GroupBy(static item => item.Key!, StringComparer.Ordinal).Where(static group => group.Count() == 1)
            .ToDictionary(static group => group.Key, static group => group.First().Index, StringComparer.Ordinal);

    private static bool SameTypes(IReadOnlyList<Block> first, IReadOnlyList<Block> second) =>
        first.Count == second.Count && first.Zip(second).All(static pair => pair.First.Type == pair.Second.Type);

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))));

    private readonly record struct Markup(string Full, string? Shell);
}

internal sealed record WxrBlockProjection(string Full, string? Shell, WxrBlockProjection?[]? Children);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WxrBodyProjection))]
internal sealed partial class WxrBodyProjectionJson : JsonSerializerContext;
