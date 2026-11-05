using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>术语或日期归档下拉框共用一次带 CSP nonce 的访客导航脚本。</summary>
internal sealed class CategoriesAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(CategoriesAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.Categories.js")!;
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
