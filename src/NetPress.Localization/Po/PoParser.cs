using System.Globalization;
using System.Text;

namespace NetPress.Localization.Po;

/// <summary>读 PO / POT 文本。</summary>
public static class PoParser
{
    /// <summary>解析。</summary>
    /// <param name="text">文件内容（UTF-8 已解码；开头的 BOM 忽略）。</param>
    /// <returns>翻译表。</returns>
    /// <exception cref="PoFormatException">格式有误。</exception>
    public static PoCatalog Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new Reader().Read(text);
    }

    /// <summary>续行接到哪个字符串上。</summary>
    private enum Target
    {
        /// <summary>没有可接续的字符串。</summary>
        None,

        /// <summary><c>msgctxt</c>。</summary>
        Context,

        /// <summary><c>msgid</c>。</summary>
        Id,

        /// <summary><c>msgid_plural</c>。</summary>
        PluralId,

        /// <summary>最后一条 <c>msgstr</c>。</summary>
        Translation,
    }

    /// <summary>逐行状态机：空行结束当前条目，注释、关键字、续行各走一条分支。</summary>
    private sealed class Reader
    {
        private static readonly char[] Spaces = [' ', '\t'];

        private readonly List<KeyValuePair<string, string>> _headers = [];
        private readonly List<PoEntry> _entries = [];

        private PendingEntry? _pending;
        private bool _headerSeen;

        /// <summary>读完整篇文本。</summary>
        internal PoCatalog Read(string text)
        {
            var content = text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
            var lines = content.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var number = index + 1;
                var line = lines[index].Trim();
                if (line.Length == 0)
                {
                    Flush();
                }
                else if (line[0] == '#')
                {
                    ReadComment(line);
                }
                else if (line[0] == '"')
                {
                    ReadContinuation(line, number);
                }
                else
                {
                    ReadKeyword(line, number);
                }
            }

            Flush();
            return new PoCatalog(_headers, _entries);
        }

        /// <summary>注释行：<c># </c>、<c>#.</c>、<c>#:</c>、<c>#,</c>、<c>#|</c>、<c>#~</c>。</summary>
        private void ReadComment(string line)
        {
            var marker = line.Length > 1 ? line[1] : ' ';
            if (marker == '~')
            {
                // 过时条目：整条忽略
                if (_pending is { HasId: true })
                {
                    Flush();
                }

                _pending ??= new PendingEntry();
                _pending.Obsolete = true;
                _pending.Last = Target.None;
                return;
            }

            // 注释开头意味着上一条结束（容忍条目之间没有空行）
            if (_pending is { HasId: true } or { Obsolete: true })
            {
                Flush();
            }

            var pending = _pending ??= new PendingEntry();
            pending.Last = Target.None;
            switch (marker)
            {
                case '.':
                    pending.ExtractedComments.Add(line[2..].Trim());
                    break;
                case ':':
                    foreach (var reference in line[2..].Split(Spaces, StringSplitOptions.RemoveEmptyEntries))
                    {
                        pending.References.Add(reference);
                    }

                    break;
                case ',':
                    foreach (var flag in line[2..].Split(','))
                    {
                        var trimmed = flag.Trim();
                        if (trimmed.Length > 0)
                        {
                            pending.Flags.Add(trimmed);
                        }
                    }

                    break;
                case '|':
                    // 旧原文：忽略
                    break;
                default:
                    pending.TranslatorComments.Add(line[1..].Trim());
                    break;
            }
        }

        /// <summary>以 <c>"</c> 开头的续行：接到上一个字符串后面。</summary>
        private void ReadContinuation(string line, int number)
        {
            if (_pending is { Obsolete: true })
            {
                return;
            }

            if (_pending is null || _pending.Last == Target.None)
            {
                throw new PoFormatException("续行的字符串前面没有可以接续的关键字。", number);
            }

            var value = PoText.ReadString(line, 0, number);
            switch (_pending.Last)
            {
                case Target.Context:
                    _pending.Context += value;
                    break;
                case Target.Id:
                    _pending.Id += value;
                    break;
                case Target.PluralId:
                    _pending.PluralId += value;
                    break;
                default:
                    _pending.Translations[^1] += value;
                    break;
            }
        }

        /// <summary>关键字行。</summary>
        private void ReadKeyword(string line, int number)
        {
            if (_pending is { Obsolete: true })
            {
                Flush();
            }

            if (PoText.IsKeyword(line, "msgctxt"))
            {
                if (_pending is { HasId: true })
                {
                    Flush();
                }

                var pending = _pending ??= new PendingEntry();
                if (pending.Context is not null)
                {
                    throw new PoFormatException("一条消息里出现了两个 msgctxt。", number);
                }

                pending.Context = PoText.ReadString(line, "msgctxt".Length, number);
                pending.Last = Target.Context;
                return;
            }

            if (PoText.IsKeyword(line, "msgid_plural"))
            {
                var pending = Current(number, "msgid_plural");
                if (pending.PluralId is not null)
                {
                    throw new PoFormatException("一条消息里出现了两个 msgid_plural。", number);
                }

                if (pending.Translations.Count > 0)
                {
                    throw new PoFormatException("msgid_plural 必须写在 msgstr 前面。", number);
                }

                pending.PluralId = PoText.ReadString(line, "msgid_plural".Length, number);
                pending.Last = Target.PluralId;
                return;
            }

            if (PoText.IsKeyword(line, "msgid"))
            {
                if (_pending is { HasId: true })
                {
                    Flush();
                }

                var pending = _pending ??= new PendingEntry();
                pending.Id = PoText.ReadString(line, "msgid".Length, number);
                pending.Last = Target.Id;
                return;
            }

            if (line.StartsWith("msgstr[", StringComparison.Ordinal))
            {
                var close = line.IndexOf(']', "msgstr[".Length);
                if (close < 0)
                {
                    throw new PoFormatException("msgstr[ 后面缺少 ]。", number);
                }

                var digits = line.AsSpan("msgstr[".Length, close - "msgstr[".Length).Trim();
                if (digits.Length == 0 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
                {
                    throw new PoFormatException("msgstr[] 里的下标不是非负整数。", number);
                }

                var pending = Current(number, "msgstr");
                if (pending.PluralId is null)
                {
                    throw new PoFormatException("没有 msgid_plural 的消息不能用 msgstr[n]。", number);
                }

                if (ordinal != pending.Translations.Count)
                {
                    throw new PoFormatException("msgstr[n] 的下标必须从 0 起逐个连续。", number);
                }

                pending.Translations.Add(PoText.ReadString(line, close + 1, number));
                pending.Last = Target.Translation;
                return;
            }

            if (PoText.IsKeyword(line, "msgstr"))
            {
                var pending = Current(number, "msgstr");
                if (pending.PluralId is not null)
                {
                    throw new PoFormatException("有 msgid_plural 的消息要用 msgstr[n]。", number);
                }

                if (pending.Translations.Count > 0)
                {
                    throw new PoFormatException("一条消息里出现了两个 msgstr。", number);
                }

                pending.Translations.Add(PoText.ReadString(line, "msgstr".Length, number));
                pending.Last = Target.Translation;
                return;
            }

            throw new PoFormatException("不认识的关键字。", number);
        }

        /// <summary>取当前条目；必须已经有 <c>msgid</c>。</summary>
        private PendingEntry Current(int number, string keyword)
        {
            if (_pending is null || !_pending.HasId)
            {
                throw new PoFormatException(keyword + " 前面没有 msgid。", number);
            }

            return _pending;
        }

        /// <summary>结束当前条目：头部进 Headers，过时与只有注释的丢掉，其余进 Entries。</summary>
        private void Flush()
        {
            var pending = _pending;
            _pending = null;
            if (pending is null || pending.Obsolete || pending.Id is null)
            {
                return;
            }

            if (!_headerSeen && pending.Id.Length == 0 && pending.Context is null)
            {
                _headerSeen = true;
                ReadHeaders(pending);
                return;
            }

            _entries.Add(new PoEntry
            {
                Context = pending.Context,
                Id = pending.Id,
                PluralId = pending.PluralId,
                Translations = pending.Translations.ToArray(),
                References = pending.References.ToArray(),
                ExtractedComments = pending.ExtractedComments.ToArray(),
                TranslatorComments = pending.TranslatorComments.ToArray(),
                Flags = pending.Flags.ToArray(),
            });
        }

        /// <summary>头部条目的 msgstr 按行拆成 <c>名: 值</c>。</summary>
        private void ReadHeaders(PendingEntry pending)
        {
            if (pending.Translations.Count == 0)
            {
                return;
            }

            foreach (var line in pending.Translations[0].Split('\n'))
            {
                var colon = line.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }

                var name = line[..colon].Trim();
                if (name.Length == 0)
                {
                    continue;
                }

                _headers.Add(new KeyValuePair<string, string>(name, line[(colon + 1)..].Trim()));
            }
        }
    }

    /// <summary>读到一半的条目。</summary>
    private sealed class PendingEntry
    {
        /// <summary>译者注释。</summary>
        internal List<string> TranslatorComments { get; } = [];

        /// <summary>提取注释。</summary>
        internal List<string> ExtractedComments { get; } = [];

        /// <summary>出处。</summary>
        internal List<string> References { get; } = [];

        /// <summary>标志。</summary>
        internal List<string> Flags { get; } = [];

        /// <summary>译文，按 msgstr 出现的顺序。</summary>
        internal List<string> Translations { get; } = [];

        /// <summary>上下文。</summary>
        internal string? Context { get; set; }

        /// <summary>原文。</summary>
        internal string? Id { get; set; }

        /// <summary>复数原文。</summary>
        internal string? PluralId { get; set; }

        /// <summary>整条是 <c>#~</c> 过时条目。</summary>
        internal bool Obsolete { get; set; }

        /// <summary>续行接到哪里。</summary>
        internal Target Last { get; set; }

        /// <summary>已经读到 <c>msgid</c>。</summary>
        internal bool HasId => Id is not null;
    }
}

