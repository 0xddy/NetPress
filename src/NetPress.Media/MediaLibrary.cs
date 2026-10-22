using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;

namespace NetPress.Media;

/// <summary>
/// <see cref="IMediaLibrary"/> 的实现，请求作用域。上传：读入 → 按魔数识别类型并校验 → 哈希与宽高 → <c>Media.Uploading</c>（可否决）→
/// 写存储 → 建 <c>media</c> 内容（经 <see cref="IContentStore"/>，走钩子）与 <c>media_files</c> 行 → <c>Media.Uploaded</c>。
/// </summary>
public sealed class MediaLibrary : IMediaLibrary
{
    private const int MaxBaseNameLength = 80;

    private readonly NetPressDbContext _db;
    private readonly IFileStore _store;
    private readonly IContentStore _contents;
    private readonly IHooks _hooks;
    private readonly TimeProvider _time;
    private readonly MediaOptions _options;
    private readonly ILogger<MediaLibrary> _logger;

    /// <summary>创建媒体库。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="store">文件存储。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="options">选项。</param>
    /// <param name="logger">日志。</param>
    public MediaLibrary(NetPressDbContext db, IFileStore store, IContentStore contents, IHooks hooks, TimeProvider timeProvider, MediaOptions options, ILogger<MediaLibrary> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _store = store;
        _contents = contents;
        _hooks = hooks;
        _time = timeProvider;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<MediaSaveResult> UploadAsync(MediaUpload upload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var originalName = Path.GetFileName(upload.FileName.Replace('\\', '/'));
        var stem = SanitizeStem(Path.GetFileNameWithoutExtension(originalName));

        // 读入（上限之内）
        using var buffer = new MemoryStream();
        var limit = _options.MaxSize;
        var chunk = new byte[81920];
        int read;
        while ((read = await upload.Content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return Reject(originalName, $"文件超过 {limit / (1024 * 1024)} MB");
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            return Reject(originalName, "文件是空的");
        }

        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        var detected = MediaSniffer.Detect(bytes[..Math.Min(bytes.Length, MediaSniffer.HeaderLength)]);
        if (detected is not { } type)
        {
            return Reject(originalName, "无法识别的文件类型");
        }

        if (type.Mime == "image/svg+xml" && !_options.AllowSvg)
        {
            return Reject(originalName, "默认不允许上传 SVG（Media:AllowSvg）");
        }

        if (!_options.AllowedTypes.Contains(type.Mime) && !(type.Mime == "image/svg+xml" && _options.AllowSvg))
        {
            return Reject(originalName, $"不允许上传 {type.Mime}");
        }

        var fileName = stem + "." + type.Extension;
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var dimensions = MediaSniffer.ReadDimensions(bytes, type.Mime);

        var uploading = new MediaUploading(fileName, type.Mime, buffer.Length, upload.AuthorId);
        await _hooks.DoAsync(MediaHooks.Uploading, uploading, cancellationToken);
        if (uploading.IsVetoed)
        {
            return MediaSaveResult.Rejected(uploading.VetoReasons);
        }

        var path = await UniquePathAsync(stem, type.Extension, cancellationToken);
        buffer.Position = 0;
        await _store.SaveAsync(path, buffer, cancellationToken);

        var saved = await _contents.SaveAsync(new ContentDraft(MediaContentType.Name)
        {
            Title = string.IsNullOrWhiteSpace(upload.Title) ? Path.GetFileNameWithoutExtension(originalName) : upload.Title.Trim(),
            Status = ContentStatus.Published,
            AuthorId = upload.AuthorId,
        }, cancellationToken);
        if (saved.Vetoed)
        {
            await _store.DeleteAsync(path, cancellationToken);
            return MediaSaveResult.Rejected(saved.Messages);
        }

        var row = new MediaFileRecord
        {
            ContentId = saved.Content!.Id,
            FileName = fileName,
            Storage = _store.Name,
            Path = path,
            MimeType = type.Mime,
            Size = buffer.Length,
            Width = dimensions?.Width,
            Height = dimensions?.Height,
            Sha256 = sha256,
            Alt = upload.Alt?.Trim() ?? "",
            Caption = string.IsNullOrWhiteSpace(upload.Caption) ? null : upload.Caption.Trim(),
            Variants = "{}",
        };
        _db.MediaFiles.Add(row);
        await _db.SaveChangesAsync(cancellationToken);
        _db.Entry(row).State = EntityState.Detached;

        var item = Map(saved.Content, row);
        MediaLog.Uploaded(_logger, item.Id, item.Path, item.MimeType, item.Size);
        await _hooks.DoAsync(MediaHooks.Uploaded, new MediaUploaded(item), cancellationToken);
        return MediaSaveResult.Saved(item);
    }

    /// <inheritdoc />
    public async Task<MediaItem?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var all = await ForIdsAsync([id], cancellationToken);
        return all.GetValueOrDefault(id);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, MediaItem>> ForIdsAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new Dictionary<long, MediaItem>();
        if (ids.Count == 0)
        {
            return result;
        }

        var distinct = ids.Distinct().ToList();
        var files = await _db.MediaFiles.AsNoTracking().Where(f => distinct.Contains(f.ContentId)).ToDictionaryAsync(static f => f.ContentId, cancellationToken);
        if (files.Count == 0)
        {
            return result;
        }

        var contents = await _contents.QueryAsync(new ContentQuery { Ids = [.. files.Keys], Types = [MediaContentType.Name], PageSize = Math.Min(files.Count, ContentQuery.MaxPageSize) }, cancellationToken);
        foreach (var content in contents.Items)
        {
            result[content.Id] = Map(content, files[content.Id]);
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<MediaPage> QueryAsync(MediaQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, MediaQuery.MaxPageSize);
        var source = _db.Contents.AsNoTracking()
            .Where(c => c.Type == MediaContentType.Name)
            .Join(_db.MediaFiles.AsNoTracking(), static c => c.Id, static f => f.ContentId, static (c, f) => new { Content = c, File = f });
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + EscapeLike(query.Search.Trim()) + "%";
            source = source.Where(x => EF.Functions.Like(x.Content.Title, pattern, "\\") || EF.Functions.Like(x.File.FileName, pattern, "\\"));
        }

        if (!string.IsNullOrEmpty(query.MimePrefix))
        {
            var prefix = query.MimePrefix;
            source = source.Where(x => x.File.MimeType.StartsWith(prefix));
        }

        if (query.AuthorId is { } authorId)
        {
            source = source.Where(x => x.Content.AuthorId == authorId);
        }

        var total = await source.CountAsync(cancellationToken);
        var ids = await source.OrderByDescending(static x => x.Content.CreatedAt).ThenByDescending(static x => x.Content.Id).Skip((page - 1) * size).Take(size).Select(static x => x.Content.Id).ToListAsync(cancellationToken);
        var items = await ForIdsAsync(ids, cancellationToken);
        return new MediaPage([.. ids.Where(items.ContainsKey).Select(id => items[id])], page, size, total);
    }

    /// <inheritdoc />
    public async Task<MediaItem> UpdateAsync(long id, string? title = null, string? alt = null, string? caption = null, CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(id, cancellationToken) ?? throw new ContentNotFoundException(id);
        if (title is not null && !string.IsNullOrWhiteSpace(title) && title.Trim() != item.Title)
        {
            var content = (await _contents.GetAsync(id, cancellationToken))!;
            var result = await _contents.SaveAsync(content.ToDraft() with { Title = title.Trim() }, cancellationToken);
            if (result.Vetoed)
            {
                throw new ContentException("改标题被否决：" + string.Join("；", result.Messages));
            }
        }

        if (alt is not null || caption is not null)
        {
            var row = await _db.MediaFiles.SingleAsync(f => f.ContentId == id, cancellationToken);
            if (alt is not null)
            {
                row.Alt = alt.Trim();
            }

            if (caption is not null)
            {
                row.Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
            }

            await _db.SaveChangesAsync(cancellationToken);
            _db.Entry(row).State = EntityState.Detached;
        }

        return (await GetAsync(id, cancellationToken))!;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(id, cancellationToken);
        if (item is null)
        {
            return false;
        }

        foreach (var path in item.Variants.Values.Select(static v => v.Path).Append(item.Path))
        {
            try
            {
                await _store.DeleteAsync(path, cancellationToken);
            }
            catch (IOException ex)
            {
                MediaLog.DeleteFileFailed(_logger, ex, path);
            }
            catch (UnauthorizedAccessException ex)
            {
                MediaLog.DeleteFileFailed(_logger, ex, path);
            }
        }

        await _db.Contents.Where(c => c.FeaturedMediaId == id).ExecuteUpdateAsync(s => s.SetProperty(static c => c.FeaturedMediaId, (long?)null), cancellationToken);
        await _contents.DeleteAsync(id, cancellationToken);
        MediaLog.Deleted(_logger, id, item.Path);
        await _hooks.DoAsync(MediaHooks.Deleted, item, cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public string UrlFor(MediaItem item, string? size = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return size is not null && item.Variants.TryGetValue(size, out var variant) ? _store.PublicUrl(variant.Path) : item.Url;
    }

    private MediaItem Map(Content content, MediaFileRecord file) => new()
    {
        Id = content.Id,
        Uid = content.Uid,
        Title = content.Title,
        Alt = file.Alt,
        Caption = file.Caption,
        FileName = file.FileName,
        Storage = file.Storage,
        Path = file.Path,
        MimeType = file.MimeType,
        Size = file.Size,
        Width = file.Width,
        Height = file.Height,
        Sha256 = file.Sha256,
        FocalPoint = file.FocalX is { } x && file.FocalY is { } y ? (x, y) : null,
        Variants = DeserializeVariants(file.Variants),
        AuthorId = content.AuthorId,
        Url = _store.PublicUrl(file.Path),
        CreatedAt = content.CreatedAt,
    };

    private MediaSaveResult Reject(string fileName, string reason)
    {
        MediaLog.Rejected(_logger, fileName, reason);
        return MediaSaveResult.Rejected([reason]);
    }

    /// <summary><c>{yyyy}/{MM}/{stem}.{ext}</c>，同名加 <c>-2</c>、<c>-3</c>……（库里与存储里都查）。</summary>
    private async Task<string> UniquePathAsync(string stem, string extension, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var folder = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy}/{now:MM}/");
        var candidate = folder + stem + "." + extension;
        for (var i = 2; await _db.MediaFiles.AsNoTracking().AnyAsync(f => f.Path == candidate, cancellationToken) || await _store.ExistsAsync(candidate, cancellationToken); i++)
        {
            candidate = folder + stem + "-" + i.ToString(CultureInfo.InvariantCulture) + "." + extension;
        }

        return candidate;
    }

    /// <summary>文件名主干：小写，只留字母、数字、汉字、连字符与下划线，其它换成连字符。</summary>
    private static string SanitizeStem(string name)
    {
        var builder = new StringBuilder(name.Length);
        var lastDash = true;
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '_' || (c >= '一' && c <= '鿿'))
            {
                builder.Append(c);
                lastDash = false;
            }
            else if (!lastDash)
            {
                builder.Append('-');
                lastDash = true;
            }

            if (builder.Length >= MaxBaseNameLength)
            {
                break;
            }
        }

        var stem = builder.ToString().Trim('-');
        return stem.Length == 0 ? "file" : stem;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static Dictionary<string, MediaVariant> DeserializeVariants(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, MediaVariant>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, MediaJsonContext.Default.DictionaryStringMediaVariant) ?? new Dictionary<string, MediaVariant>(StringComparer.Ordinal);
}

/// <summary>媒体文件 JSON 列的源生成上下文。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, MediaVariant>))]
public sealed partial class MediaJsonContext : JsonSerializerContext;
