using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using NetPress.Localization.Po;

namespace NetPress.Localization;

/// <summary>
/// 每个 Shell 一份的翻译表仓库：按（文本域，语言）取一叠 PO 表，优先级从高到低是数据目录 <c>languages/</c> 里的、插件目录 <c>languages/</c> 里的、程序集自带的；
/// 每一层先找完整语言（<c>en-US</c>）再找语言部分（<c>en</c>）。文件改了几秒内重新加载；坏文件记日志并跳过。
/// </summary>
internal sealed class TranslationCatalogs
{
    private const int MaxCacheEntries = 128;
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(5);
    private readonly LocalizationOptions _options;
    private readonly IReadOnlyDictionary<string, string> _pluginDirectories;
    private readonly Func<string, string?>? _fallbackPluginDirectory;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(string Domain, string Locale, bool IncludeParents), Entry> _cache = new();
    private readonly object _reloadSync = new();
    private int _version;

    /// <summary>创建。</summary>
    /// <param name="options">配置。</param>
    /// <param name="pluginDirectories">本 Shell 启用的插件：ID → 目录（插件文本域的翻译表在它的 <c>languages/</c> 下）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="time">时钟（重查文件的节拍）。</param>
    /// <param name="fallbackPluginDirectory">按插件 ID 实时解析未启用插件目录的回调（仅用于后台元数据查表，不向客户端下发）。</param>
    public TranslationCatalogs(LocalizationOptions options, IReadOnlyDictionary<string, string> pluginDirectories, ILogger logger, TimeProvider time,
        Func<string, string?>? fallbackPluginDirectory = null)
    {
        _options = options;
        _pluginDirectories = pluginDirectories;
        _fallbackPluginDirectory = fallbackPluginDirectory;
        _logger = logger;
        _time = time;
    }

    /// <summary>有翻译表的文本域：核心与各插件。</summary>
    public IEnumerable<string> Domains => _pluginDirectories.Keys.Prepend(TextDomains.Core);

    /// <summary>加载过几轮（任一表重新加载就加一），给上层的缓存当版本号。</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>取一叠翻译表，优先级从高到低；一层都没有时为空列表。</summary>
    /// <param name="domain">文本域。</param>
    /// <param name="locale">语言代码。</param>
    /// <param name="includeParentCultures">包含父语言。</param>
    public IReadOnlyList<PoCatalog> Get(string domain, string locale, bool includeParentCultures = true)
    {
        var key = (domain, locale, includeParentCultures);
        var now = _time.GetTimestamp();
        if (_cache.TryGetValue(key, out var entry))
        {
            if (_time.GetElapsedTime(entry.CheckedAt, now) < RecheckInterval)
            {
                return entry.Layers;
            }

            if (!entry.IsStale())
            {
                entry.CheckedAt = now;
                return entry.Layers;
            }
        }

        lock (_reloadSync)
        {
            now = _time.GetTimestamp();
            if (_cache.TryGetValue(key, out entry))
            {
                if (_time.GetElapsedTime(entry.CheckedAt, now) < RecheckInterval)
                {
                    return entry.Layers;
                }

                if (!entry.IsStale())
                {
                    entry.CheckedAt = now;
                    return entry.Layers;
                }
            }

            var fresh = Load(domain, locale, includeParentCultures, now);
            if (_cache.Count >= MaxCacheEntries && !_cache.ContainsKey(key))
            {
                _cache.Clear();
            }

            _cache[key] = fresh;
            Interlocked.Increment(ref _version);
            return fresh.Layers;
        }
    }

    private Entry Load(string domain, string locale, bool includeParentCultures, long now)
    {
        var names = includeParentCultures ? Names(locale) : [locale];
        var layers = new List<PoCatalog>();
        var files = new List<(string Path, DateTime Stamp)>();

        if (!string.IsNullOrWhiteSpace(_options.LanguagesDirectory))
        {
            foreach (var name in names)
            {
                AddFile(Path.Combine(_options.LanguagesDirectory, $"{domain}-{name}.po"), layers, files);
            }
        }

        if (_pluginDirectories.TryGetValue(domain, out var pluginDirectory)
            || (_fallbackPluginDirectory?.Invoke(domain) is { } catalogDirectory && (pluginDirectory = catalogDirectory) is not null))
        {
            foreach (var name in names)
            {
                AddFile(Path.Combine(pluginDirectory, "languages", $"{domain}-{name}.po"), layers, files);
            }
        }

        if (string.Equals(domain, TextDomains.Core, StringComparison.Ordinal))
        {
            foreach (var name in names)
            {
                AddEmbedded($"languages/{domain}-{name}.po", layers);
            }
        }

        return new Entry(layers, files, now);
    }

    private void AddFile(string path, List<PoCatalog> layers, List<(string Path, DateTime Stamp)> files)
    {
        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        files.Add((path, stamp));
        if (stamp == DateTime.MinValue)
        {
            return;
        }

        try
        {
            layers.Add(PoParser.Parse(File.ReadAllText(path)));
        }
        catch (PoFormatException ex)
        {
            LocalizationLog.BadCatalog(_logger, path, ex.Line, ex.Message);
        }
        catch (IOException ex)
        {
            LocalizationLog.BadCatalog(_logger, path, 0, ex.Message);
        }
    }

    private void AddEmbedded(string name, List<PoCatalog> layers)
    {
        using var stream = typeof(TranslationCatalogs).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        try
        {
            layers.Add(PoParser.Parse(reader.ReadToEnd()));
        }
        catch (PoFormatException ex)
        {
            LocalizationLog.BadCatalog(_logger, name, ex.Line, ex.Message);
        }
    }

    /// <summary>完整代码与语言部分（相同就一个）。</summary>
    private static List<string> Names(string locale)
    {
        var names = new List<string> { locale };
        var culture = RequestLocale.CultureOf(locale).Parent;
        while (culture.Name.Length > 0)
        {
            if (!names.Contains(culture.Name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(culture.Name);
            }

            culture = culture.Parent;
        }

        return names;
    }

    private sealed class Entry(IReadOnlyList<PoCatalog> layers, IReadOnlyList<(string Path, DateTime Stamp)> files, long checkedAt)
    {
        private long _checkedAt = checkedAt;

        public IReadOnlyList<PoCatalog> Layers { get; } = layers;

        public long CheckedAt
        {
            get => Volatile.Read(ref _checkedAt);
            set => Volatile.Write(ref _checkedAt, value);
        }

        /// <summary>磁盘上的文件变过（新增、删除、改写）。</summary>
        public bool IsStale()
        {
            foreach (var (path, stamp) in files)
            {
                var current = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (current != stamp)
                {
                    return true;
                }
            }

            return false;
        }
    }
}

/// <summary>翻译子系统的日志。</summary>
internal static partial class LocalizationLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "翻译表 {Path} 第 {Line} 行有误，已跳过：{Error}")]
    public static partial void BadCatalog(ILogger logger, string path, int line, string error);
}
