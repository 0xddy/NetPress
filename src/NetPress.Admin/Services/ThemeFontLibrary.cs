using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using NetPress.Media;
using NetPress.Plugins;
using NetPress.Settings;

namespace NetPress.Admin.Services;

/// <summary>站点安装的字形。主题的激活字形由可撤销的样式草稿另行管理。</summary>
internal sealed class ThemeFontFace
{
    public Guid Id { get; set; }
    public string Family { get; set; } = "";
    public string Style { get; set; } = "";
    public int Weight { get; set; }
    public int MaxWeight { get; set; }
    public string Format { get; set; } = "";
    public string Storage { get; set; } = "local";
    [JsonIgnore] public string Slug => "np-font-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Family.ToUpperInvariant())))[..24];
    [JsonIgnore] public string Url => $"/_np/theme-fonts/{Id:N}";
    [JsonIgnore] public string Path => $"site-fonts/{Id:N}.{Format}";
    [JsonIgnore] public string ContentType => "font/" + Format;
    public string Digest { get; set; } = "";
    public bool Removed { get; set; }
}

internal sealed class ThemeFontOption
{
    public Guid Id { get; set; }
    public string Slug { get; set; } = "";
    public string Family { get; set; } = "";
    public string Style { get; set; } = "";
    public int Weight { get; set; }
    public int MaxWeight { get; set; }
    public string Url { get; set; } = "";
}

/// <summary>字体文件使用站点文件存储，库清单由站点设置持久化。</summary>
internal sealed partial class ThemeFontLibrary(ISettingStore settings, ISettingBatch batch, IServiceProvider services,
    IDistributedLock writeLock, ILogger<ThemeFontLibrary> logger)
{
    private const string Setting = "netpress.theme-fonts";
    private const int MaxFaces = 100;

    internal async Task<ThemeFontFace[]> ListAsync(CancellationToken cancellationToken) =>
        [.. (await ReadAsync(cancellationToken)).Where(static face => !face.Removed)];

    internal async Task<ThemeFontFace?> UploadAsync(ReadOnlyMemory<byte> data, ThemeFontMetadata metadata, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(IFileStoreResolver)) is not IFileStoreResolver stores)
            return null;
        var files = stores.Default;
        var digest = Convert.ToHexStringLower(SHA256.HashData(data.Span));
        await using var lease = await writeLock.AcquireAsync(Setting, cancellationToken);
        var faces = await ReadAsync(cancellationToken);
        if (faces.FirstOrDefault(face => !face.Removed && face.Digest == digest) is { } existing)
            return existing;
        if (faces.Length >= MaxFaces)
            return null;
        var item = new ThemeFontFace
        {
            Id = Guid.NewGuid(),
            Family = metadata.Family,
            Style = metadata.Style,
            Weight = metadata.Weight,
            MaxWeight = metadata.MaxWeight,
            Format = metadata.Format,
            Storage = files.Name,
            Digest = digest,
        };
        using var stream = new MemoryStream(data.ToArray(), writable: false);
        await files.SaveAsync(item.Path, stream, cancellationToken);
        try
        {
            await SaveAsync([.. faces, item], cancellationToken);
        }
        catch
        {
            // 设置钩子可能在提交后报错。确认没有清单引用才回收文件。
            if (!(await ReadAsync(CancellationToken.None)).Any(face => face.Id == item.Id))
                await DeleteFileAsync(stores, item, CancellationToken.None);
            throw;
        }
        return item;
    }

    internal async Task<bool> DeleteAsync(string slug, Guid? faceId, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(IFileStoreResolver)) is not IFileStoreResolver stores)
            return false;
        await using var lease = await writeLock.AcquireAsync(Setting, cancellationToken);
        var faces = await ReadAsync(cancellationToken);
        var removed = faces.Where(face => face.Slug == slug && (faceId is null || face.Id == faceId)).ToArray();
        if (removed.Length == 0)
            return true;
        foreach (var face in removed)
            face.Removed = true;
        await SaveAsync(faces, cancellationToken);

        var deleted = new HashSet<Guid>();
        foreach (var face in removed)
        {
            if (await DeleteFileAsync(stores, face, CancellationToken.None))
                deleted.Add(face.Id);
        }
        if (deleted.Count > 0)
            await SaveAsync([.. faces.Where(face => !deleted.Contains(face.Id))], CancellationToken.None);
        return deleted.Count == removed.Length;
    }

    internal async Task<(Stream Stream, string ContentType)?> OpenAsync(Guid id, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(IFileStoreResolver)) is not IFileStoreResolver stores ||
            (await ListAsync(cancellationToken)).FirstOrDefault(face => face.Id == id) is not { } entry)
        {
            return null;
        }
        var stream = await stores.GetRequired(entry.Storage).OpenReadAsync(entry.Path, cancellationToken);
        return stream is null ? null : (stream, entry.ContentType);
    }

    internal static ThemeFontOption Option(ThemeFontFace face) => new()
    {
        Id = face.Id,
        Slug = face.Slug,
        Family = face.Family,
        Style = face.Style,
        Weight = face.Weight,
        MaxWeight = face.MaxWeight,
        Url = face.Url,
    };

    private async Task<ThemeFontFace[]> ReadAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(Setting, ThemeFontJsonContext.Default.ThemeFontFaceArray, cancellationToken) ?? [];

    private Task SaveAsync(ThemeFontFace[] faces, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToElement(faces, ThemeFontJsonContext.Default.ThemeFontFaceArray);
        // 先拿数据库写事务，避免 SQLite 在同时刷新预览时由读事务升级写锁。
        return batch.ExecuteAsync(ct => settings.SaveAsync(Setting, json, cancellationToken: ct), cancellationToken);
    }

    private async Task<bool> DeleteFileAsync(IFileStoreResolver stores, ThemeFontFace face, CancellationToken cancellationToken)
    {
        try
        {
            await stores.GetRequired(face.Storage).DeleteAsync(face.Path, cancellationToken);
            return true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogDeleteFailure(logger, face.Id, error);
            return false;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not remove site font {Id}")]
    private static partial void LogDeleteFailure(ILogger logger, Guid id, Exception error);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThemeFontFace[]))]
[JsonSerializable(typeof(ThemeFontOption))]
[JsonSerializable(typeof(ThemeFontOption[]))]
[JsonSerializable(typeof(ThemeFontActivation))]
[JsonSerializable(typeof(ThemeFontActivationResult))]
internal sealed partial class ThemeFontJsonContext : JsonSerializerContext;
