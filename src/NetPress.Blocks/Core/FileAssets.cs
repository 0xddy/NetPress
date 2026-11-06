using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>文件样式与原生 PDF 浏览器能力检测只在当前请求排队一次。</summary>
internal sealed class FileAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() => Read("NetPress.Blocks.File.js"));
    private static readonly Lazy<string> Style = new(() => Read("NetPress.Blocks.File.css"));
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
        using var stream = typeof(FileAssets).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
