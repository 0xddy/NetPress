using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetPress.Contents;
using NetPress.Data.Entities;

namespace NetPress.Media;

public sealed partial class MediaLibrary
{
    private sealed record PreparedArtwork(MediaItem? Existing, ContentDraft? Pending, MediaFileRecord? File, IReadOnlyList<string> Created);

    private static MediaArtwork? ToArtwork(MediaItem? item) => item is null ? null : new MediaArtwork(item.Id, item.Url, item.Alt, item.Width, item.Height);

    private static ContentDraft WithAudioFields(ContentDraft draft, AudioMetadataReader.Metadata? audio)
    {
        if (audio is null)
            return draft;
        draft = WithAudioTags(draft, audio.Artist, audio.Album);
        if (audio.DurationSeconds is not { } duration)
            return draft;
        var fields = draft.Fields.ToDictionary(StringComparer.Ordinal);
        fields[MediaContentType.DurationField] = JsonSerializer.SerializeToElement(duration, MediaJsonContext.Default.Double);
        return draft with { Fields = fields };
    }

    private static ContentDraft WithAudioTags(ContentDraft draft, string? artist, string? album)
    {
        if (artist is null && album is null)
            return draft;
        var fields = draft.Fields.ToDictionary(StringComparer.Ordinal);
        Set(MediaContentType.ArtistField, artist);
        Set(MediaContentType.AlbumField, album);
        return draft with { Fields = fields };

        void Set(string name, string? value)
        {
            if (value is null)
                return;
            if (string.IsNullOrWhiteSpace(value))
                fields.Remove(name);
            else
                fields[name] = JsonSerializer.SerializeToElement(value.Trim(), MediaJsonContext.Default.String);
        }
    }

    private async Task<PreparedArtwork?> PrepareArtworkAsync(byte[]? bytes, string stem, long? authorId, List<string> created, CancellationToken cancellationToken)
    {
        if (bytes is not { Length: > 0 and <= 4 * 1024 * 1024 } || _resizer is null)
            return null;
        if (MediaSniffer.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, MediaSniffer.HeaderLength))) is not { } type
            || !type.Mime.StartsWith("image/", StringComparison.Ordinal) || !_options.AllowedTypes.Contains(type.Mime) || !_resizer.Supports(type.Mime))
        {
            return null;
        }
        // 在解码之前先约束像素数量；不采信标签声称的图片 MIME、文件名或路径。
        if (MediaSniffer.ReadDimensions(bytes, type.Mime) is not { Width: > 0 and <= 8192, Height: > 0 and <= 8192 } dimensions
            || (long)dimensions.Width * dimensions.Height > 16 * 1024 * 1024)
        {
            return null;
        }
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var existingId = await (from file in _db.MediaFiles.AsNoTracking()
                                join content in _db.Contents.AsNoTracking() on file.ContentId equals content.Id
                                where file.Sha256 == sha256 && file.MimeType == type.Mime
                                    && content.Type == MediaContentType.Name && content.Status == ContentStatus.Published
                                orderby file.ContentId
                                select (long?)file.ContentId).FirstOrDefaultAsync(cancellationToken);
        if (existingId is { } id && await GetAsync(id, cancellationToken) is { } existing)
            return new PreparedArtwork(existing, null, null, []);

        var coverCreated = new List<string>();
        try
        {
            // 探针也解码实际像素，截断/伪造头部不会产生封面附件。
            var probe = await _resizer.ResizeAsync(bytes, type.Mime, [new ImageSize("audio-cover-probe", 1, 1, false)], cancellationToken);
            if (probe.SourceWidth <= 0 || probe.SourceHeight <= 0)
                return null;
            var fileName = stem + "-image." + type.Extension;
            var uploading = new MediaUploading(fileName, type.Mime, bytes.Length, authorId);
            await _hooks.DoAsync(MediaHooks.Uploading, uploading, cancellationToken);
            if (uploading.IsVetoed)
                return null;
            using var content = new MemoryStream(bytes, writable: false);
            var path = await WriteOriginalAsync(stem + "-image", type.Extension, content, cancellationToken);
            coverCreated.Add(path);
            var derived = await DeriveAsync(_store, bytes, type.Mime, path, cancellationToken, created: coverCreated);
            var pending = new ContentDraft(MediaContentType.Name)
            {
                Title = stem + "-image",
                Status = ContentStatus.Published,
                AuthorId = authorId,
            };
            var file = new MediaFileRecord
            {
                FileName = fileName,
                Storage = _store.Name,
                Path = path,
                MimeType = type.Mime,
                Size = bytes.Length,
                Width = probe.SourceWidth,
                Height = probe.SourceHeight,
                Sha256 = sha256,
                Alt = "",
                Variants = SerializeVariants(derived.Variants),
            };
            created.AddRange(coverCreated);
            return new PreparedArtwork(null, pending, file, coverCreated);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            MediaLog.ArtworkFailed(_logger, ex, stem);
            return null;
        }
        finally
        {
            // 已交给外层事务的文件由 UploadAsync 负责；准备阶段失败的文件在这里清理。
            foreach (var file in coverCreated)
            {
                if (!created.Contains(file, StringComparer.Ordinal))
                    await TryDeleteAsync(_store, file, CancellationToken.None);
            }
        }
    }
}
