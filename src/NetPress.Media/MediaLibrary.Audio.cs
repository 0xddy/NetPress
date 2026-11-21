using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetPress.Contents;
using NetPress.Data.Entities;

namespace NetPress.Media;

public sealed partial class MediaLibrary
{
    private sealed record PreparedArtwork(MediaItem? Existing, ContentDraft? Pending, MediaFileRecord? File, IReadOnlyList<string> Created);

    /// <inheritdoc />
    public async Task<MediaItem?> EnsureAudioArtworkAsync(long id, CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(id, cancellationToken);
        if (item is null || !item.MimeType.StartsWith("audio/", StringComparison.Ordinal) || item.Artwork is not null || item.Size > _options.MaxSize)
            return item;
        var content = await _contents.GetAsync(id, cancellationToken);
        if (content is null || content.FeaturedMediaId is not null)
            return item;
        var store = _files.GetRequired(item.Storage);
        var source = await ReadAllAsync(store, item.Path, cancellationToken);
        if (source is null || AudioMetadataReader.Read(source, source.Length, item.MimeType, _time, cancellationToken)?.Cover is not { } bytes)
            return item;
        var created = new List<string>();
        var trackedBefore = _db.ChangeTracker.Entries<ContentRecord>().Select(static entry => entry.Entity).ToHashSet();
        var keepFiles = false;
        MediaItem? added = null;
        try
        {
            var prepared = await PrepareArtworkAsync(store, bytes, Path.GetFileNameWithoutExtension(item.FileName), item.AuthorId, created, cancellationToken);
            await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            var (cover, newCover) = await SaveArtworkAsync(store, prepared, created, cancellationToken);
            if (cover is null)
                return item;
            var saved = await _contents.SaveAsync(content.ToDraft() with { FeaturedMediaId = cover.Id }, cancellationToken);
            if (saved.Vetoed)
                return item;
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            keepFiles = true;
            added = newCover;
        }
        finally
        {
            if (!keepFiles)
            {
                foreach (var entry in _db.ChangeTracker.Entries<ContentRecord>().Where(entry => !trackedBefore.Contains(entry.Entity)).ToArray())
                    entry.State = EntityState.Detached;
                foreach (var file in created)
                    await TryDeleteAsync(store, file, CancellationToken.None);
            }
        }
        if (added is not null)
            await _hooks.DoAsync(MediaHooks.Uploaded, new MediaUploaded(added), cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    private async Task<(MediaItem? Cover, MediaItem? Added)> SaveArtworkAsync(IFileStore store, PreparedArtwork? artwork, List<string> created, CancellationToken cancellationToken)
    {
        if (artwork?.Pending is not { } pending)
            return (artwork?.Existing, null);
        var saved = await _contents.SaveAsync(pending, cancellationToken);
        if (!saved.Vetoed && saved.Content is { } content)
        {
            var row = artwork.File!;
            row.ContentId = content.Id;
            _db.MediaFiles.Add(row);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                var cover = Map(content, row);
                return (cover, cover);
            }
            finally
            {
                _db.Entry(row).State = EntityState.Detached;
            }
        }
        foreach (var file in artwork.Created)
        {
            await TryDeleteAsync(store, file, CancellationToken.None);
            created.Remove(file);
        }
        return (null, null);
    }

    private static MediaArtwork? ToArtwork(MediaItem? item) => item is null ? null : new MediaArtwork(item.Id, item.Url, item.Alt, item.Width, item.Height);

    private static ContentDraft WithAudioFields(ContentDraft draft, AudioMetadataReader.Metadata? audio)
    {
        if (audio is null)
            return draft;
        draft = WithAudioTags(draft, audio.Artist, audio.Album);
        var fields = draft.Fields.ToDictionary(StringComparer.Ordinal);
        if (audio.DurationSeconds is { } duration)
            fields[MediaContentType.DurationField] = JsonSerializer.SerializeToElement(duration, MediaJsonContext.Default.Double);
        if (audio.Year is { } year)
            fields[MediaContentType.YearField] = JsonSerializer.SerializeToElement(year, MediaJsonContext.Default.Int32);
        if (audio.TrackNumber is { } number)
            fields[MediaContentType.TrackNumberField] = JsonSerializer.SerializeToElement(number, MediaJsonContext.Default.String);
        if (audio.Genre is { } genre)
            fields[MediaContentType.GenreField] = JsonSerializer.SerializeToElement(genre, MediaJsonContext.Default.String);
        return draft with { Fields = fields };
    }

    /// <summary>沿经典上传的原生文案生成描述；作者显式传入的描述和普通上传不经过此入口。</summary>
    private string AudioDescription(string title, AudioMetadataReader.Metadata? metadata)
    {
        var parts = new List<string>
        {
            metadata switch
            {
                { Album: { } album, Artist: { } artist } => _translator["AudioUpload.TitleAlbumArtist", title, album, artist].Value,
                { Album: { } album } => _translator["AudioUpload.TitleAlbum", title, album].Value,
                { Artist: { } artist } => _translator["AudioUpload.TitleArtist", title, artist].Value,
                _ => _translator["AudioUpload.Title", title].Value,
            },
        };
        if (metadata?.Year is { } year)
            parts.Add(_translator["AudioUpload.Released", year].Value);
        if (metadata?.TrackNumber?.Split('/') is { Length: > 0 } numbers &&
            int.TryParse(numbers[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var track) && track > 0)
        {
            var display = track.ToString("N0", CultureInfo.CurrentCulture);
            parts.Add(numbers.Length > 1 && int.TryParse(numbers[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) && total > 0
                ? _translator["AudioUpload.TrackOf", display, total.ToString("N0", CultureInfo.CurrentCulture)].Value
                : _translator["AudioUpload.Track", display].Value);
        }
        if (metadata?.Genre is { } genreName)
            parts.Add(_translator["AudioUpload.Genre", genreName].Value);
        return string.Join(' ', parts);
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

    private async Task<PreparedArtwork?> PrepareArtworkAsync(IFileStore store, byte[]? bytes, string stem, long? authorId, List<string> created, CancellationToken cancellationToken)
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
            var path = await WriteOriginalAsync(store, stem + "-image", type.Extension, content, cancellationToken);
            coverCreated.Add(path);
            var derived = await DeriveAsync(store, bytes, type.Mime, path, cancellationToken, created: coverCreated);
            var pending = new ContentDraft(MediaContentType.Name)
            {
                Title = stem + "-image",
                Status = ContentStatus.Published,
                AuthorId = authorId,
            };
            var file = new MediaFileRecord
            {
                FileName = fileName,
                Storage = store.Name,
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
                    await TryDeleteAsync(store, file, CancellationToken.None);
            }
        }
    }
}
