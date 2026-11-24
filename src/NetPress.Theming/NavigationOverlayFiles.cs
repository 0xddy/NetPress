using System.Text.Json;
using NetPress.Blocks;

namespace NetPress.Theming;

/// <summary>从活动主题链读取 WordPress 导航覆盖层；只读取普通主题文件，不追随符号链接。</summary>
public sealed class NavigationOverlayFiles : INavigationOverlayFiles
{
    private readonly ThemeDirectory _directory;
    private readonly IWordPressBlockReader? _reader;
    private readonly IBlockSanitizer? _sanitizer;

    /// <summary>创建文件源；未启用区块或导入子系统时仍可列出模板，但不读取未清洗的正文。</summary>
    /// <param name="directory">主题目录。</param>
    /// <param name="reader">可选的 WordPress 正文解析器。</param>
    /// <param name="sanitizer">可选的区块清洗器。</param>
    public NavigationOverlayFiles(ThemeDirectory directory, IWordPressBlockReader? reader = null, IBlockSanitizer? sanitizer = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _directory = directory;
        _reader = reader;
        _sanitizer = sanitizer;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, string>> ListAsync(string theme, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var chain = Chain(theme);
        var declarations = new Dictionary<string, (string? Area, string Title)>(StringComparer.Ordinal);
        foreach (var entry in chain)
        {
            if (await ReadFileAsync(entry, ThemeDirectory.ManifestFileName, cancellationToken).ConfigureAwait(false) is not { } json)
            {
                continue;
            }
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("templateParts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object || Text(part, "name") is not { } slug || !ValidSlug(theme, slug))
                    {
                        continue;
                    }
                    var title = Text(part, "title");
                    declarations.TryAdd(slug, (Text(part, "area"), string.IsNullOrWhiteSpace(title) ? slug : title));
                }
            }
            catch (JsonException)
            {
                // 正在替换的清单或损坏的声明不影响其它主题文件。
            }
        }

        return declarations.Where(item => item.Value.Area == "navigation-overlay"
                && chain.Any(entry => SafeFile(entry, Path.Combine("parts", item.Key + ".html")) is not null))
            .OrderBy(static item => item.Key, StringComparer.Ordinal)
            .ToDictionary(static item => item.Key, static item => item.Value.Title, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<BlockTree?> ReadAsync(string theme, string slug, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_reader is null || _sanitizer is null || !ValidSlug(theme, slug))
        {
            return null;
        }
        foreach (var entry in Chain(theme))
        {
            if (await ReadFileAsync(entry, Path.Combine("parts", slug + ".html"), cancellationToken).ConfigureAwait(false) is { } markup)
            {
                return _sanitizer.Sanitize(_reader.Read(markup), new SanitizeContext(false) { AllowCustomCss = true });
            }
        }
        return null;
    }

    private IReadOnlyList<ThemeInfo> Chain(string theme)
    {
        try
        {
            return _directory.ResolveChain(theme);
        }
        catch (InvalidOperationException)
        {
            // 与主题文件清单一致，损坏的父主题链只保留当前主题。
            return _directory.Find(theme) is { } current ? [current] : [];
        }
    }

    private static bool ValidSlug(string theme, string slug) =>
        !string.IsNullOrEmpty(slug) && NavigationOverlayTemplate.ResolveSlug(slug, theme) == slug;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? SafeFile(ThemeInfo theme, string relative)
    {
        try
        {
            var root = Path.GetFullPath(theme.Directory);
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, comparison)
                || !File.Exists(full) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
            // 只检查主题根目录内部的相对路径段，避免宿主机挂载/临时目录自身带符号链接（如 macOS /tmp -> /private/tmp）导致误拒。
            var rootTrimmed = Path.TrimEndingDirectorySeparator(root);
            for (var directory = new DirectoryInfo(Path.GetDirectoryName(full)!);
                directory is not null && !Path.TrimEndingDirectorySeparator(directory.FullName).Equals(rootTrimmed, comparison);
                directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return null;
                }
            }
            return full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<string?> ReadFileAsync(ThemeInfo theme, string relative, CancellationToken cancellationToken)
    {
        if (SafeFile(theme, relative) is not { } full)
        {
            return null;
        }
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            // 打开后再验证一次，主题安装或文件替换期间失效的路径不参与渲染。
            if (SafeFile(theme, relative) is null)
            {
                return null;
            }
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
