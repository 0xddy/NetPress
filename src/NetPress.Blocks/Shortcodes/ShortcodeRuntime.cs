using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace NetPress.Blocks.Shortcodes;

/// <summary>原生标签与属性语法；先处理 HTML 属性，再执行正文一次，不隐式递归处理器的输出。</summary>
public sealed partial class ShortcodeRuntime(IShortcodeRegistry registry) : IShortcodeRuntime
{
    internal static readonly ShortcodeRuntime Default = new(BuiltinShortcodes.Default);

    private static readonly ConcurrentDictionary<string, Regex> PatternCache = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<int> Depth = new();
    private static readonly int[] ValueGroups = [2, 4, 6, 7, 8, 9];
    private static readonly HashSet<string> ExemptUnautopTags = new(["pre", "code", "script", "style"], StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async ValueTask<Html> RenderAsync(string html, BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(context);
        if (!html.Contains('[', StringComparison.Ordinal) || registry.All.Count == 0 || Depth.Value >= 32)
            return new Html(html);
        context.CancellationToken.ThrowIfCancellationRequested();
        var key = string.Join('\0', registry.All.Select(static value => value.Tag));
        if (!PatternCache.TryGetValue(key, out var pattern))
        {
            var tags = string.Join('|', registry.All.Select(static value => Regex.Escape(value.Tag)));
            pattern = new Regex(@"\[(\[)?(" + tags + @")(?![\w-])([^\]\/]*(?:\/(?!\])[^\]\/]*)*?)(?:(\/)\]|\](?:(?(1)(?!\]))((?>[^\[]*)(?:\[(?!\/\2\])(?>[^\[]*))*)\[\/\2\])?)(\])?", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
            if (PatternCache.Count >= 32)
            {
                PatternCache.Clear();
            }

            PatternCache[key] = pattern;
        }

        var originalHtml = html;
        Depth.Value++;
        try
        {
            if (!pattern.IsMatch(html))
                return new Html(html);
            html = Unautop(html, registry);
            var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
            var prefix = "\u0001shortcode_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + "_";
            var tokenPattern = new Regex(Regex.Escape(prefix) + @"[0-9]+\u0002", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
            var masked = await MaskHtmlAsync(html, pattern, context, tokens, prefix).ConfigureAwait(false);
            var result = await ReplaceAsync(masked, pattern, context, Restore).ConfigureAwait(false);
            return new Html(Restore(result));

            string Restore(string value) => tokenPattern.Replace(value, match => tokens.GetValueOrDefault(match.Value, match.Value));
        }
        catch (RegexMatchTimeoutException)
        {
            return new Html(originalHtml);
        }
        finally { Depth.Value--; }
    }

    private async ValueTask<string> ReplaceAsync(string text, Regex pattern, BlockRenderContext context, Func<string, string>? restore = null)
    {
        // 先完成匹配，超时不会在已执行一半处理器后再重演。
        var matches = pattern.Matches(text).Cast<Match>().ToArray();
        var result = new StringBuilder();
        var offset = 0;
        foreach (var match in matches)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            result.Append(text, offset, match.Index - offset);
            if (match.Groups[1].Value == "[" && match.Groups[6].Value == "]")
            {
                result.Append(match.Value.AsSpan(1, match.Length - 2));
            }
            else if (registry.Find(match.Groups[2].Value) is { } definition)
            {
                var (attributes, arguments) = ParseAttributes(match.Groups[3].Value);
                var content = match.Groups[5].Success ? match.Groups[5].Value : null;
                if (content is not null && restore is not null)
                    content = restore(content);
                result.Append(match.Groups[1].Value).Append((await definition.Handler(definition.Tag, attributes, arguments, content, context).ConfigureAwait(false)).Value).Append(match.Groups[6].Value);
            }
            else
            {
                result.Append(match.Value);
            }
            offset = match.Index + match.Length;
        }
        return result.Append(text, offset, text.Length - offset).ToString();
    }

    private async ValueTask<string> MaskHtmlAsync(string html, Regex pattern, BlockRenderContext context, Dictionary<string, string> tokens, string prefix)
    {
        var protectedHtml = new StringBuilder(html.Length);
        var offset = 0;
        for (var i = 0; i < html.Length;)
        {
            if (html[i] != '<')
            {
                i++;
                continue;
            }

            if (html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                var blockEnd = end >= 0 ? end + 3 : html.Length;
                protectedHtml.Append(html, offset, i - offset).Append(AllocateToken(html[i..blockEnd]));
                i = blockEnd;
                offset = blockEnd;
                continue;
            }

            if (html.AsSpan(i).StartsWith("<![CDATA[", StringComparison.Ordinal))
            {
                var end = html.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                var blockEnd = end >= 0 ? end + 3 : html.Length;
                protectedHtml.Append(html, offset, i - offset).Append(AllocateToken(html[i..blockEnd]));
                i = blockEnd;
                offset = blockEnd;
                continue;
            }

            if (TryScanHtmlTag(html, i, out var tagEnd, out var isClose, out var isSelfClosing, out _, out var tagName))
            {
                protectedHtml.Append(html, offset, i - offset);
                if (!isClose && !isSelfClosing && ExemptUnautopTags.Contains(tagName))
                {
                    var subtreeEnd = ScanExemptSubtreeEnd(html, tagEnd, tagName);
                    protectedHtml.Append(AllocateToken(html[i..subtreeEnd]));
                    i = subtreeEnd;
                    offset = subtreeEnd;
                    continue;
                }

                var processed = await AttributesAsync(html[i..tagEnd], pattern, context).ConfigureAwait(false);
                protectedHtml.Append(AllocateToken(processed));
                i = tagEnd;
                offset = tagEnd;
                continue;
            }

            i++;
        }

        return protectedHtml.Append(html, offset, html.Length - offset).ToString();

        string AllocateToken(string value)
        {
            var token = prefix + tokens.Count.ToString(CultureInfo.InvariantCulture) + "\u0002";
            tokens[token] = value;
            return token;
        }
    }

    private static int ScanExemptSubtreeEnd(string html, int from, string tagName)
    {
        var depth = 1;
        for (var i = from; i < html.Length;)
        {
            if (html[i] != '<')
            {
                i++;
                continue;
            }

            if (html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end >= 0 ? end + 3 : html.Length;
                continue;
            }

            if (html.AsSpan(i).StartsWith("<![CDATA[", StringComparison.Ordinal))
            {
                var end = html.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                i = end >= 0 ? end + 3 : html.Length;
                continue;
            }

            if (TryScanHtmlTag(html, i, out var tagEnd, out var isClose, out var isSelfClosing, out _, out var candidate))
            {
                if (string.Equals(candidate, tagName, StringComparison.OrdinalIgnoreCase))
                {
                    if (isClose)
                    {
                        depth--;
                        if (depth <= 0)
                            return tagEnd;
                    }
                    else if (!isSelfClosing)
                    {
                        depth++;
                    }
                }
                i = tagEnd;
                continue;
            }

            i++;
        }
        return html.Length;
    }

    private async ValueTask<string> AttributesAsync(string tag, Regex pattern, BlockRenderContext context)
    {
        if (!tag.Contains('[', StringComparison.Ordinal))
            return tag;
        var result = new StringBuilder();
        var offset = 0;
        foreach (Match attribute in HtmlAttributes().Matches(tag))
        {
            result.Append(tag, offset, attribute.Index - offset);
            var quoted = attribute.Groups["quote"].Value;
            var raw = attribute.Groups["value"].Value;
            var replaced = await ReplaceAsync(raw, pattern, context).ConfigureAwait(false);
            if (replaced != raw)
            {
                replaced = Html.Escape(WebUtility.HtmlDecode(replaced));
                var name = attribute.Groups["front"].Value.Trim().TrimEnd('=').TrimEnd();
                var tagName = TagName().Match(tag).Value.TrimStart('<', '/');
                var cleaner = context.Sanitizer();
                using var checkedTag = new HtmlParser().ParseDocument(cleaner.SanitizeBlock("<" + tagName + " " + name + "=\"" + replaced + "\"></" + tagName + ">"));
                var cleaned = checkedTag.QuerySelector(tagName)?.GetAttribute(name);
                replaced = cleaned is not null ? Html.Escape(cleaned) : raw;
                if (quoted.Length == 0)
                {
                    quoted = "\"";
                }
            }
            result.Append(attribute.Groups["front"].Value).Append(quoted).Append(replaced).Append(quoted);
            offset = attribute.Index + attribute.Length;
        }
        return result.Append(tag, offset, tag.Length - offset).ToString();
    }

    /// <summary>剥离包裹独立或跨段落简码的空无属性 <c>&lt;p&gt;</c> 及边缘布局 <c>&lt;br&gt;</c>，保留转义与行内文本段落。</summary>
    internal static string Unautop(string html, IShortcodeRegistry registry)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains('[', StringComparison.Ordinal) || registry.All.Count == 0)
            return html;

        var registered = new HashSet<string>(registry.All.Select(static definition => definition.Tag), StringComparer.Ordinal);
        var plainParagraphs = new List<PlainParagraph>();
        var pStack = new Stack<(int OpenStart, int OpenEnd, int PlainIndex)>();
        var tokens = new List<ShortcodeToken>();
        var closeIndicesByTag = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var exemptTag = (string?)null;
        var exemptDepth = 0;

        for (var i = 0; i < html.Length;)
        {
            var ch = html[i];
            if (ch == '<')
            {
                if (html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
                {
                    var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    i = end >= 0 ? end + 3 : html.Length;
                    continue;
                }

                if (html.AsSpan(i).StartsWith("<![CDATA[", StringComparison.Ordinal))
                {
                    var end = html.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                    i = end >= 0 ? end + 3 : html.Length;
                    continue;
                }

                if (TryScanHtmlTag(html, i, out var tagEnd, out var isClose, out var isSelfClosing, out var hasAttrs, out var tagName))
                {
                    if (exemptTag is not null)
                    {
                        if (string.Equals(tagName, exemptTag, StringComparison.OrdinalIgnoreCase))
                        {
                            if (isClose)
                            {
                                exemptDepth--;
                                if (exemptDepth <= 0)
                                    exemptTag = null;
                            }
                            else if (!isSelfClosing)
                            {
                                exemptDepth++;
                            }
                        }
                        i = tagEnd;
                        continue;
                    }

                    if (!isClose && !isSelfClosing && ExemptUnautopTags.Contains(tagName))
                    {
                        exemptTag = tagName;
                        exemptDepth = 1;
                        i = tagEnd;
                        continue;
                    }

                    if (string.Equals(tagName, "p", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!isClose && !isSelfClosing)
                        {
                            if (!hasAttrs)
                            {
                                var plainIndex = plainParagraphs.Count;
                                plainParagraphs.Add(new PlainParagraph(i, tagEnd, -1, -1));
                                pStack.Push((i, tagEnd, plainIndex));
                            }
                            else
                            {
                                pStack.Push((i, tagEnd, -1));
                            }
                        }
                        else if (isClose && pStack.Count > 0)
                        {
                            var top = pStack.Pop();
                            if (top.PlainIndex >= 0)
                            {
                                var item = plainParagraphs[top.PlainIndex];
                                plainParagraphs[top.PlainIndex] = item with { CloseStart = i, CloseEnd = tagEnd };
                            }
                        }
                    }

                    i = tagEnd;
                    continue;
                }

                i++;
                continue;
            }

            if (exemptTag is null && ch == '[')
            {
                if (i + 1 < html.Length && html[i + 1] == '[')
                {
                    if (TryScanEscapedShortcode(html, i, registered, out var escapedEnd))
                    {
                        i = escapedEnd;
                        continue;
                    }

                    i += 2;
                    continue;
                }

                var currentPlain = pStack.Count > 0 ? pStack.Peek().PlainIndex : -1;
                if (i + 1 < html.Length && html[i + 1] == '/')
                {
                    if (TryScanCloseShortcode(html, i, registered, out var tag, out var closeEnd))
                    {
                        var tokenIdx = tokens.Count;
                        tokens.Add(new ShortcodeToken(tag, i, closeEnd, IsClose: true, SelfClosing: false, currentPlain));
                        if (!closeIndicesByTag.TryGetValue(tag, out var list))
                        {
                            list = [];
                            closeIndicesByTag[tag] = list;
                        }
                        list.Add(tokenIdx);
                        i = closeEnd;
                        continue;
                    }
                }
                else if (TryScanOpenShortcode(html, i, registered, out var tag, out var openEnd, out var selfClosing))
                {
                    tokens.Add(new ShortcodeToken(tag, i, openEnd, IsClose: false, selfClosing, currentPlain));
                    i = openEnd;
                    continue;
                }
            }

            i++;
        }

        if (tokens.Count == 0 || plainParagraphs.Count == 0)
            return html;

        var edits = new List<TextEdit>();
        var closeCursor = new Dictionary<string, int>(StringComparer.Ordinal);

        void PlanRange(int startIdx, int endIdx)
        {
            for (var idx = startIdx; idx < endIdx; idx++)
            {
                var token = tokens[idx];
                if (token.IsClose)
                    continue;

                var closeTokenIdx = -1;
                if (!token.SelfClosing && closeIndicesByTag.TryGetValue(token.Tag, out var candidates))
                {
                    var cursor = closeCursor.GetValueOrDefault(token.Tag);
                    while (cursor < candidates.Count && candidates[cursor] <= idx)
                        cursor++;
                    if (cursor < candidates.Count && candidates[cursor] < endIdx)
                    {
                        closeTokenIdx = candidates[cursor];
                        closeCursor[token.Tag] = cursor + 1;
                    }
                    else
                    {
                        closeCursor[token.Tag] = cursor;
                    }
                }

                if (closeTokenIdx < 0)
                {
                    PlanSingle(html, token, plainParagraphs, edits);
                    continue;
                }

                var closeToken = tokens[closeTokenIdx];
                PlanPair(html, token, closeToken, plainParagraphs, edits);
                if (closeTokenIdx > idx + 1)
                    PlanRange(idx + 1, closeTokenIdx);
                idx = closeTokenIdx;
            }
        }

        PlanRange(0, tokens.Count);
        if (edits.Count == 0)
            return html;

        edits.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var sb = new StringBuilder(html.Length);
        var pos = 0;
        foreach (var edit in edits)
        {
            if (edit.Start < pos)
                continue;
            sb.Append(html, pos, edit.Start - pos);
            sb.Append(edit.Replacement);
            pos = edit.End;
        }
        sb.Append(html, pos, html.Length - pos);
        return sb.ToString();
    }

    private static void PlanSingle(string html, ShortcodeToken token, List<PlainParagraph> plainParagraphs, List<TextEdit> edits)
    {
        if (token.PlainIndex < 0)
            return;
        var p = plainParagraphs[token.PlainIndex];
        if (p.CloseStart < 0 || !IsOnlyWhitespace(html, p.OpenEnd, token.Start))
            return;

        if (IsOnlyWhitespace(html, token.End, p.CloseStart))
        {
            edits.Add(new TextEdit(p.OpenStart, p.CloseEnd, html.Substring(token.Start, token.End - token.Start)));
            return;
        }

        if (TryConsumeLeadingBr(html, token.End, p.CloseStart, out var afterBr) && !IsOnlyWhitespace(html, afterBr, p.CloseStart))
            edits.Add(new TextEdit(p.OpenStart, afterBr, string.Concat(html.AsSpan(token.Start, token.End - token.Start), "\n<p>")));
    }

    private static void PlanPair(string html, ShortcodeToken open, ShortcodeToken close, List<PlainParagraph> plainParagraphs, List<TextEdit> edits)
    {
        if (open.PlainIndex >= 0 && open.PlainIndex == close.PlainIndex)
        {
            var p = plainParagraphs[open.PlainIndex];
            if (p.CloseStart >= 0 && IsOnlyWhitespace(html, p.OpenEnd, open.Start) && IsOnlyWhitespace(html, close.End, p.CloseStart))
            {
                edits.Add(new TextEdit(p.OpenStart, open.Start, ""));
                edits.Add(new TextEdit(close.End, p.CloseEnd, ""));
            }
            return;
        }

        if (open.PlainIndex >= 0)
        {
            var op = plainParagraphs[open.PlainIndex];
            if (op.CloseStart >= 0 && IsOnlyWhitespace(html, op.OpenEnd, open.Start))
            {
                if (IsOnlyWhitespace(html, open.End, op.CloseStart))
                {
                    edits.Add(new TextEdit(op.OpenStart, op.CloseEnd, html.Substring(open.Start, open.End - open.Start)));
                }
                else
                {
                    var restStart = TryConsumeLeadingBr(html, open.End, op.CloseStart, out var afterBr) ? afterBr : open.End;
                    if (!IsOnlyWhitespace(html, restStart, op.CloseStart))
                        edits.Add(new TextEdit(op.OpenStart, restStart, string.Concat(html.AsSpan(open.Start, open.End - open.Start), "\n<p>")));
                }
            }
        }

        if (close.PlainIndex >= 0)
        {
            var cp = plainParagraphs[close.PlainIndex];
            if (cp.CloseStart >= 0 && IsOnlyWhitespace(html, close.End, cp.CloseStart))
            {
                if (IsOnlyWhitespace(html, cp.OpenEnd, close.Start))
                {
                    edits.Add(new TextEdit(cp.OpenStart, cp.CloseEnd, html.Substring(close.Start, close.End - close.Start)));
                }
                else
                {
                    var restEnd = TryConsumeTrailingBr(html, cp.OpenEnd, close.Start, out var beforeBr) ? beforeBr : close.Start;
                    if (!IsOnlyWhitespace(html, cp.OpenEnd, restEnd))
                        edits.Add(new TextEdit(restEnd, cp.CloseEnd, string.Concat("</p>\n", html.AsSpan(close.Start, close.End - close.Start))));
                }
            }
        }
    }

    private static bool TryScanHtmlTag(string html, int start, out int end, out bool isClose, out bool isSelfClosing, out bool hasAttrs, out string tagName)
    {
        end = start;
        isClose = false;
        isSelfClosing = false;
        hasAttrs = false;
        tagName = "";
        var i = start + 1;
        if (i >= html.Length)
            return false;
        if (html[i] == '/')
        {
            isClose = true;
            i++;
        }
        if (i >= html.Length || !char.IsAsciiLetter(html[i]))
            return false;
        var nameStart = i;
        while (i < html.Length && (char.IsAsciiLetterOrDigit(html[i]) || html[i] == '-'))
            i++;
        tagName = html.Substring(nameStart, i - nameStart);
        if (i < html.Length && html[i] is not ('>' or '/' or ' ' or '\t' or '\r' or '\n' or '\f'))
            return false;

        char quote = '\0';
        var lastNonSpace = '\0';
        while (i < html.Length)
        {
            var c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                i++;
                continue;
            }
            if (c is '"' or '\'')
            {
                hasAttrs = true;
                quote = c;
                lastNonSpace = c;
                i++;
                continue;
            }
            if (c == '>')
            {
                isSelfClosing = lastNonSpace == '/';
                end = i + 1;
                return true;
            }
            if (!char.IsWhiteSpace(c))
            {
                if (c != '/')
                    hasAttrs = true;
                lastNonSpace = c;
            }
            i++;
        }
        return false;
    }

