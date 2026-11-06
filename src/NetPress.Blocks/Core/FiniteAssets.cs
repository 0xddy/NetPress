using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>折叠容器与标签页共用一次资源排队；事件委托支持动态插入的内容。</summary>
internal sealed class FiniteAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() => Read("NetPress.Blocks.Finite.js"));
    private static readonly Lazy<string> Style = new(() => Read("NetPress.Blocks.Finite.css"));
    private int _enqueued;

    internal void Enqueue()
    {
        if (services.GetService<IAssetQueue>() is not { } queue || Interlocked.Exchange(ref _enqueued, 1) != 0)
            return;
        queue.AddInlineStyle(Style.Value);
        queue.AddInlineScript(Script.Value);
    }

    private static string Read(string name)
    {
        using var stream = typeof(FiniteAssets).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
