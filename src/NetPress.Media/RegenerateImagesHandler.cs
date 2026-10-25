using NetPress.Jobs;

namespace NetPress.Media;

/// <summary>媒体的任务类型名。</summary>
public static class MediaJobs
{
    /// <summary>重做一条媒体的派生尺寸（负载是 <see cref="RegenerateImages"/>）：「媒体」设置改了之后给已有的图用。</summary>
    public const string Regenerate = "media.regenerate";

    /// <summary>最多尝试几次（含第一次）。</summary>
    public const int MaxAttempts = 3;
}

/// <summary>任务 <c>media.regenerate</c> 的负载。</summary>
/// <param name="MediaId">媒体（内容）ID。</param>
public sealed record RegenerateImages(long MediaId);

/// <summary>任务 <c>media.regenerate</c>：按当前「媒体」设置重做一条媒体的派生尺寸。媒体已删就什么都不做。</summary>
public sealed class RegenerateImagesHandler : IJobHandler<RegenerateImages>
{
    private readonly IMediaLibrary _media;

    /// <summary>创建。</summary>
    /// <param name="media">媒体库。</param>
    public RegenerateImagesHandler(IMediaLibrary media)
    {
        ArgumentNullException.ThrowIfNull(media);
        _media = media;
    }

    /// <inheritdoc />
    public async Task HandleAsync(RegenerateImages payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        await _media.RegenerateAsync(payload.MediaId, context.CancellationToken);
    }
}