    private static bool TryScanEscapedShortcode(string html, int start, HashSet<string> registered, out int end)
    {
        end = start;
        if (start + 2 >= html.Length || html[start] != '[' || html[start + 1] != '[')
            return false;
        var isClose = html[start + 2] == '/';
        if (isClose)
        {
            if (TryScanCloseShortcode(html, start + 1, registered, out _, out var closeEnd))
            {
                end = closeEnd < html.Length && html[closeEnd] == ']' ? closeEnd + 1 : closeEnd;
                return true;
            }
            return false;
        }
        if (TryScanOpenShortcode(html, start + 1, registered, out var tag, out var openEnd, out var selfClosing))
        {
            if (!selfClosing && openEnd < html.Length && html[openEnd] != ']')
            {
                var closeMarker = "[/" + tag + "]";
                var closeIdx = html.IndexOf(closeMarker, openEnd, StringComparison.Ordinal);
                if (closeIdx >= 0)
                {
                    var afterClose = closeIdx + closeMarker.Length;
                    if (afterClose < html.Length && html[afterClose] == ']')
                    {
                        end = afterClose + 1;
                        return true;
                    }
                }
            }
            end = openEnd < html.Length && html[openEnd] == ']' ? openEnd + 1 : openEnd;
            return true;
        }
        return false;
    }

