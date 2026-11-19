using System.Diagnostics.CodeAnalysis;

namespace NetPress.Localization.Po;

/// <summary>PO / POT 文件里的一条消息（gettext 的一组 msgid）。</summary>
public sealed class PoEntry
{
    /// <summary>上下文（<c>msgctxt</c>）；没有为 <see langword="null"/>。</summary>
    public string? Context { get; init; }

    /// <summary>原文（<c>msgid</c>）。</summary>
    public required string Id { get; init; }

    /// <summary>复数原文（<c>msgid_plural</c>）；单数条目为 <see langword="null"/>。</summary>
    public string? PluralId { get; init; }

    /// <summary>译文：单数条目一项（<c>msgstr</c>），复数条目按复数形式的个数（<c>msgstr[n]</c>）；POT 里是空串。</summary>
    public IReadOnlyList<string> Translations { get; init; } = [];

    /// <summary>出处（<c>#:</c> 行），形如 <c>src/NetPress.Admin/Components/Pages/ContentList.razor:309</c>，路径用正斜杠、相对仓库根。</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>提取注释（<c>#.</c> 行，给译者的说明）。</summary>
    public IReadOnlyList<string> ExtractedComments { get; init; } = [];

    /// <summary>译者注释（<c># </c> 行）。</summary>
    public IReadOnlyList<string> TranslatorComments { get; init; } = [];

    /// <summary>标志（<c>#,</c> 行），如 <c>fuzzy</c>、<c>csharp-format</c>。</summary>
    public IReadOnlyList<string> Flags { get; init; } = [];

    /// <summary>查找键：上下文 + U+0004 + 原文（gettext 的约定）。</summary>
    public string Key => PoCatalog.KeyOf(Context, Id);

    /// <summary>标了 <c>fuzzy</c>（译文待校对，不采用）。</summary>
    public bool IsFuzzy => Flags.Contains("fuzzy", StringComparer.Ordinal);

    /// <summary>有可用的译文：第一形非空且不是 fuzzy。</summary>
    public bool IsTranslated => Translations.Count > 0 && Translations[0].Length > 0 && !IsFuzzy;
}

/// <summary>一份 PO / POT 文件：头部字段与条目，按键查找。</summary>
public sealed class PoCatalog
{
    private readonly Dictionary<string, PoEntry> _byKey;
    private readonly Lazy<OrchardCatalog> _runtime;

    internal OrchardCore.Localization.PortableObject.PortableObjectStringLocalizer Localizer(string? context) => _runtime.Value.Localizer(context);

    /// <summary>创建。</summary>
    /// <param name="headers">头部字段（照文件里的顺序）。</param>
    /// <param name="entries">条目（照文件里的顺序；同键的后者覆盖前者）。</param>
    public PoCatalog(IReadOnlyList<KeyValuePair<string, string>> headers, IReadOnlyList<PoEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(entries);
        Headers = headers;
        Entries = entries;
        _runtime = new Lazy<OrchardCatalog>(() => new OrchardCatalog(this));
        _byKey = new Dictionary<string, PoEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            _byKey[entry.Key] = entry;
        }

        var forms = Header("Plural-Forms");
        Plural = string.IsNullOrWhiteSpace(forms) ? PluralRule.Default : PluralRule.Parse(forms);
    }

    /// <summary>没有条目的空表。</summary>
    public static PoCatalog Empty { get; } = new([], []);

    /// <summary>头部字段（<c>Content-Type</c>、<c>Language</c>、<c>Plural-Forms</c>……），照文件里的顺序。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    /// <summary>条目，照文件里的顺序。</summary>
    public IReadOnlyList<PoEntry> Entries { get; }

    /// <summary>复数规则：来自 <c>Plural-Forms</c> 头；没写时是 gettext 缺省（两形，<c>n != 1</c>）。</summary>
    public PluralRule Plural { get; }

    /// <summary>取头部字段（名字不分大小写）；没有为 <see langword="null"/>。</summary>
    /// <param name="name">字段名。</param>
    public string? Header(string name)
    {
        foreach (var header in Headers)
        {
            if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }

    /// <summary>按上下文与原文查条目。</summary>
    /// <param name="context">上下文；没有为 <see langword="null"/>。</param>
    /// <param name="id">原文。</param>
    /// <param name="entry">找到的条目。</param>
    public bool TryGet(string? context, string id, [NotNullWhen(true)] out PoEntry? entry) => _byKey.TryGetValue(KeyOf(context, id), out entry);

    /// <summary>查找键：上下文为空就是原文，否则上下文 + U+0004 + 原文。</summary>
    /// <param name="context">上下文。</param>
    /// <param name="id">原文。</param>
    public static string KeyOf(string? context, string id) => string.IsNullOrEmpty(context) ? id : context + "\u0004" + id;
}

/// <summary>PO 文件格式有误。</summary>
public sealed class PoFormatException : Exception
{
    /// <summary>创建。</summary>
    public PoFormatException()
    {
    }

    /// <summary>创建。</summary>
    /// <param name="message">说明。</param>
    public PoFormatException(string message)
        : base(message)
    {
    }

    /// <summary>创建。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public PoFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建。</summary>
    /// <param name="message">说明。</param>
    /// <param name="line">出错的行号（从 1 数）。</param>
    public PoFormatException(string message, int line)
        : base(message)
    {
        Line = line;
    }

    /// <summary>出错的行号（从 1 数）；不知道为 0。</summary>
    public int Line { get; }
}
