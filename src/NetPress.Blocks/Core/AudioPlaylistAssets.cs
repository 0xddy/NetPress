using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>按请求仅排队一次共享原生样式与带 CSP nonce 的播放列表适配器。</summary>
internal sealed class AudioPlaylistAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Styles = new(() => Read("NativeWaveform.css"));
    private static readonly Lazy<string> Script = new(() =>
    {
        var native = Read("NativeWaveform.js");
        const string export = "export { initWaveformPlayer };";
        var marker = native.LastIndexOf(export, StringComparison.Ordinal);
        if (marker < 0 || native[(marker + export.Length)..].Trim().Length != 0)
            throw new InvalidOperationException("The shared native player export boundary has changed.");
        return "(() => {\n" + native[..marker] + "\n" + Read("Playlist.js") + "\n})();";
    });
    private int _styles;
    private int _script;

    public void Enqueue(bool playlist)
    {
        if (services.GetService<IAssetQueue>() is not { } queue)
            return;
        if (Interlocked.Exchange(ref _styles, 1) == 0)
            queue.AddInlineStyle(Styles.Value);
        if (playlist && Interlocked.Exchange(ref _script, 1) == 0)
            queue.AddInlineScript(Script.Value);
    }

    private static string Read(string name)
    {
        using var stream = typeof(AudioPlaylistAssets).Assembly.GetManifestResourceStream("NetPress.Blocks." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