/// <summary>写 PO / POT 文本（输出确定：同一份表写出来一字不差）。</summary>
public static class PoWriter
{
    /// <summary>写成文本。</summary>
    /// <param name="catalog">翻译表。</param>
    /// <returns>PO 文本，LF 换行，末尾一个换行。</returns>
    public static string Write(PoCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var builder = new StringBuilder();
        builder.Append("msgid \"\"\n").Append("msgstr \"\"\n");
        foreach (var header in catalog.Headers)
        {
            builder.Append('"')
                .Append(PoText.Escape(header.Key))
                .Append(": ")
                .Append(PoText.Escape(header.Value))
                .Append("\\n\"\n");
        }

        foreach (var entry in catalog.Entries)
        {
            builder.Append('\n');
            WriteEntry(builder, entry);
        }

        return builder.ToString();
    }

    /// <summary>写一条：注释、出处、标志、上下文、原文、译文。</summary>
    private static void WriteEntry(StringBuilder builder, PoEntry entry)
    {
        foreach (var comment in entry.TranslatorComments)
        {
            builder.Append(comment.Length == 0 ? "#" : "# " + comment).Append('\n');
        }

        foreach (var comment in entry.ExtractedComments)
        {
            builder.Append(comment.Length == 0 ? "#." : "#. " + comment).Append('\n');
        }

        foreach (var reference in entry.References)
        {
            builder.Append("#: ").Append(reference).Append('\n');
        }

        if (entry.Flags.Count > 0)
        {
            builder.Append("#, ").Append(string.Join(", ", entry.Flags)).Append('\n');
        }

        if (entry.Context is not null)
        {
            PoText.AppendString(builder, "msgctxt", entry.Context);
        }

        PoText.AppendString(builder, "msgid", entry.Id);
        if (entry.PluralId is null)
        {
            PoText.AppendString(builder, "msgstr", entry.Translations.Count > 0 ? entry.Translations[0] : string.Empty);
            return;
        }

        PoText.AppendString(builder, "msgid_plural", entry.PluralId);
        if (entry.Translations.Count == 0)
        {
            builder.Append("msgstr[0] \"\"\n").Append("msgstr[1] \"\"\n");
            return;
        }

        for (var index = 0; index < entry.Translations.Count; index++)
        {
            PoText.AppendString(builder, "msgstr[" + index.ToString(CultureInfo.InvariantCulture) + "]", entry.Translations[index]);
        }
    }
}

