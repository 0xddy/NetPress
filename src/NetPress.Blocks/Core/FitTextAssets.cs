using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>文本适应测量器与访客观察器，按请求只排队一次。</summary>
internal sealed class FitTextAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(FitTextAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.FitText.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private int _enqueued;
    private readonly HashSet<Block> _seen = new(ReferenceEqualityComparer.Instance);

    /// <summary>缓存父块也会带回完整原树；每个节点每请求最多检查一次。</summary>
    public void EnqueueFor(Block block, IBlockRegistry registry)
    {
        if (_enqueued != 0 || services.GetService<IAssetQueue>() is not { } queue)
            return;
        var pending = new Stack<Block>();
        pending.Push(block);
        while (pending.TryPop(out var current))
        {
            if (!_seen.Add(current) || BlockVisibilitySupport.IsOmitted(current))
                continue;
            if (registry.Find(current.Type) is { } definition && BlockTypography.Fits(definition.Supports, current.Attrs ?? default))
            {
                if (Interlocked.Exchange(ref _enqueued, 1) == 0)
                    queue.AddInlineScript(Script.Value);
                return;
            }
            foreach (var child in current.Children)
                pending.Push(child);
        }
    }
}
