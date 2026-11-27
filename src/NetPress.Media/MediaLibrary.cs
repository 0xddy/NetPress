using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Localization;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Media;

/// <summary>
/// <see cref="IMediaLibrary"/> 的实现，请求作用域。上传：读入 → 按魔数识别类型并校验 → 哈希与宽高 → <c>Media.Uploading</c>（可否决）→
/// 写存储 → 建 <c>media</c> 内容（经 <see cref="IContentStore"/>，走钩子）与 <c>media_files</c> 行 → <c>Media.Uploaded</c>。
/// </summary>
public sealed partial class MediaLibrary : IMediaLibrary, IMediaImageCopies
{
    private const int MaxBaseNameLength = 80;

    private readonly NetPressDbContext _db;
    private readonly IFileStoreResolver _files;
    private readonly IContentStore _contents;
    private readonly IHooks _hooks;
    private readonly TimeProvider _time;
    private readonly MediaOptions _options;
    private readonly ISiteOptions? _siteOptions;
    private readonly ISiteInfo? _site;
    private readonly IStringLocalizer _translator;
    private TimeZoneInfo? _zone;
    private readonly IImageResizer? _resizer;
    private readonly IImageSizeRegistry? _sizes;
    private readonly ILogger<MediaLibrary> _logger;
    private readonly IObjectCache? _cache;
    private readonly bool _hasDeleteParticipant;
    private readonly ICurrentUser? _currentUser;
    private readonly IContentTypeRegistry? _contentTypes;
    private readonly ICapabilityChecker? _capabilities;

    /// <summary>创建媒体库。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="store">文件存储。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="options">选项。</param>
    /// <param name="logger">日志。</param>
    /// <param name="siteOptions">站点选项（「媒体」设置：三档尺寸、上传按年月放目录）；没有就用缺省。</param>
    /// <param name="resizer">图像缩放；没有就不生成派生尺寸。</param>
    /// <param name="sizes">图片尺寸注册表；没有就不生成派生尺寸。</param>
    /// <param name="site">站点信息（时区：按月筛选与月份清单按站点时区算）；没有按 UTC。</param>
    /// <param name="translator">经典音频默认描述的本地化资源。</param>
    public MediaLibrary(
        NetPressDbContext db,
        IFileStore store,
        IContentStore contents,
        IHooks hooks,
        TimeProvider timeProvider,
        MediaOptions options,
        ILogger<MediaLibrary> logger,
        ISiteOptions? siteOptions = null,
        IImageResizer? resizer = null,
        IImageSizeRegistry? sizes = null,
        ISiteInfo? site = null,
        IStringLocalizer? translator = null)
        : this(db, new FileStoreResolver(store), contents, hooks, timeProvider, options, logger, siteOptions, resizer, sizes, site, translator)
    {
    }

