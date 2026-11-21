namespace NetPress.Media;

public sealed partial class MediaLibrary
{
    private const string AnimatedVideo = "@animated-video";
    private const string AnimatedPoster = "@animated-poster";

    private async Task DeriveAnimationAsync(IFileStore store, ReadOnlyMemory<byte> content, string path, Dictionary<string, MediaVariant> variants,
        List<string> created, CancellationToken cancellationToken)
    {
        if (!_options.AllowedTypes.Contains("video/mp4") || !_options.AllowedTypes.Contains("image/jpeg"))
        {
            return;
        }

        try
        {
            var animation = await GifVideoTranscoder.ConvertAsync(content, _options.MaxSize, cancellationToken);
            if (animation is null)
            {
                return;
            }

            var stem = path[..path.LastIndexOf('.')];
            using var video = new MemoryStream(animation.Video, writable: false);
            var videoPath = await WriteNewAsync(store, stem + "-animated.mp4", video, cancellationToken);
            created.Add(videoPath);
            variants.Add(AnimatedVideo, new MediaVariant(videoPath, animation.Width, animation.Height, "video/mp4"));

            using var poster = new MemoryStream(animation.Poster, writable: false);
            var posterPath = await WriteNewAsync(store, stem + "-animated.jpg", poster, cancellationToken);
            created.Add(posterPath);
            variants.Add(AnimatedPoster, new MediaVariant(posterPath, animation.Width, animation.Height, "image/jpeg"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MediaLog.AnimationFailed(_logger, ex, path);
        }
    }

    private static void KeepAnimation(string stored, Dictionary<string, MediaVariant> variants)
    {
        var previous = DeserializeVariants(stored);
        foreach (var name in new[] { AnimatedVideo, AnimatedPoster })
        {
            if (previous.TryGetValue(name, out var companion))
            {
                variants[name] = companion;
            }
        }
    }
}
