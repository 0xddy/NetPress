using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Localization.Po;

namespace NetPress.Localization.Extraction;

/// <summary>
/// 扫一棵源码树生成 POT（<c>netpress i18n extract</c> 用它）：先 <see cref="DefaultFiles"/> 列出要扫的文件，
/// 再 <see cref="Scan"/> 提取原文，最后 <see cref="ToCatalog"/> 合成翻译表。输出是确定的（不带日期），可以提交进仓库。
/// </summary>
public sealed partial class PotExtractor
{
    /// <summary>仓库根下要扫的目录（有 <c>src/</c> 时）。</summary>
    private static readonly string[] SourceDirectories = ["src", "modules", "client/editor/src", "client/editor-sdk/src", "client/npui/src", "client/i18n/src"];

    /// <summary>路径里含这些片段的不扫（构建产物、依赖、静态资源、迁移、测试项目）。</summary>
    private static readonly string[] ExcludedFragments = ["/bin/", "/obj/", "/node_modules/", "/wwwroot/", "/Migrations/", ".Tests/"];

    /// <summary>这些后缀的不扫（生成的代码、测试与类型声明）。</summary>
    private static readonly string[] ExcludedSuffixes = [".g.cs", ".test.ts", ".test.tsx", ".d.ts"];

    /// <summary>运行期同时供服务端与浏览器读取的图标标签，不把任意 JSON 内容当成翻译键。</summary>
    private static readonly Dictionary<string, string> SharedLabelMetadata = new(StringComparer.Ordinal)
    {
        ["src/NetPress.Blocks/Icons/core-icons.json"] = "label",
        ["client/npui/icons/social-icons/social-icons.json"] = "titleKey",
    };

    private readonly string _root;

    /// <summary>创建。</summary>
    /// <param name="root">仓库根或插件根（绝对路径）。</param>
    public PotExtractor(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    /// <summary>缺省要扫的文件：仓库根扫 <c>src/</c>、<c>modules/</c> 与客户端包的 <c>src/</c>，插件根扫整棵树。相对根、正斜杠，按 Ordinal 排序。</summary>
    public IReadOnlyList<string> DefaultFiles()
    {
        var files = new List<string>();
        if (Directory.Exists(Path.Combine(_root, "src")))
        {
            foreach (var relative in SourceDirectories)
            {
                Collect(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)), files);
            }
        }
        else
        {
            Collect(_root, files);
        }