/// <summary>PO 文本里的引号字符串：转义、读、写。</summary>
file static class PoText
{
    /// <summary>这一行是不是以某个关键字开头（后面要么到行尾，要么是空白或引号）。</summary>
    internal static bool IsKeyword(string line, string keyword)
        => line.StartsWith(keyword, StringComparison.Ordinal)
            && (line.Length == keyword.Length || line[keyword.Length] == '"' || char.IsWhiteSpace(line[keyword.Length]));

    /// <summary>从 <paramref name="start"/> 起读一个引号字符串，解转义；后面只允许空白。</summary>
    internal static string ReadString(string line, int start, int number)
    {
        var position = start;
        while (position < line.Length && char.IsWhiteSpace(line[position]))
        {
            position++;
        }

        if (position >= line.Length || line[position] != '"')
        {
            throw new PoFormatException("这里应当是一个用引号括起来的字符串。", number);
        }

        position++;
        var builder = new StringBuilder();
        var closed = false;
        while (position < line.Length)
        {
            var current = line[position++];
            if (current == '"')
            {
                closed = true;
                break;
            }

            if (current != '\\')
            {
                builder.Append(current);
                continue;
            }

            if (position >= line.Length)
            {
                throw new PoFormatException("字符串末尾的反斜杠转义不完整。", number);
            }

            var escaped = line[position++];
            builder.Append(escaped switch
            {
                'n' => '\n',
                't' => '\t',
                'r' => '\r',
                '"' => '"',
                '\\' => '\\',
                _ => escaped,
            });
        }

        if (!closed)
        {
            throw new PoFormatException("字符串没有闭合的引号。", number);
        }

        while (position < line.Length && char.IsWhiteSpace(line[position]))
        {
            position++;
        }

        if (position < line.Length)
        {
            throw new PoFormatException("字符串后面有多余的内容。", number);
        }

        return builder.ToString();
    }

    /// <summary>写 <c>关键字 "值"</c>；不折行，含换行的值用 gettext 的多行写法。</summary>
    internal static void AppendString(StringBuilder builder, string keyword, string value)
    {
        if (!value.Contains('\n', StringComparison.Ordinal))
        {
            builder.Append(keyword).Append(" \"").Append(Escape(value)).Append("\"\n");
            return;
        }

        builder.Append(keyword).Append(" \"\"\n");
        var segments = value.Split('\n');
        // 最后一段为空说明值以换行结束，那一段不单独写
        var count = segments[^1].Length == 0 ? segments.Length - 1 : segments.Length;
        for (var index = 0; index < count; index++)
        {
            builder.Append('"').Append(Escape(segments[index]));
            if (index < segments.Length - 1)
            {
                builder.Append("\\n");
            }

            builder.Append("\"\n");
        }
    }

    /// <summary>转义 <c>\\</c>、<c>\"</c>、<c>\n</c>、<c>\t</c>、<c>\r</c>。</summary>
    internal static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var current in value)
        {
            switch (current)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    builder.Append(current);
                    break;
            }
        }

        return builder.ToString();
    }
}
