using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>本站文章嵌入的高度和链接消息在当前文档统一校验，局部翻页后继续可用。</summary>
internal sealed class EmbedAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(EmbedAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.Embed.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private static readonly Lazy<string> SocialScript = new(() =>
    {
        using var stream = typeof(EmbedAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.SocialEmbed.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private int _enqueued;
    private int _socialEnqueued;

    internal void Enqueue()
    {
        if (services.GetService<IAssetQueue>() is not { } queue || Interlocked.Exchange(ref _enqueued, 1) != 0)
            return;
        queue.AddInlineStyle(".np-embed--wordpress iframe{max-width:100%;aspect-ratio:auto;border:0}" +
            ".np-embed--wordpress.np-embed--responsive iframe{width:100%;height:auto;aspect-ratio:var(--np-embed-ratio,16/9)}" +
            ".np-embed figcaption{margin-top:.5em}");
        queue.AddInlineScript(Script.Value);
    }

    internal void EnqueueSocial()
    {
        if (services.GetService<IAssetQueue>() is not { } queue || Interlocked.Exchange(ref _socialEnqueued, 1) != 0)
            return;
        queue.AddInlineScript(SocialScript.Value);
    }
}