    internal MediaLibrary(
        NetPressDbContext db,
        IFileStoreResolver files,
        IContentStore contents,
        IHooks hooks,
        TimeProvider timeProvider,
        MediaOptions options,
        ILogger<MediaLibrary> logger,
        ISiteOptions? siteOptions,
        IImageResizer? resizer,
        IImageSizeRegistry? sizes,
        ISiteInfo? site,
        IStringLocalizer? translator,
        IObjectCache? cache = null,
        bool hasDeleteParticipant = false,
        ICurrentUser? currentUser = null,
        IContentTypeRegistry? contentTypes = null,
        ICapabilityChecker? capabilities = null)
    {
        _site = site;
        _translator = translator ?? I18n.Source;
        _cache = cache;
        _hasDeleteParticipant = hasDeleteParticipant;
        _currentUser = currentUser;
        _contentTypes = contentTypes;
        _capabilities = capabilities;
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _files = files;
        _contents = contents;
        _hooks = hooks;
        _time = timeProvider;
        _options = options;
        _siteOptions = siteOptions;
        _resizer = resizer;
        _sizes = sizes;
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
        var detected = MediaSniffer.DetectFile(bytes, originalName);
        if (detected is not { } type)
        {
            return Reject(originalName, "无法识别的文件类型");
        }
        if (type.Mime is "audio/mp4" or "video/mp4" && AudioContainerGuard.IsAudioMp4(bytes) is { } audioOnly)
            type = audioOnly ? ("audio/mp4", "m4a") : ("video/mp4", "mp4");

        if (NativeMediaTypes.Privileged(type.Mime) && !upload.AllowUnfilteredHtml)
            return Reject(originalName, $"不允许上传 {type.Mime}");

        if (type.Mime == "image/svg+xml")
        {
            if (!_options.AllowSvg)
                return Reject(originalName, "默认不允许上传 SVG（Media:AllowSvg）");
            buffer.Position = 0;
            var safe = SvgSanitizer.Clean(buffer, limit);
            if (safe is null)
                return Reject(originalName, "SVG 格式无效或无法安全读取");
            buffer.SetLength(0);
            buffer.Write(safe);
            bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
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

        // 「上传至」：从编辑器里上传时记下那篇内容；不存在或是媒体就拒
        if (upload.AttachedTo is { } attachedTo && await LookupAttachTargetAsync(attachedTo, cancellationToken) is { } problem)
        {
            return Reject(originalName, problem);
        }

        var audio = AudioMetadataReader.Read(buffer.GetBuffer(), (int)buffer.Length, type.Mime, _time, cancellationToken, upload.ExtractEmbeddedArtwork);
        var store = _files.Default;
        var path = await WriteOriginalAsync(store, stem, type.Extension, buffer, cancellationToken);
        var attachment = new ContentDraft(MediaContentType.Name)
        {
            ImportKey = upload.ImportKey,
            Title = string.IsNullOrWhiteSpace(upload.Title) ? audio?.Title ?? Path.GetFileNameWithoutExtension(originalName) : upload.Title.Trim(),
            Status = ContentStatus.Published,
            AuthorId = upload.AuthorId,
        };

        var created = new List<string> { path };
        var trackedBefore = _db.ChangeTracker.Entries<ContentRecord>().Select(static e => e.Entity).ToHashSet();
        var keepFiles = false;
        MediaItem item;
        MediaItem? newArtwork = null;
        try
        {
            // 先缩放和写文件，再开启短事务；内容行和媒体行同时提交。
            var content = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
            var derived = await DeriveAsync(store, content, type.Mime, path, cancellationToken, created: created);
            if (type.Mime == "image/gif")
            {
                await DeriveAnimationAsync(store, content, path, derived.Variants, created, cancellationToken);
            }
            var artwork = await PrepareArtworkAsync(store, audio?.Cover, stem, upload.AuthorId, created, cancellationToken);
            await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            var (cover, addedCover) = await SaveArtworkAsync(store, artwork, created, cancellationToken);
            newArtwork = addedCover;
            attachment = WithAudioFields(attachment with { FeaturedMediaId = cover?.Id }, audio);
            var description = upload.Description ?? (upload.GenerateAudioDescription && type.Mime.StartsWith("audio/", StringComparison.Ordinal)
                ? AudioDescription(attachment.Title, audio) : null);
            var saved = await _contents.SaveAsync(MediaContentType.WithDescription(attachment, description), cancellationToken);
            if (saved.Vetoed || saved.Content is null)
                return MediaSaveResult.Rejected(saved.Messages);
            var row = new MediaFileRecord
            {
                ContentId = saved.Content!.Id,
                FileName = fileName,
                Storage = store.Name,
                Path = path,
                MimeType = type.Mime,
                Size = buffer.Length,
                Width = derived.SourceWidth > 0 ? derived.SourceWidth : dimensions?.Width,
                Height = derived.SourceHeight > 0 ? derived.SourceHeight : dimensions?.Height,
                Sha256 = sha256,
                Alt = upload.Alt?.Trim() ?? "",
                Caption = string.IsNullOrWhiteSpace(upload.Caption) ? null : upload.Caption.Trim(),
                Variants = SerializeVariants(derived.Variants),
                AttachedTo = upload.AttachedTo,
            };
            _db.MediaFiles.Add(row);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                item = Map(saved.Content, row) with { Artwork = ToArtwork(cover) };
                // 提交的应答若在传输中丢失，宁可留下未引用文件，也不能删除可能已提交的原件。
                keepFiles = true;
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                _db.Entry(row).State = EntityState.Detached;
            }
        }
        finally
        {
            if (!keepFiles)
            {
                // ContentStore 会保留本作用域已保存的内容实体；外层事务回滚后 SQLite 可复用 ID。
                // 只分离本次上传新进入跟踪的内容，避免随后上传撞上已回滚封面的旧实体。
                foreach (var entry in _db.ChangeTracker.Entries<ContentRecord>().Where(e => !trackedBefore.Contains(e.Entity)).ToArray())
                    entry.State = EntityState.Detached;
                foreach (var file in created)
                    await TryDeleteAsync(store, file, CancellationToken.None);
            }
        }

        MediaLog.Uploaded(_logger, item.Id, item.Path, item.MimeType, item.Size);
        if (newArtwork is not null)
            await _hooks.DoAsync(MediaHooks.Uploaded, new MediaUploaded(newArtwork), cancellationToken);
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

        var loaded = new Dictionary<long, Content>();
        foreach (var batch in files.Keys.Chunk(ContentQuery.MaxPageSize))
        {
            var contents = await _contents.QueryAsync(new ContentQuery { Ids = batch, Types = [MediaContentType.Name], PageSize = batch.Length }, cancellationToken);
            foreach (var content in contents.Items)
            {
                loaded[content.Id] = content;
                result[content.Id] = Map(content, files[content.Id]);
            }
        }

        // 一次取完所有封面，不递归调用 GetAsync，轨道数增长不会变成逐首 SQL。
        var coverIds = loaded.Values.Where(c => files[c.Id].MimeType.StartsWith("audio/", StringComparison.Ordinal))
            .Select(static c => c.FeaturedMediaId).OfType<long>().Distinct().ToArray();
        if (coverIds.Length > 0)
        {
            var covers = await (from file in _db.MediaFiles.AsNoTracking()
                                join content in _db.Contents.AsNoTracking() on file.ContentId equals content.Id
                                where coverIds.Contains(file.ContentId) && file.MimeType.StartsWith("image/")
                                    && content.Type == MediaContentType.Name && content.Status == ContentStatus.Published
                                select file).ToDictionaryAsync(static f => f.ContentId, cancellationToken);
            foreach (var (id, content) in loaded)
            {
                if (content.FeaturedMediaId is { } coverId && covers.TryGetValue(coverId, out var cover))
                    result[id] = result[id] with { Artwork = new MediaArtwork(coverId, _files.GetRequired(cover.Storage).PublicUrl(cover.Path), cover.Alt, cover.Width, cover.Height) };
            }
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
        if (query.Ids.Count > 0)
        {
            var wantedMediaIds = query.Ids;
            source = source.Where(item => wantedMediaIds.Contains(item.Content.Id));
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Content.Title)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(x.File.FileName)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (!string.IsNullOrEmpty(query.MimePrefix))
        {
            var pattern = DatabaseDialect.EscapeLike(query.MimePrefix) + "%";
            source = source.Where(x => EF.Functions.Like(x.File.MimeType, pattern, DatabaseDialect.LikeEscape));
        }

        if (query.MimePrefixes is { Count: > 0 } allowed)
        {
            var patterns = allowed.Where(static value => !string.IsNullOrWhiteSpace(value)).Distinct()
                .Select(static prefix => DatabaseDialect.EscapeLike(prefix) + "%").ToArray();
            source = DatabaseDialect.WhereAnyLike(source, static x => x.File.MimeType, patterns);
        }

        if (query.AuthorId is { } authorId)
        {
            source = source.Where(x => x.Content.AuthorId == authorId);
        }

        if (query.AttachedTo is { } attachedTo)
        {
            source = source.Where(x => x.File.AttachedTo == attachedTo);
        }

        if (query.Unattached)
        {
            source = source.Where(x => x.File.AttachedTo == null);
        }

        if (query is { Year: { } year, Month: { } month } && month is >= 1 and <= 12)
        {
            // 按站点时区的那个月（同 WordPress 的 m=yyyymm 按 post_date）
            var (from, to) = MonthRange(year, month);
            source = source.Where(x => x.Content.CreatedAt >= from && x.Content.CreatedAt < to);
        }

        if (query.EnforceParentVisibility)
        {
            var user = _currentUser?.Principal;
            if (user is null || !user.Identities.Any(static identity => identity.IsAuthenticated))
            {
                source = source.Where(x => x.File.AttachedTo == null || !_db.Contents.Any(p => p.Id == x.File.AttachedTo && (p.Status != ContentStatus.Published || p.Password != null)));
            }
            else if (!user.IsSystem())
            {
                var owned = _capabilities is null ? null : await _capabilities.CapabilitiesAsync(user, cancellationToken);
                var allTypes = _contentTypes?.All ?? [];
                var othersPrivate = new List<string>();
                var othersPublished = new List<string>();
                var othersUnpublished = new List<string>();
                var ownPublished = new List<string>();
                var ownUnpublished = new List<string>();
                if (owned is not null)
                {
                    foreach (var definition in allTypes)
                    {
                        var group = definition.EffectiveCapabilityType;
                        var canEditOthers = owned.Contains(Capabilities.Content(group, Capabilities.EditOthers));
                        var canEditPublished = owned.Contains(Capabilities.Content(group, Capabilities.EditPublished));
                        var canReadPrivate = owned.Contains(Capabilities.Content(group, Capabilities.ReadPrivate));
                        var canEditOwn = owned.Contains(Capabilities.Content(group, Capabilities.Edit));

                        if (canEditOthers && canEditPublished && canReadPrivate)
                        {
                            othersPrivate.Add(definition.Name);
                        }
                        else if (canEditOthers && canEditPublished)
                        {
                            othersPublished.Add(definition.Name);
                        }
                        else if (canEditOthers)
                        {
                            othersUnpublished.Add(definition.Name);
                        }

                        if (canEditOwn && canEditPublished)
                        {
                            ownPublished.Add(definition.Name);
                        }
                        else if (canEditOwn)
                        {
                            ownUnpublished.Add(definition.Name);
                        }
                    }
                }

                var userId = user.GetUserId();
                var othersPrivateTypes = othersPrivate.ToArray();
                var othersPublishedTypes = othersPublished.ToArray();
                var othersUnpublishedTypes = othersUnpublished.ToArray();
                var ownPublishedTypes = ownPublished.ToArray();
                var ownUnpublishedTypes = ownUnpublished.ToArray();

                source = source.Where(x => x.File.AttachedTo == null || !_db.Contents.Any(p => p.Id == x.File.AttachedTo && !(
                    (p.Status == ContentStatus.Published && p.Password == null)
                    || othersPrivateTypes.Contains(p.Type)
                    || (p.Status != ContentStatus.Private && othersPublishedTypes.Contains(p.Type))
                    || (p.Status != ContentStatus.Published && p.Status != ContentStatus.Scheduled && p.Status != ContentStatus.Private && othersUnpublishedTypes.Contains(p.Type))
                    || (userId != null && p.AuthorId == userId && (
                        ownPublishedTypes.Contains(p.Type)
                        || (p.Status != ContentStatus.Published && p.Status != ContentStatus.Scheduled && p.Status != ContentStatus.Private && ownUnpublishedTypes.Contains(p.Type)))))));
            }
        }

        var total = await source.CountAsync(cancellationToken);
        var ordered = query.OrderBySortOrder
            ? query.Ascending ? source.OrderBy(static x => x.Content.SortOrder).ThenBy(static x => x.Content.Id) : source.OrderByDescending(static x => x.Content.SortOrder).ThenByDescending(static x => x.Content.Id)
            : query.OrderByTitle
            ? query.Ascending ? source.OrderBy(static x => x.Content.Title).ThenBy(static x => x.Content.Id) : source.OrderByDescending(static x => x.Content.Title).ThenByDescending(static x => x.Content.Id)
            : query.Ascending ? source.OrderBy(static x => x.Content.CreatedAt).ThenBy(static x => x.Content.Id) : source.OrderByDescending(static x => x.Content.CreatedAt).ThenByDescending(static x => x.Content.Id);
        var ids = await ordered.Skip((page - 1) * size).Take(size).Select(static x => x.Content.Id).ToListAsync(cancellationToken);
        var items = await ForIdsAsync(ids, cancellationToken);
        return new MediaPage([.. ids.Where(items.ContainsKey).Select(id => items[id])], page, size, total);
    }

    /// <inheritdoc />
    public Task<MediaItem> UpdateAsync(long id, string? title = null, string? alt = null, string? caption = null, CancellationToken cancellationToken = default) =>
        UpdateDetailsAsync(id, new ImageCopyMetadata(title, alt, caption, null), cancellationToken);

    /// <inheritdoc />
    public async Task<MediaItem> UpdateDetailsAsync(long id, ImageCopyMetadata metadata, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var (title, alt, caption, description) = metadata;
        var item = await _db.SaveBatchAsync(async ct =>
        {
            var current = await GetAsync(id, ct) ?? throw new ContentNotFoundException(id);
            if ((metadata.Artist is not null || metadata.Album is not null) && !current.MimeType.StartsWith("audio/", StringComparison.Ordinal))
                throw new ContentException("Media.OnlyAudioTags");
            if ((!string.IsNullOrWhiteSpace(title) && title.Trim() != current.Title) || (description is not null && description != (current.Description ?? ""))
                || metadata.Artist is not null || metadata.Album is not null || (metadata.CommentsOpen is { } commentsOpen && commentsOpen != current.CommentsOpen))
            {
                var content = (await _contents.GetAsync(id, ct))!;
                var draft = content.ToDraft() with
                {
                    Title = string.IsNullOrWhiteSpace(title) ? current.Title : title.Trim(),
                    CommentsOpen = metadata.CommentsOpen ?? content.CommentsOpen,
                };
                if (description is not null)
                    draft = MediaContentType.WithDescription(draft, description);
                draft = WithAudioTags(draft, metadata.Artist, metadata.Album);
                var result = await _contents.SaveAsync(draft, ct);
                if (result.Vetoed)
                {
                    throw new ContentException("改标题被否决：" + string.Join("；", result.Messages));
                }
            }

            if (alt is not null || caption is not null)
            {
                var row = await _db.MediaFiles.SingleAsync(f => f.ContentId == id, ct);
                if (alt is not null)
                {
                    row.Alt = alt.Trim();
                }

                if (caption is not null)
                {
                    row.Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
                }

                await _db.SaveChangesAsync(ct);
                _db.Entry(row).State = EntityState.Detached;
            }

            return (true, current);
        }, cancellationToken);

        var updated = (await GetAsync(id, CancellationToken.None))!;
        await NotifyUpdatedAsync(item, updated);
        return updated;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!await _db.MediaFiles.AsNoTracking().AnyAsync(f => f.ContentId == id, cancellationToken))
        {
            return false;
        }

        if (_hasDeleteParticipant)
        {
            return await _contents.DeleteAsync(id, cancellationToken);
        }

        return await _db.SaveBatchAsync(async ct =>
        {
            await MediaDeleteParticipant.PrepareCoreAsync(id, _db, _files, _hooks, _time, _logger, _cache, ct);
            var deleted = await _contents.DeleteAsync(id, ct);
            return (deleted, deleted);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public string UrlFor(MediaItem item, string? size = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return size is not null && item.Variants.TryGetValue(size, out var variant) ? _files.GetRequired(item.Storage).PublicUrl(variant.Path) : item.Url;
    }

    /// <inheritdoc />
    public async Task<MediaItem?> RegenerateAsync(long id, CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(id, cancellationToken);
        if (item is null)
        {
            return null;
        }

        if (_resizer is null || !_resizer.Supports(item.MimeType))
        {
            return item;
        }

        var store = _files.GetRequired(item.Storage);
        var source = await store.OpenReadAsync(item.Path, cancellationToken);
        if (source is null)
        {
            MediaLog.OriginalMissing(_logger, id, item.Path);
            return item;
        }

        using var buffer = new MemoryStream();
        await using (source)
        {
            await source.CopyToAsync(buffer, cancellationToken);
        }

        var created = new List<string>();
        DerivedFiles derived;
        try
        {
            derived = await DeriveAsync(store, buffer.GetBuffer().AsMemory(0, (int)buffer.Length), item.MimeType, item.Path, cancellationToken, item.Variants, created, throwOnError: true);
            var row = await _db.MediaFiles.SingleAsync(f => f.ContentId == id, cancellationToken);
            KeepAnimation(row.Variants, derived.Variants);
            row.Variants = SerializeVariants(derived.Variants);
            if (derived.SourceWidth > 0 && derived.SourceHeight > 0)
            {
                (row.Width, row.Height) = (derived.SourceWidth, derived.SourceHeight);
            }

            await _db.SaveChangesAsync(cancellationToken);
            _db.Entry(row).State = EntityState.Detached;
        }
        catch
        {
            foreach (var file in created)
            {
                try
                {
                    await store.DeleteAsync(file, CancellationToken.None);
                }
                catch (IOException ex)
                {
                    MediaLog.DeleteFileFailed(_logger, ex, file);
                }
                catch (UnauthorizedAccessException ex)
                {
                    MediaLog.DeleteFileFailed(_logger, ex, file);
                }
            }

            throw;
        }

        // 新清单提交成功后再清理已被替代的旧尺寸文件，避免缩放或保存失败时破坏原有派生图。
        var kept = derived.Variants.Values.Select(static v => v.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in item.Variants.Values.Select(static v => v.Path).Distinct(StringComparer.Ordinal).Where(p => !kept.Contains(p)))
        {
            try
            {
                await store.DeleteAsync(stale, cancellationToken);
            }
            catch (IOException ex)
            {
                MediaLog.DeleteFileFailed(_logger, ex, stale);
            }
            catch (UnauthorizedAccessException ex)
            {
                MediaLog.DeleteFileFailed(_logger, ex, stale);
            }
        }

        var regenerated = await GetAsync(id, cancellationToken);
        if (regenerated is not null)
            await NotifyUpdatedAsync(item, regenerated);
        return regenerated;
    }

    internal static List<string> CollectFilePaths(MediaFileRecord file) =>
        [.. DeserializeVariants(file.Variants).Values.Select(static v => v.Path).Append(file.Path).Append(file.OriginalPath).OfType<string>().Distinct(StringComparer.Ordinal)];

    internal static MediaItem MapRecord(ContentRecord content, MediaFileRecord file, IFileStoreResolver files)
    {
        var fields = string.IsNullOrWhiteSpace(content.Fields) || content.Fields == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(content.Fields, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        return MapCore(
            content.Id,
            content.Uid,
            content.Title,
            content.Slug,
            fields,
            content.AuthorId,
            content.CommentsOpen,
            new DateTimeOffset(DateTime.SpecifyKind(content.CreatedAt, DateTimeKind.Utc)),
            file,
            files);
    }

    private MediaItem Map(Content content, MediaFileRecord file) =>
        MapCore(content.Id, content.Uid, content.Title, content.Slug, content.Fields, content.AuthorId, content.CommentsOpen, content.CreatedAt, file, _files);

    private static MediaItem MapCore(
        long id,
        Guid uid,
        string title,
        string slug,
        IReadOnlyDictionary<string, JsonElement> fields,
        long? authorId,
        bool commentsOpen,
        DateTimeOffset createdAt,
        MediaFileRecord file,
        IFileStoreResolver files)
    {
        var variants = DeserializeVariants(file.Variants);
        var store = files.GetRequired(file.Storage);
        variants.Remove(AnimatedVideo, out var video);
        variants.Remove(AnimatedPoster, out var poster);
        return new MediaItem
        {
            Id = id,
            Uid = uid,
            Title = title,
            Slug = slug,
            Alt = file.Alt,
            Caption = file.Caption,
            Description = fields.GetText(MediaContentType.DescriptionField),
            Artist = file.MimeType.StartsWith("audio/", StringComparison.Ordinal) ? fields.GetText(MediaContentType.ArtistField) : null,
            Album = file.MimeType.StartsWith("audio/", StringComparison.Ordinal) ? fields.GetText(MediaContentType.AlbumField) : null,
            Year = file.MimeType.StartsWith("audio/", StringComparison.Ordinal) && fields.GetInteger(MediaContentType.YearField) is > 0 and <= 9999 and var year ? (int)year : null,
            TrackNumber = file.MimeType.StartsWith("audio/", StringComparison.Ordinal) ? fields.GetText(MediaContentType.TrackNumberField) : null,
            Genre = file.MimeType.StartsWith("audio/", StringComparison.Ordinal) ? fields.GetText(MediaContentType.GenreField) : null,
            DurationSeconds = file.MimeType.StartsWith("audio/", StringComparison.Ordinal) && fields.GetNumber(MediaContentType.DurationField) is { } duration && duration > 0 ? (double)duration : null,
            FileName = file.FileName,
            Storage = file.Storage,
            Path = file.Path,
            MimeType = file.MimeType,
            Size = file.Size,
            Width = file.Width,
            Height = file.Height,
            Sha256 = file.Sha256,
            FocalPoint = file.FocalX is { } x && file.FocalY is { } y ? (x, y) : null,
            Variants = variants,
            AnimatedVideoUrl = video is null ? null : store.PublicUrl(video.Path),
            AnimatedVideoPosterUrl = poster is null ? null : store.PublicUrl(poster.Path),
            AuthorId = authorId,
            AttachedTo = file.AttachedTo,
            CommentsOpen = commentsOpen,
            OriginalPath = file.OriginalPath,
            Url = store.PublicUrl(file.Path),
            CreatedAt = createdAt,
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaMonth>> MonthsAsync(CancellationToken cancellationToken = default)
    {
        var stamps = await _db.Contents.AsNoTracking().Where(c => c.Type == MediaContentType.Name).Select(static c => c.CreatedAt).ToListAsync(cancellationToken);
        var zone = Zone;
        return [.. stamps
            .Select(stamp => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(stamp, DateTimeKind.Utc), zone))
            .GroupBy(static local => (local.Year, local.Month))
            .Select(static group => new MediaMonth(group.Key.Year, group.Key.Month, group.Count()))
            .OrderByDescending(static m => m.Year).ThenByDescending(static m => m.Month)];
    }

    /// <inheritdoc />
    public async Task<MediaItem> AttachAsync(long id, long? contentId, CancellationToken cancellationToken = default)
    {
        var before = await GetAsync(id, cancellationToken) ?? throw new ContentNotFoundException(id);
        var row = await _db.MediaFiles.SingleOrDefaultAsync(f => f.ContentId == id, cancellationToken) ?? throw new ContentNotFoundException(id);
        try
        {
            if (contentId is { } target && await LookupAttachTargetAsync(target, cancellationToken) is { } problem)
            {
                throw problem.Contains("不存在", StringComparison.Ordinal) ? new ContentNotFoundException(target) : new ContentException(problem);
            }

            row.AttachedTo = contentId;
            await _db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
        }

        MediaLog.Attached(_logger, id, contentId);
        var updated = (await GetAsync(id, CancellationToken.None))!;
        await NotifyUpdatedAsync(before, updated);
        return updated;
    }

    private Task NotifyUpdatedAsync(MediaItem before, MediaItem after) => before == after
        ? Task.CompletedTask
        : _db.AfterSaveAsync(token => _hooks.DoAsync(MediaHooks.Updated, new MediaUpdated(before, after), token).AsTask(), CancellationToken.None);

    /// <inheritdoc />
    public bool SupportsImageCopy(string mimeType) => _resizer?.Supports(mimeType) == true;

    /// <inheritdoc />
    public async Task<MediaSaveResult> CreateEditedCopyAsync(MediaItem source, IReadOnlyList<ImageOperation> operations, ImageCopyMetadata metadata, long? authorId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(metadata);
        var transformed = await TransformImageAsync(source, operations, cancellationToken);
        var stem = Path.GetFileNameWithoutExtension(source.FileName);
        var suffix = stem.LastIndexOf("-edited-", StringComparison.Ordinal);
        if (suffix >= 0 && int.TryParse(stem.AsSpan(suffix + 8), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            stem = stem[..(suffix + 7)];
        if (!stem.EndsWith("-edited", StringComparison.Ordinal))
            stem += "-edited";
        var extension = ImageExtension(source.FileName, transformed.MimeType);
        using var pixels = new MemoryStream(transformed.Content.ToArray(), writable: false);
        return await UploadAsync(new MediaUpload
        {
            Content = pixels,
            FileName = $"{stem}.{extension}",
            ContentType = transformed.MimeType,
            AuthorId = authorId,
            AttachedTo = source.AttachedTo,
            Title = metadata.Title ?? source.Title,
            Alt = metadata.Alt ?? source.Alt,
            Caption = metadata.Caption ?? source.Caption,
            Description = metadata.Description ?? source.Description,
        }, cancellationToken);
    }

    private async Task<ImageResizeResult> TransformImageAsync(MediaItem item, IReadOnlyList<ImageOperation> operations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (operations.Count == 0 || operations.Any(static o => !o.IsValid))
        {
            throw new ContentException("编辑步骤不合法：至少一步，每步只能是裁剪、旋转、翻转、缩放之一，数值要合法");
        }

        if (_resizer is null || !_resizer.Supports(item.MimeType))
        {
            throw new ContentException($"{item.MimeType} 不是能编辑的图片");
        }

        var store = _files.GetRequired(item.Storage);
        var source = await ReadAllAsync(store, item.Path, cancellationToken) ?? throw new ContentException($"媒体 {item.Id} 的原件 {item.Path} 不在存储里");
        return await _resizer.TransformAsync(source, item.MimeType, operations, cancellationToken) ?? throw new ContentException("图片解不开、裁剪越界，或缩放会放大");
    }

    /// <inheritdoc />
    public async Task<MediaItem> EditImageAsync(long id, ImageEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var item = await GetAsync(id, cancellationToken) ?? throw new ContentNotFoundException(id);
        var result = await TransformImageAsync(item, edit.Operations, cancellationToken);
        var store = _files.GetRequired(item.Storage);
        var row = await _db.MediaFiles.SingleAsync(f => f.ContentId == id, cancellationToken);
        var createdPaths = new List<string>();
        try
        {
            var variants = new Dictionary<string, MediaVariant>(item.Variants, StringComparer.Ordinal);
            if (edit.Target == ImageEditTarget.Thumbnail)
            {
                // 只换缩略图：原件与别的档不动，按缩略图那一档从编辑结果缩，写成 -e 名字的派生文件
                var sizes = await EffectiveSizesAsync(cancellationToken);
                var thumbnailSize = sizes.FirstOrDefault(static s => s.Name == ImageSizes.Thumbnail) ?? throw new ContentException("「媒体」设置里没有缩略图这一档");
                var set = await _resizer!.ResizeAsync(result.Content, result.MimeType, [thumbnailSize], cancellationToken);
                var thumbnail = set.Sizes.TryGetValue(ImageSizes.Thumbnail, out var scaled) ? scaled : result;   // 编辑结果比缩略图还小就直接用（不放大）
                var thumbnailPath = VariantPath(EditedPath(item.Path, result.MimeType), thumbnail.Width, thumbnail.Height, thumbnail.MimeType);
                using (var stream = new MemoryStream(thumbnail.Content.ToArray(), writable: false))
                {
                    thumbnailPath = await WriteNewAsync(store, thumbnailPath, stream, cancellationToken);
                }

                createdPaths.Add(thumbnailPath);
                variants[ImageSizes.Thumbnail] = new MediaVariant(thumbnailPath, thumbnail.Width, thumbnail.Height, thumbnail.MimeType);
                KeepAnimation(row.Variants, variants);
                row.Variants = SerializeVariants(variants);
            }
            else
            {
                // 另存原件（同 WordPress：{主干}-e{时间戳}，不覆盖；第一次编辑留下的原件记在 OriginalPath，原件的派生文件也留着给还原用）
                var newPath = EditedPath(item.Path, result.MimeType);
                using (var stream = new MemoryStream(result.Content.ToArray(), writable: false))
                {
                    newPath = await WriteNewAsync(store, newPath, stream, cancellationToken, incrementEditSuffix: true);
                }

                createdPaths.Add(newPath);
                var derived = await DeriveAsync(store, result.Content, result.MimeType, newPath, cancellationToken);
                createdPaths.AddRange(derived.Variants.Values.Select(static v => v.Path));
                var fresh = derived.Variants;
                if (edit.Target == ImageEditTarget.AllButThumbnail && item.Variants.TryGetValue(ImageSizes.Thumbnail, out var oldThumbnail))
                {
                    if (fresh.TryGetValue(ImageSizes.Thumbnail, out var replaced))
                    {
                        await TryDeleteAsync(store, replaced.Path, cancellationToken);
                        createdPaths.Remove(replaced.Path);
                    }

                    fresh[ImageSizes.Thumbnail] = oldThumbnail;
                }

                row.OriginalPath ??= item.Path;
                row.Path = newPath;
                row.MimeType = result.MimeType;
                row.Size = result.Content.Length;
                row.Sha256 = Convert.ToHexStringLower(SHA256.HashData(result.Content.Span));
                row.Width = result.Width;
                row.Height = result.Height;
                KeepAnimation(row.Variants, fresh);
                row.Variants = SerializeVariants(fresh);
            }

            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            foreach (var createdPath in createdPaths)
            {
                await TryDeleteAsync(store, createdPath, CancellationToken.None);
            }

            throw;
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
        }

        var edited = (await GetAsync(id, cancellationToken))!;
        MediaLog.Edited(_logger, id, edited.Path, edit.Target);
        await NotifyUpdatedAsync(item, edited);
        await _hooks.DoAsync(MediaHooks.Edited, edited, cancellationToken);
        return edited;
    }

    /// <inheritdoc />
    public async Task<MediaItem> RestoreOriginalAsync(long id, CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(id, cancellationToken) ?? throw new ContentNotFoundException(id);
        if (item.OriginalPath is not { } originalPath)
        {
            return item;
        }

        var store = _files.GetRequired(item.Storage);
        var source = await ReadAllAsync(store, originalPath, cancellationToken) ?? throw new ContentException($"媒体 {id} 的原始图片 {originalPath} 不在存储里");
        var detected = MediaSniffer.Detect(source.AsSpan(0, Math.Min(source.Length, MediaSniffer.HeaderLength)));
        var mime = detected?.Mime ?? item.MimeType;
        // 同 WordPress：编辑另存的副本不删（文章里可能还引用着它们的地址）；派生尺寸按原件重做
        var derived = await DeriveAsync(store, source, mime, originalPath, cancellationToken);
        var dimensions = derived.SourceWidth > 0 ? (derived.SourceWidth, derived.SourceHeight) : MediaSniffer.ReadDimensions(source, mime) ?? (0, 0);
        var row = await _db.MediaFiles.SingleAsync(f => f.ContentId == id, cancellationToken);
        try
        {
            row.Path = originalPath;
            row.OriginalPath = null;
            row.MimeType = mime;
            row.Size = source.Length;
            row.Sha256 = Convert.ToHexStringLower(SHA256.HashData(source));
            row.Width = dimensions.Item1 > 0 ? dimensions.Item1 : null;
            row.Height = dimensions.Item2 > 0 ? dimensions.Item2 : null;
            KeepAnimation(row.Variants, derived.Variants);
            row.Variants = SerializeVariants(derived.Variants);
            await _db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
        }

        var restored = (await GetAsync(id, cancellationToken))!;
        MediaLog.Restored(_logger, id, restored.Path);
        await NotifyUpdatedAsync(item, restored);
        await _hooks.DoAsync(MediaHooks.Edited, restored, cancellationToken);
        return restored;
    }

    /// <summary>「上传至」的内容能不能挂：要存在、不能是媒体；不行就给原因。</summary>
    private async Task<string?> LookupAttachTargetAsync(long contentId, CancellationToken cancellationToken)
    {
        var type = await _db.Contents.AsNoTracking().Where(c => c.Id == contentId).Select(static c => c.Type).SingleOrDefaultAsync(cancellationToken);
        return type is null ? $"「上传至」的内容 {contentId} 不存在" : type == MediaContentType.Name ? "媒体不能挂在媒体下" : null;
    }

    /// <summary>读整个文件；不在存储里为 <see langword="null"/>。</summary>
    private static async Task<byte[]?> ReadAllAsync(IFileStore store, string path, CancellationToken cancellationToken)
    {
        var source = await store.OpenReadAsync(path, cancellationToken);
        if (source is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await using (source)
        {
            await source.CopyToAsync(buffer, cancellationToken);
        }

        return buffer.ToArray();
    }

    /// <summary>编辑另存的路径（同 WordPress <c>wp_save_image</c>）：同目录，主干去掉旧的 <c>-e…</c> 再加 <c>-e{10 位秒 + 3 位随机}</c>，撞名就把数字加一；扩展名按输出类型（gif 编辑后是 png）。</summary>
    private string EditedPath(string path, string mimeType)
    {
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? "" : path[..(slash + 1)];
        var stem = Path.GetFileNameWithoutExtension(path.AsSpan(folder.Length)).ToString();
        var marker = stem.LastIndexOf("-e", StringComparison.Ordinal);
        var oldSuffix = marker > 0 ? stem.AsSpan(marker + 2) : [];
        var collisionMarker = oldSuffix.IndexOf('-');
        var timestamp = collisionMarker < 0 ? oldSuffix : oldSuffix[..collisionMarker];
        var collision = collisionMarker < 0 ? default : oldSuffix[(collisionMarker + 1)..];
        if (!timestamp.IsEmpty && timestamp.IndexOfAnyExceptInRange('0', '9') < 0 &&
            (collisionMarker < 0 || (!collision.IsEmpty && collision.IndexOfAnyExceptInRange('0', '9') < 0)))
        {
            stem = stem[..marker];
        }

        var extension = ImageExtension(path, mimeType);
        var suffix = _time.GetUtcNow().ToUnixTimeSeconds() * 1000 + Random.Shared.Next(100, 1000);
        return string.Create(CultureInfo.InvariantCulture, $"{folder}{stem}-e{suffix}.{extension}");
    }

    private async Task TryDeleteAsync(IFileStore store, string path, CancellationToken cancellationToken)
    {
        try
        {
            await store.DeleteAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Amazon.Runtime.AmazonServiceException or HttpRequestException)
        {
            MediaLog.DeleteFileFailed(_logger, ex, path);
        }
    }

    /// <summary>站点时区；没有站点信息或时区 ID 不认识就按 UTC。</summary>
    private TimeZoneInfo Zone
    {
        get
        {
            if (_zone is { } zone)
            {
                return zone;
            }

            var id = _site?.Current.TimeZone;
            _zone = !string.IsNullOrEmpty(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var found) ? found : TimeZoneInfo.Utc;
            return _zone;
        }
    }

    /// <summary>站点时区里某个月对应的 UTC 区间 [from, to)。</summary>
    private (DateTime From, DateTime To) MonthRange(int year, int month)
    {
        // contents.created_at 存的是 UTC 的 DateTime（SQLite 的 EF 不能比 DateTimeOffset）
        var zone = Zone;
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var end = start.AddMonths(1);
        return (TimeZoneInfo.ConvertTimeToUtc(start, zone), TimeZoneInfo.ConvertTimeToUtc(end, zone));
    }

    private MediaSaveResult Reject(string fileName, string reason)
    {
        MediaLog.Rejected(_logger, fileName, reason);
        return MediaSaveResult.Rejected([reason]);
    }

    /// <summary><c>{yyyy}/{MM}/{stem}.{ext}</c>，同名加 <c>-2</c>、<c>-3</c>……（库里与存储里都查）。</summary>
    private async Task<string> WriteOriginalAsync(IFileStore store, string stem, string extension, Stream content, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        // 「媒体」设置：按年月放进目录（WordPress 的 uploads_use_yearmonth_folders），关了就平放
        var byDate = _siteOptions is null || (await _siteOptions.MediaAsync(cancellationToken)).OrganizeByDate;
        var folder = byDate ? string.Create(CultureInfo.InvariantCulture, $"{now:yyyy}/{now:MM}/") : "";
        return await WriteNewAsync(store, folder + stem + "." + extension, content, cancellationToken);
    }

    private async Task<string> WriteNewAsync(IFileStore store, string requested, Stream content, CancellationToken cancellationToken, bool incrementEditSuffix = false)
    {
        var extension = Path.GetExtension(requested);
        var stem = requested[..^extension.Length];
        // 编辑原件只递增 -e 后的数字；普通上传与派生仍使用 -2、-3，原子创建重试共用。
        var editMarker = incrementEditSuffix ? stem.LastIndexOf("-e", StringComparison.Ordinal) : -1;
        var editSuffix = incrementEditSuffix ? long.Parse(stem.AsSpan(editMarker + 2), CultureInfo.InvariantCulture) : 0;
        for (var i = 1; ; i++)
        {
            var candidate = incrementEditSuffix
                ? string.Create(CultureInfo.InvariantCulture, $"{stem[..(editMarker + 2)]}{editSuffix + i - 1}{extension}")
                : i == 1 ? requested : stem + "-" + i.ToString(CultureInfo.InvariantCulture) + extension;
            if (await _db.MediaFiles.AsNoTracking().AnyAsync(f => f.Path == candidate || f.OriginalPath == candidate, cancellationToken))
                continue;
            content.Position = 0;
            if (store is IAtomicFileStore atomic)
            {
                if (await atomic.TryCreateAsync(candidate, content, cancellationToken))
                    return candidate;
            }
            else if (!await store.ExistsAsync(candidate, cancellationToken))
            {
                await store.SaveAsync(candidate, content, cancellationToken);
                return candidate;
            }
        }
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

    /// <summary>
    /// 生成派生文件：按当前「媒体」设置与尺寸注册表缩，写进原图同一目录，名字是 <c>{主干}-{宽}x{高}.{扩展名}</c>（同 WordPress）。
    /// 解不开、缩不出、写不进都只记日志——上传与重做都照常完成，只是少几档。
    /// </summary>
    private async Task<DerivedFiles> DeriveAsync(IFileStore store, ReadOnlyMemory<byte> content, string mimeType, string path, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, MediaVariant>? previous = null, List<string>? created = null, bool throwOnError = false)
    {
        var variants = new Dictionary<string, MediaVariant>(StringComparer.Ordinal);
        if (_resizer is null || _sizes is null || !_resizer.Supports(mimeType))
        {
            return new DerivedFiles(0, 0, variants);
        }

        try
        {
            var sizes = await EffectiveSizesAsync(cancellationToken);
            if (sizes.Count == 0)
            {
                return new DerivedFiles(0, 0, variants);
            }

            var set = await _resizer.ResizeAsync(content, mimeType, sizes, cancellationToken);
            if (throwOnError && (set.SourceWidth <= 0 || set.SourceHeight <= 0))
            {
                throw new InvalidOperationException($"无法解码图片：{path}");
            }

            foreach (var (name, image) in set.Sizes)
            {
                var variantPath = VariantPath(path, image.Width, image.Height, image.MimeType);
                using var stream = new MemoryStream(image.Content.ToArray(), writable: false);
                if (previous is not null && previous.TryGetValue(name, out var old) && old.Width == image.Width && old.Height == image.Height && old.MimeType == image.MimeType)
                {
                    variantPath = old.Path;
                    await store.SaveAsync(variantPath, stream, cancellationToken);
                }
                else
                {
                    variantPath = await WriteNewAsync(store, variantPath, stream, cancellationToken);
                    created?.Add(variantPath);
                }
                variants[name] = new MediaVariant(variantPath, image.Width, image.Height, image.MimeType);
            }

            if (variants.Count > 0)
            {
                MediaLog.Derived(_logger, path, variants.Count);
            }

            return new DerivedFiles(set.SourceWidth, set.SourceHeight, variants);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MediaLog.DeriveFailed(_logger, ex, path);
            if (throwOnError)
            {
                throw;
            }
            return new DerivedFiles(0, 0, variants);
        }
    }

    /// <summary>
    /// 要生成的档：核心三档的宽高与裁剪以「媒体」设置为准（两边都是 0 就不生成这一档），插件登记的档用登记时的宽高。
    /// </summary>
    private async Task<List<ImageSize>> EffectiveSizesAsync(CancellationToken cancellationToken)
    {
        var settings = _siteOptions is null ? new MediaSettings() : await _siteOptions.MediaAsync(cancellationToken);
        var sizes = new List<ImageSize>();
        foreach (var size in _sizes!.All)
        {
            var effective = size.Name switch
            {
                ImageSizes.Thumbnail => size with { Width = settings.ThumbnailWidth, Height = settings.ThumbnailHeight, Crop = settings.ThumbnailCrop },
                ImageSizes.Medium => size with { Width = settings.MediumWidth, Height = settings.MediumHeight, Crop = false },
                ImageSizes.Large => size with { Width = settings.LargeWidth, Height = settings.LargeHeight, Crop = false },
                _ => size,
            };
            if (effective.Width <= 0 && effective.Height <= 0)
            {
                continue;
            }

            sizes.Add(effective.Crop && (effective.Width <= 0 || effective.Height <= 0) ? effective with { Crop = false } : effective);
        }

        return sizes;
    }

    /// <summary>派生文件的路径：原图同目录，<c>{主干}-{宽}x{高}.{扩展名}</c>（扩展名按输出类型，gif 的派生文件是 png）。</summary>
    private static string VariantPath(string path, int width, int height, string mimeType)
    {
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? "" : path[..(slash + 1)];
        var stem = Path.GetFileNameWithoutExtension(path.AsSpan(folder.Length)).ToString();
        var extension = ImageExtension(path, mimeType);
        return string.Create(CultureInfo.InvariantCulture, $"{folder}{stem}-{width}x{height}.{extension}");
    }

    private static string SerializeVariants(Dictionary<string, MediaVariant> variants) =>
        variants.Count == 0 ? "{}" : JsonSerializer.Serialize(variants, MediaJsonContext.Default.DictionaryStringMediaVariant);

    private static string ImageExtension(string path, string mimeType) => mimeType switch
    {
        "image/jpeg" => "jpg",
        "image/png" => "png",
        "image/webp" => "webp",
        _ => Path.GetExtension(path).TrimStart('.'),
    };

    private static Dictionary<string, MediaVariant> DeserializeVariants(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, MediaVariant>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, MediaJsonContext.Default.DictionaryStringMediaVariant) ?? new Dictionary<string, MediaVariant>(StringComparer.Ordinal);
}

/// <summary>一次派生的产物：方向转正后的原图宽高（0 表示没解开）与各档文件。</summary>
/// <param name="SourceWidth">原图宽。</param>
/// <param name="SourceHeight">原图高。</param>
/// <param name="Variants">尺寸名 → 派生文件。</param>
internal sealed record DerivedFiles(int SourceWidth, int SourceHeight, Dictionary<string, MediaVariant> Variants);

/// <summary>媒体文件 JSON 列的源生成上下文。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, MediaVariant>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(int))]
public sealed partial class MediaJsonContext : JsonSerializerContext;
