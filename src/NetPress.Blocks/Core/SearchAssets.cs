using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>展开式搜索按请求仅排队一次带 CSP nonce 的访客脚本。</summary>
internal sealed class SearchAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(SearchAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.Search.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private int _enqueued;

    public void Enqueue()
    {
        if (services.GetService<IAssetQueue>() is { } queue && Interlocked.Exchange(ref _enqueued, 1) == 0)
            queue.AddInlineScript(Script.Value);
    }
}
