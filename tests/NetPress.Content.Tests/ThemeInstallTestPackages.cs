using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Themes;

namespace NetPress.Contents.Tests;

/// <summary>
/// 在内存里拼主题包：<c>theme.json</c> + 一个带记号的首页模板 + <c>assets/main.css</c>（可选截图、程序集、nuspec），
/// 可以放在包根或唯一一层顶级目录下（WordPress 式的 zip）。
/// </summary>
internal static class ThemeInstallTestPackages
{
    /// <summary>拼一个主题包。</summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="prefix">顶级目录（如 <c>my-theme/</c>）；空为包根。</param>
    /// <param name="marker">首页模板里的记号（断言前台换了没有）；空为 <c>{id} {version}</c>。</param>
    /// <param name="manifestExtra">清单里额外的属性（以逗号开头的 JSON 片段）。</param>
    /// <param name="screenshot">是否带 <c>assets/screenshot.png</c>。</param>
    /// <param name="nuspecId">给了就带一份 nuspec（nupkg）。</param>
    /// <param name="nuspecVersion">nuspec 里的版本；空同 <paramref name="version"/>。</param>
    /// <param name="extra">额外条目。</param>
    /// <returns>包内容。</returns>
    public static byte[] Theme(
        string id,
        string version = "1.0.0",
        string prefix = "",
        string? marker = null,
        string? manifestExtra = null,
        bool screenshot = false,
        string? nuspecId = null,
        string? nuspecVersion = null,
        IEnumerable<(string Path, byte[] Content)>? extra = null)
    {
        var text = marker ?? id + " " + version;
        var entries = new List<(string Path, byte[] Content)>
        {
            (prefix + "theme.json", Encoding.UTF8.GetBytes(Manifest(id, version, manifestExtra))),
            (prefix + "templates/index.liquid", Encoding.UTF8.GetBytes("{% layout 'base' %}<p class=\"marker\">" + text + "</p>")),
            (prefix + "assets/main.css", Encoding.UTF8.GetBytes("/* " + text + " */ body { color: #123456; }")),
        };
        if (screenshot)
        {
            entries.Add((prefix + "assets/screenshot.png", ApiClient.Pixel));
        }

        if (nuspecId is not null)
        {
            entries.Add(($"{nuspecId}.nuspec", Encoding.UTF8.GetBytes(Nuspec(nuspecId, nuspecVersion ?? version))));
        }

        if (extra is not null)
        {
            entries.AddRange(extra);
        }

        return Zip(entries);
    }

    /// <summary>主题清单。</summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="extra">额外的属性（以逗号开头的 JSON 片段）。</param>
    /// <returns>JSON。</returns>
    public static string Manifest(string id, string version = "1.0.0", string? extra = null) =>
        $$"""{ "id": "{{id}}", "name": "Theme {{id}}", "version": "{{version}}", "author": "测试"{{extra}} }""";

    /// <summary>按给定条目原样拼一个 zip。</summary>
    /// <param name="entries">条目。</param>
    /// <returns>zip 内容。</returns>
    public static byte[] Zip(IEnumerable<(string Path, byte[] Content)> entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                // 固定时间：同样的条目拼出同样的字节（同一个包的哈希不变）
                var entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open();
                stream.Write(content);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>小写十六进制的 SHA-256。</summary>
    /// <param name="content">内容。</param>
    /// <returns>哈希。</returns>
    public static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static string Nuspec(string id, string version) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
          <metadata>
            <id>{id}</id>
            <version>{version}</version>
            <description>theme</description>
            <authors>netpress</authors>
            <tags>netpress-theme</tags>
            <packageTypes>
              <packageType name="NetPressTheme" />
            </packageTypes>
          </metadata>
        </package>
        """;
}

/// <summary>内存里的共享包存储：两个站点共用一个，模拟多实例的 <c>plugin_packages</c>。</summary>
internal sealed class MemoryPackageStore : IPluginPackageStore, IThemePackageSyncHistory
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Id, string Version), (StoredPackageInfo Info, byte[] Content)> _rows = [];
    private readonly Dictionary<string, Guid> _generations = new(StringComparer.Ordinal);
    private readonly HashSet<(string Id, Guid Generation)> _removed = [];

    /// <summary>为真时存包失败（模拟存储一时连不上）。</summary>
    public bool FailSaves { get; set; }

    public Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<StoredPackageInfo>>([.. _rows.Values.Select(static r => r.Info).OrderBy(static r => r.Id, StringComparer.Ordinal).ThenBy(static r => r.Version, StringComparer.Ordinal)]);
        }
    }

    public Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult<Stream?>(_rows.TryGetValue((pluginId, version), out var row) ? new MemoryStream(row.Content, writable: false) : null);
        }
    }

    public async Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default)
    {
        if (FailSaves)
        {
            throw new InvalidOperationException("存储连不上");
        }

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        lock (_lock)
        {
            if (!_generations.ContainsKey(info.Id))
            {
                _generations[info.Id] = Guid.NewGuid();
            }

            _rows[(info.Id, info.Version)] = (info, buffer.ToArray());
        }
    }

    public Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var keys = _rows.Keys.Where(k => k.Id == pluginId && (version is null || k.Version == version)).ToList();
            foreach (var key in keys)
            {
                _rows.Remove(key);
            }

            if (version is null && keys.Count > 0 && _generations.Remove(pluginId, out var generation))
            {
                _removed.Add((pluginId, generation));
            }

            return Task.FromResult(keys.Count > 0);
        }
    }

    /// <inheritdoc />
    public Task<Guid?> ObserveAsync(string themeId, string sha256, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var found = _rows.Values.Any(r => r.Info.Id == themeId && string.Equals(r.Info.Sha256, sha256, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult<Guid?>(found ? _generations[themeId] : null);
        }
    }

    /// <inheritdoc />
    public Task<bool> WasRemovedAsync(string themeId, Guid generation, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(!_rows.Keys.Any(k => k.Id == themeId) && _removed.Contains((themeId, generation)));
        }
    }

    /// <summary>模拟恢复到安装前的空快照：包行和之后产生的安装、卸载记录均不存在。</summary>
    public void RestoreEmptySnapshot()
    {
        lock (_lock)
        {
            _rows.Clear();
            _generations.Clear();
            _removed.Clear();
        }
    }
}