        foreach (var relative in SharedLabelMetadata.Keys)
        {
            if (File.Exists(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar))))
            {
                files.Add(relative);
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>读文件（UTF-8）并逐个提取，按给定顺序；读不到的文件跳过。</summary>
    /// <param name="relativeFiles">相对根的路径。</param>
    public IReadOnlyList<ExtractedMessage> Scan(IEnumerable<string> relativeFiles)
    {
        ArgumentNullException.ThrowIfNull(relativeFiles);
        var messages = new List<ExtractedMessage>();
        foreach (var file in relativeFiles)
        {
            if (string.IsNullOrWhiteSpace(file))
            {
                continue;
            }

            var relative = file.Replace('\\', '/');
            var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            messages.AddRange(IsSharedLabelMetadata(relative) ? ScanLabelMetadata(relative, text) : SourceScanner.Scan(relative, text));
        }

        return messages;
    }

    /// <summary>该来源的标签也需要进入浏览器中文回退表。</summary>
    internal static bool IsSharedLabelMetadata(string file) => SharedLabelMetadata.ContainsKey(file);

    /// <summary>仅收集既定图标元数据中的标签字段，保留真实文件与值所在行。</summary>
    internal static IReadOnlyList<ExtractedMessage> ScanLabelMetadata(string file, string text)
    {
        if (!SharedLabelMetadata.TryGetValue(file, out var labelProperty))
        {
            return [];
        }

        var messages = new List<ExtractedMessage>();
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes);
        var label = false;
        var line = 1;
        var position = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                label = reader.ValueTextEquals(labelProperty);
                continue;
            }

            if (label && reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 } key)
            {
                while (position < reader.TokenStartIndex)
                {
                    if (bytes[position++] == (byte)'\n')
                    {
                        line++;
                    }
                }

                messages.Add(new ExtractedMessage(null, key, null, file, line, null));
            }

            label = false;
        }

        return messages;
    }

    /// <summary>把提取到的原文合成 POT：同（上下文, 原文）并成一条，出处与译者说明去重，条目按原文再上下文排序。</summary>
    /// <param name="messages">提取到的原文。</param>
    /// <param name="domain">文本域（写进 <c>Project-Id-Version</c>）。</param>
    public static PoCatalog ToCatalog(IEnumerable<ExtractedMessage> messages, string domain)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        return new PoCatalog(Headers(domain), BuildEntries(messages));
    }

    /// <summary>POT 的头部：固定字段、固定顺序，不带日期。</summary>
    internal static List<KeyValuePair<string, string>> Headers(string domain) =>
    [
        KeyValuePair.Create("Project-Id-Version", domain),
        KeyValuePair.Create("MIME-Version", "1.0"),
        KeyValuePair.Create("Content-Type", "text/plain; charset=UTF-8"),
        KeyValuePair.Create("Content-Transfer-Encoding", "8bit"),
        KeyValuePair.Create("Language", string.Empty),
        KeyValuePair.Create("Plural-Forms", "nplurals=2; plural=(n != 1);"),
        KeyValuePair.Create("X-Generator", "netpress i18n extract"),
    ];

    /// <summary>合并、排序成条目。</summary>
    internal static List<PoEntry> BuildEntries(IEnumerable<ExtractedMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var byKey = new Dictionary<string, Accumulator>(StringComparer.Ordinal);
        var order = new List<Accumulator>();
        foreach (var message in messages)
        {
            var key = PoCatalog.KeyOf(message.Context, message.Id);
            if (!byKey.TryGetValue(key, out var accumulator))
            {
                accumulator = new Accumulator(message.Context, message.Id);
                byKey[key] = accumulator;
                order.Add(accumulator);
            }

            else if (accumulator.PluralId is not null && message.PluralId is not null && accumulator.PluralId != message.PluralId)
            {
                throw new InvalidOperationException($"同键的单复数声明不一致：{key}（{message.File}:{message.Line}）");
            }

            accumulator.PluralId ??= message.PluralId;

            accumulator.References.Add((message.File, message.Line));
            if (!string.IsNullOrEmpty(message.Comment) && !accumulator.Comments.Contains(message.Comment, StringComparer.Ordinal))
            {
                accumulator.Comments.Add(message.Comment);
            }
        }

        var entries = new List<PoEntry>(order.Count);
        foreach (var accumulator in order.OrderBy(static a => a.Id, StringComparer.Ordinal).ThenBy(static a => a.Context ?? string.Empty, StringComparer.Ordinal))
        {
            var references = accumulator.References
                .Distinct()
                .OrderBy(static r => r.File, StringComparer.Ordinal)
                .ThenBy(static r => r.Line)
                .Select(static r => $"{r.File}:{r.Line}")
                .ToList();
            var formatted = PlaceholderPattern().IsMatch(accumulator.Id)
                || (accumulator.PluralId is not null && PlaceholderPattern().IsMatch(accumulator.PluralId));
            entries.Add(new PoEntry
            {
                Context = accumulator.Context,
                Id = accumulator.Id,
                PluralId = accumulator.PluralId,
                Translations = accumulator.PluralId is null ? [string.Empty] : [string.Empty, string.Empty],
                References = references,
                ExtractedComments = accumulator.Comments,
                Flags = formatted ? ["csharp-format"] : [],
            });
        }

        return entries;
    }

    private void Collect(string directory, List<string> files)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
            if (Included(relative))
            {
                files.Add(relative);
            }
        }
    }

    private static bool Included(string relative)
    {
        if (!SourceScanner.Supports(relative))
        {
            return false;
        }

        var probe = "/" + relative;
        foreach (var fragment in ExcludedFragments)
        {
            if (probe.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var suffix in ExcludedSuffixes)
        {
            if (relative.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"\{[0-9]")]
    private static partial Regex PlaceholderPattern();

    /// <summary>合并同一条原文时的中间状态。</summary>
    private sealed class Accumulator(string? context, string id)
    {
        public string? Context { get; } = context;

        public string Id { get; } = id;

        public string? PluralId { get; set; }

        public List<(string File, int Line)> References { get; } = [];

        public List<string> Comments { get; } = [];
    }
}
