using System.ComponentModel;
using System.Diagnostics;
using SkiaSharp;

namespace NetPress.Media;

/// <summary>有可用编码器时，为不透明的多帧 GIF 生成静音 MP4 和首帧海报。</summary>
internal static class GifVideoTranscoder
{
    private const long MaxDecodedPixels = 80_000_000;

    public static async Task<GifVideo?> ConvertAsync(ReadOnlyMemory<byte> gif, long maxBytes, CancellationToken cancellationToken)
    {
        using var data = SKData.CreateCopy(gif.Span);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.FrameCount < 2 ||
            (long)codec.Info.Width * codec.Info.Height * codec.FrameCount > MaxDecodedPixels ||
            codec.FrameInfo.Any(static frame => frame.AlphaType != SKAlphaType.Opaque))
        {
            return null;
        }

        using var first = SKBitmap.Decode(codec);
        using var poster = first?.Encode(SKEncodedImageFormat.Jpeg, 85);
        if (poster is null || poster.Size > maxBytes)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var mp4 = await EncodeAsync(gif, maxBytes, timeout.Token);
        cancellationToken.ThrowIfCancellationRequested();
        return mp4 is null ? null : new GifVideo(mp4, poster.ToArray(), codec.Info.Width, codec.Info.Height);
    }

    private static async Task<byte[]?> EncodeAsync(ReadOnlyMemory<byte> gif, long maxBytes, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        string[] args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "pipe",
            "-f", "gif", "-ignore_loop", "1", "-i", "pipe:0", "-an", "-fps_mode", "passthrough",
            "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-threads", "2",
            "-preset", "fast", "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", "pipe:1"];
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return null;
            }
        }
        catch (Win32Exception)
        {
            // 无宿主编码器时，原 GIF 仍可正常上传、插入及播放。
            return null;
        }

        using var registration = cancellationToken.Register(() => Stop(process));
        try
        {
            var input = WriteInputAsync(process, gif, cancellationToken);
            var output = ReadOutputAsync(process, maxBytes, cancellationToken);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
            await Task.WhenAll(input, output, errors, process.WaitForExitAsync(cancellationToken));
            return process.ExitCode == 0 ? await output : null;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            Stop(process);
        }
    }

    private static async Task WriteInputAsync(Process process, ReadOnlyMemory<byte> gif, CancellationToken cancellationToken)
    {
        await using var stream = process.StandardInput.BaseStream;
        await stream.WriteAsync(gif, cancellationToken);
    }

    private static async Task<byte[]?> ReadOutputAsync(Process process, long maxBytes, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var stream = process.StandardOutput.BaseStream;
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + read > maxBytes)
            {
                Stop(process);
                return null;
            }
            output.Write(buffer, 0, read);
        }

        return output.Length > 0 ? output.ToArray() : null;
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // 进程可能在检查状态后自行退出。
        }
    }
}

internal sealed record GifVideo(byte[] Video, byte[] Poster, int Width, int Height);
