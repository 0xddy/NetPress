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

    private static readonly ConcurrentDictionary<string, (Regex Pattern, Regex Unautop)> PatternCache = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<int> Depth = new();
    private static readonly int[] ValueGroups = [2, 4, 6, 7, 8, 9];
    private Regex? _pattern;
    private Regex? _unautop;

    /// <inheritdoc />
    public async ValueTask<Html> RenderAsync(string html, BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(context);
        if (!html.Contains('[', StringComparison.Ordinal) || registry.All.Count == 0 || Depth.Value >= 32)
            return new Html(html);
        context.CancellationToken.ThrowIfCancellationRequested();
        var key = string.Join('\0', registry.All.Select(static value => value.Tag));
        if (!PatternCache.TryGetValue(key, out var compiled))
        {
            var tags = string.Join('|', registry.All.Select(static value => Regex.Escape(value.Tag)));
            var pattern = new Regex(@"\[(\[?)(" + tags + @")(?![\w-])([^\]\/]*(?:\/(?!\])[^\]\/]*)*?)(?:(\/)\]|\](?:((?>[^\[]*)(?:\[(?!\/\2\])(?>[^\[]*))*)\[\/\2\])?)(\]?)", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
            var unautop = new Regex(@"<p>\s*(?:" + pattern + @")\s*</p>", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
            compiled = (pattern, unautop);
            if (PatternCache.Count >= 32)
            {
                PatternCache.Clear();
            }

            PatternCache[key] = compiled;
        }

        _pattern = compiled.Pattern;
        _unautop = compiled.Unautop;
        Depth.Value++;
        try
        {
            if (!_pattern!.IsMatch(html))
                return new Html(html);
            html = _unautop!.Replace(html, static match => match.Groups[1].Value == "[" ? match.Value : match.Value[3..^4].Trim());
            var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
            var prefix = "\u0001shortcode_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + "_";
            var tokenPattern = new Regex(Regex.Escape(prefix) + @"[0-9]+\u0002", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
            var protectedHtml = new StringBuilder();
            var offset = 0;
            foreach (Match tag in HtmlTags().Matches(html))
            {
                protectedHtml.Append(html, offset, tag.Index - offset);
                var token = prefix + tokens.Count.ToString(CultureInfo.InvariantCulture) + "\u0002";
                tokens[token] = tag.Value.StartsWith("<!--", StringComparison.Ordinal) || tag.Value.StartsWith("<![CDATA[", StringComparison.Ordinal)
                    ? tag.Value : await AttributesAsync(tag.Value, context).ConfigureAwait(false);
                protectedHtml.Append(token);
                offset = tag.Index + tag.Length;
            }
            protectedHtml.Append(html, offset, html.Length - offset);
            var result = await ReplaceAsync(protectedHtml.ToString(), context, Restore).ConfigureAwait(false);
            return new Html(Restore(result));

            string Restore(string value) => tokenPattern.Replace(value, match => tokens.GetValueOrDefault(match.Value, match.Value));
        }
        catch (RegexMatchTimeoutException)
        {
            return new Html(html);
        }
        finally { Depth.Value--; }
    }

    private async ValueTask<string> ReplaceAsync(string text, BlockRenderContext context, Func<string, string>? restore = null)
    {
        // 先完成匹配，超时不会在已执行一半处理器后再重演。
        var matches = _pattern!.Matches(text).Cast<Match>().ToArray();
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

    private async ValueTask<string> AttributesAsync(string tag, BlockRenderContext context)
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
            var replaced = await ReplaceAsync(raw, context).ConfigureAwait(false);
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

    [GeneratedRegex("<!--[\\s\\S]*?-->|<!\\[CDATA\\[[\\s\\S]*?\\]\\]>|</?[A-Za-z](?:[^>\"']|\"[^\"]*\"|'[^']*')*>", RegexOptions.CultureInvariant, 250)]
    private static partial Regex HtmlTags();
    [GeneratedRegex("(?<front>\\s+[A-Za-z_:][A-Za-z0-9_.:-]*\\s*=\\s*)(?:(?<quote>[\"'])(?<value>.*?)\\k<quote>|(?<value>[^\\s>]+))", RegexOptions.Singleline | RegexOptions.CultureInvariant, 250)]
    private static partial Regex HtmlAttributes();
    [GeneratedRegex("([\\w-]+)\\s*=\\s*\"([^\"]*)\"(?:\\s|$)|([\\w-]+)\\s*=\\s*'([^']*)'(?:\\s|$)|([\\w-]+)\\s*=\\s*([^\\s'\"]+)(?:\\s|$)|\"([^\"]*)\"(?:\\s|$)|'([^']*)'(?:\\s|$)|(\\S+)(?:\\s|$)", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ArgumentsPattern();
    [GeneratedRegex(@"\A[^<]*(?:<[^>]*>[^<]*)*\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ClosedTags();
    [GeneratedRegex(@"\A</?[A-Za-z][A-Za-z0-9-]*", RegexOptions.CultureInvariant, 250)]
    private static partial Regex TagName();
}