    private static bool TryScanCloseShortcode(string html, int start, HashSet<string> registered, out string tag, out int end)
    {
        tag = "";
        end = start;
        var i = start + 2;
        var nameStart = i;
        while (i < html.Length && html[i] != ']' && !IsShortcodeBoundaryBreak(html[i]))
            i++;
        if (i == nameStart || i >= html.Length || html[i] != ']')
            return false;
        var candidate = html.Substring(nameStart, i - nameStart);
        if (!registered.Contains(candidate))
            return false;
        tag = candidate;
        end = i + 1;
        return true;
    }

    private static bool TryScanOpenShortcode(string html, int start, HashSet<string> registered, out string tag, out int end, out bool selfClosing)
    {
        tag = "";
        end = start;
        selfClosing = false;
        var i = start + 1;
        var nameStart = i;
        while (i < html.Length && !IsShortcodeStop(html[i]))
            i++;
        if (i == nameStart || i >= html.Length)
            return false;
        var candidate = html.Substring(nameStart, i - nameStart);
        if (!registered.Contains(candidate))
            return false;
        if (IsWordOrDash(html[i]))
            return false;
        while (i < html.Length)
        {
            if (html[i] == ']')
            {
                tag = candidate;
                selfClosing = i > nameStart && html[i - 1] == '/';
                end = i + 1;
                return true;
            }
            if (html[i] == '<' && i + 1 < html.Length && (html[i + 1] == '/' || char.IsAsciiLetter(html[i + 1])))
                break;
            i++;
        }
        return false;
    }

