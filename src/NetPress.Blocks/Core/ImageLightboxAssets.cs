using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>仅在渲染可放大的图片时，把交互脚本加入当前请求带 CSP nonce 的页脚。</summary>
internal sealed class ImageLightboxAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(ImageLightboxAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.ImageLightbox.js")!;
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

/// <summary>仅在渲染访客子菜单时，把导航脚本加入当前请求带 CSP nonce 的页脚。</summary>
internal sealed class NavigationAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(NavigationAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.Navigation.js")!;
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