    private static bool IsWordOrDash(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-';

    private static bool IsShortcodeBoundaryBreak(char c) => char.IsWhiteSpace(c) || c is '/' or '[' or '<';

    private static bool IsShortcodeStop(char c) => char.IsWhiteSpace(c) || c is ']' or '/' or '[' or '<';

    private static bool IsOnlyWhitespace(string s, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (!char.IsWhiteSpace(s[i]))
                return false;
        }
        return true;
    }

    private static bool TryConsumeLeadingBr(string s, int from, int limit, out int afterBr)
    {
        afterBr = from;
        var i = from;
        while (i < limit && s[i] is ' ' or '\t')
            i++;
        if (i >= limit || s[i] != '<')
            return false;
        if (!TryScanHtmlTag(s, i, out var tagEnd, out var isClose, out _, out _, out var tagName) ||
            tagEnd > limit || isClose || !string.Equals(tagName, "br", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        i = tagEnd;
        while (i < limit && s[i] is ' ' or '\t')
            i++;
        if (i < limit && s[i] == '\r')
            i++;
        if (i < limit && s[i] == '\n')
            i++;
        afterBr = i;
        return true;
    }

    private static bool TryConsumeTrailingBr(string s, int startLimit, int to, out int beforeBr)
    {
        beforeBr = to;
        var i = to;
        while (i > startLimit && s[i - 1] is ' ' or '\t')
            i--;
        if (i > startLimit && s[i - 1] == '\n')
            i--;
        if (i > startLimit && s[i - 1] == '\r')
            i--;
        while (i > startLimit && s[i - 1] is ' ' or '\t')
            i--;
        if (i <= startLimit || s[i - 1] != '>')
            return false;
        var lt = s.LastIndexOf('<', i - 1);
        if (lt < startLimit)
            return false;
        if (!TryScanHtmlTag(s, lt, out var tagEnd, out var isClose, out _, out _, out var tagName) ||
            tagEnd != i || isClose || !string.Equals(tagName, "br", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        i = lt;
        while (i > startLimit && s[i - 1] is ' ' or '\t')
            i--;
        beforeBr = i;
        return true;
    }

    private readonly record struct PlainParagraph(int OpenStart, int OpenEnd, int CloseStart, int CloseEnd);
    private readonly record struct ShortcodeToken(string Tag, int Start, int End, bool IsClose, bool SelfClosing, int PlainIndex);
    private readonly record struct TextEdit(int Start, int End, string Replacement);

    internal static (IReadOnlyDictionary<string, string> Attributes, IReadOnlyList<string> Arguments) ParseAttributes(string text)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var arguments = new List<string>();
        foreach (Match match in ArgumentsPattern().Matches(text.Replace('\u00a0', ' ').Replace('\u200b', ' ')))
        {
            var key = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[5].Value;
            var value = ValueGroups.Select(index => match.Groups[index]).First(static group => group.Success).Value;
            value = Unslash(value);
            if (value.Contains('<', StringComparison.Ordinal) && !ClosedTags().IsMatch(value))
                value = "";
            if (key.Length > 0)
                attributes[key.ToLowerInvariant()] = value;
            else if (value.Length > 0 || match.Groups[9].Success)
                arguments.Add(value);
        }
        return (attributes, arguments);
    }

    private static string Unslash(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        using var result = new MemoryStream(bytes.Length);
        for (var index = 0; index < bytes.Length; index++)
        {
            var current = bytes[index];
            if (current != '\\' || index + 1 == bytes.Length)
            { result.WriteByte(current); continue; }
            current = bytes[++index];
            if (current == 'x' && index + 1 < bytes.Length && char.IsAsciiHexDigit((char)bytes[index + 1]))
            {
                var count = index + 2 < bytes.Length && char.IsAsciiHexDigit((char)bytes[index + 2]) ? 2 : 1;
                result.WriteByte(byte.Parse(Encoding.ASCII.GetString(bytes, index + 1, count), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                index += count;
            }
            else if (current is >= (byte)'0' and <= (byte)'7')
            {
                var octal = current - '0';
                for (var digit = 1; digit < 3 && index + 1 < bytes.Length && bytes[index + 1] is >= (byte)'0' and <= (byte)'7'; digit++)
                    octal = octal * 8 + bytes[++index] - '0';
                result.WriteByte((byte)(octal & 255));
            }
            else
            {
                result.WriteByte(current switch { (byte)'n' => 10, (byte)'r' => 13, (byte)'t' => 9, (byte)'v' => 11, (byte)'f' => 12, (byte)'a' => 7, (byte)'b' => 8, _ => current });
            }
        }
        return Encoding.UTF8.GetString(result.GetBuffer(), 0, (int)result.Length);
    }

    [GeneratedRegex("(?<front>\\s+[A-Za-z_:][A-Za-z0-9_.:-]*\\s*=\\s*)(?:(?<quote>[\"'])(?<value>.*?)\\k<quote>|(?<value>[^\\s>]+))", RegexOptions.Singleline | RegexOptions.CultureInvariant, 250)]
    private static partial Regex HtmlAttributes();
    [GeneratedRegex("([\\w-]+)\\s*=\\s*\"([^\"]*)\"(?:\\s|$)|([\\w-]+)\\s*=\\s*'([^']*)'(?:\\s|$)|([\\w-]+)\\s*=\\s*([^\\s'\"]+)(?:\\s|$)|\"([^\"]*)\"(?:\\s|$)|'([^']*)'(?:\\s|$)|(\\S+)(?:\\s|$)", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ArgumentsPattern();
    [GeneratedRegex(@"\A[^<]*(?:<[^>]*>[^<]*)*\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ClosedTags();
    [GeneratedRegex(@"\A</?[A-Za-z][A-Za-z0-9-]*", RegexOptions.CultureInvariant, 250)]
    private static partial Regex TagName();
}
