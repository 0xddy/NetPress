using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Plugins.Redirection.Transfer;

public sealed partial class RedirectionTransfer
{
    private const string PathQuerySuffix = "(?:\\?.*)?$";
    private const string SplatSuffix = "([^?]*)" + PathQuerySuffix;

    private static TransferBundle ReadRedirects(string content, HashSet<string> sections, long groupId, Notices warnings)
    {
        RequireRedirects(sections, warnings);
        var rules = new List<RedirectRule>();
        foreach (var (number, text) in Lines(content))
        {
            if (text.Length == 0 || text.StartsWith('#'))
                continue;
            var parts = Tokens(text);
            var label = $"_redirects line {number}";
            if (parts is null || parts.Count is < 2 or > 3 || !int.TryParse(parts.Count == 3 ? parts[2].TrimEnd('!') : "301", CultureInfo.InvariantCulture, out var code) || !IsPortableCode(code))
            {
                warnings.Add($"{label}: skipped because only a source, target, and redirect status are supported.");
                continue;
            }
            var source = parts[0];
            var target = parts[1];
            var wildcard = source.EndsWith('*');
            if (!source.StartsWith('/') || source.Contains('?') || source.Contains('#') || source.Count(static ch => ch == '*') > (wildcard ? 1 : 0)
                || HasPlaceholder(source) || HasPlaceholder(target.Replace(":splat", "", StringComparison.Ordinal))
                || target.Contains(":splat", StringComparison.Ordinal) && !wildcard || source.Contains(":splat", StringComparison.Ordinal) || target.Contains('*') || !ValidSplatTokens(target))
            {
                warnings.Add($"{label}: skipped because only literal paths and a single trailing wildcard with :splat are supported.");
                continue;
            }
            var rule = new RedirectRule
            {
                Url = wildcard ? "^" + Regex.Escape(source[..^1]) + SplatSuffix : source,
                Target = wildcard ? target.Replace(":splat", "$1", StringComparison.Ordinal) : target,
                Regex = wildcard,
                Code = code,
                GroupId = groupId,
                Position = rules.Count,
                IgnoreCase = false,
                IgnoreSlash = false,
                Query = "pass",
            };
            if (ValidateRule(rule, label, warnings))
            {
                EnsureCount(rules.Count + 1L);
                rules.Add(rule);
            }
        }
        return new TransferBundle { Redirects = rules };
    }

    private static TransferBundle ReadApache(string content, HashSet<string> sections, long groupId, Notices warnings)
    {
        RequireRedirects(sections, warnings);
        var rules = new List<RedirectRule>();
        var conditions = new List<List<string>>();
        var scope = new Stack<bool>();
        var engine = true;
        var baseSupported = true;
        var invalidCondition = false;
        foreach (var (number, text) in Lines(content))
        {
            if (text.Length == 0 || text.StartsWith('#'))
                continue;
            var label = $"Apache line {number}";
            if (text.StartsWith("</", StringComparison.Ordinal))
            {
                if (scope.Count > 0)
                    scope.Pop();
                conditions.Clear();
                invalidCondition = false;
                continue;
            }
            if (text.StartsWith('<'))
            {
                var allowed = text.Equals("<IfModule mod_rewrite.c>", StringComparison.OrdinalIgnoreCase) || text.Equals("<IfModule mod_alias.c>", StringComparison.OrdinalIgnoreCase);
                scope.Push(allowed);
                if (!allowed)
                    warnings.Add($"{label}: rules in this configuration section will be skipped.");
                conditions.Clear();
                continue;
            }
            var parts = Tokens(text);
            if (parts is null || parts.Count == 0)
            {
                warnings.Add($"{label}: skipped because the directive cannot be read.");
                invalidCondition = true;
                continue;
            }
            var directive = parts[0].ToLowerInvariant();
            if (directive == "rewriteengine")
            {
                engine = parts.Count == 2 && parts[1].Equals("on", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (directive == "rewritebase")
            {
                baseSupported = parts.Count == 2 && parts[1] == "/";
                if (!baseSupported)
                    warnings.Add($"{label}: a non-root RewriteBase cannot be imported; following rewrite rules will be skipped.");
                continue;
            }
            if (directive == "rewritecond")
            {
                if (conditions.Count == 32)
                    invalidCondition = true;
                else
                    conditions.Add(parts);
                continue;
            }
            if (directive is not ("rewriterule" or "redirect" or "redirectmatch"))
            {
                warnings.Add($"{label}: the directive is not supported.");
                if (conditions.Count > 0)
                    invalidCondition = true;
                continue;
            }
            RedirectRule? rule = null;
            if (scope.Contains(false) || invalidCondition || directive == "rewriterule" && (!engine || !baseSupported))
                warnings.Add($"{label}: skipped because its configuration context or conditions cannot be represented.");
            else if (directive == "rewriterule")
                rule = ReadRewriteRule(parts, conditions, label, warnings);
            else if (conditions.Count > 0)
                warnings.Add($"{label}: skipped because RewriteCond does not apply to Redirect directives.");
            else
                rule = ReadAliasRule(parts, label, warnings);
            conditions.Clear();
            invalidCondition = false;
            if (rule is not null && ValidateRule(rule, label, warnings))
            {
                EnsureCount(rules.Count + 1L);
                rule.GroupId = groupId;
                rule.Position = rules.Count;
                rules.Add(rule);
            }
        }
        if (conditions.Count > 0)
            warnings.Add("Trailing Apache conditions were ignored because they have no RewriteRule.");
        return new TransferBundle { Redirects = rules };
    }

    private static RedirectRule? ReadRewriteRule(List<string> parts, List<List<string>> conditions, string label, Notices warnings)
    {
        if (parts.Count is < 3 or > 4)
            return SkipRule(label, "the RewriteRule syntax is not supported", warnings);
        var flags = ParseFlags(parts.Count == 4 ? parts[3] : "");
        if (flags is null || flags.Any(static flag => flag is not ("L" or "END" or "NC" or "QSA" or "QSD" or "NE" or "F" or "G" or "R") && !flag.StartsWith("R=", StringComparison.Ordinal)))
            return SkipRule(label, "a rewrite flag is not supported", warnings);
        if (parts[2].Contains("%{", StringComparison.Ordinal) || HasConditionReference(parts[2]))
            return SkipRule(label, "the target contains server variables or condition backreferences", warnings);
        if (flags.Contains("QSA") && parts[2].Contains('?'))
            return SkipRule(label, "appending duplicate query parameters has different semantics from NetPress query passing", warnings);
        var redirectFlag = flags.FirstOrDefault(static flag => flag == "R" || flag.StartsWith("R=", StringComparison.Ordinal));
        var code = flags.Contains("F") ? 403 : flags.Contains("G") ? 410 : redirectFlag == "R" ? 302
            : redirectFlag is not null && int.TryParse(redirectFlag.AsSpan(2), CultureInfo.InvariantCulture, out var parsedCode) ? parsedCode : 0;
        if (redirectFlag is not null && code == 0)
            return SkipRule(label, "the redirect status is invalid", warnings);
        var action = code >= 400 ? "error" : code > 0 ? "url" : parts[2] == "-" ? "nothing" : "pass";
        if (action == "nothing")
            return SkipRule(label, "a no-substitution rewrite cannot be represented as a plugin stop action", warnings);
        if (!flags.Contains("L") && !flags.Contains("END") && !flags.Contains("F") && !flags.Contains("G"))
            return SkipRule(label, "a non-terminal rewrite cannot be represented", warnings);
        var pattern = parts[1];
        var source = RewriteSource(pattern, out var regex, out var ignoreSlash);
        if (source is null)
            return SkipRule(label, "the path expression cannot be isolated from the query string", warnings);
        var rule = new RedirectRule
        {
            Url = source,
            Regex = regex,
            IgnoreSlash = ignoreSlash,
            IgnoreCase = flags.Contains("NC"),
            Target = action == "error" ? "" : parts[2],
            Action = action,
            Code = code,
            Query = flags.Contains("QSD") || !flags.Contains("QSA") && parts[2].Contains('?') ? "ignore" : "pass",
        };
        var nonQuery = false;
        foreach (var condition in conditions)
        {
            if (condition.Count is < 3 or > 4)
                return SkipRule(label, "a RewriteCond cannot be read", warnings);
            var conditionFlags = ParseFlags(condition.Count == 4 ? condition[3] : "");
            if (conditionFlags is null || conditionFlags.Any(static flag => flag != "NC"))
                return SkipRule(label, "the condition requires unsupported flags or OR logic", warnings);
            var value = condition[2];
            var negative = value.StartsWith('!');
            if (negative)
                value = value[1..];
            if (condition[1].Equals("%{QUERY_STRING}", StringComparison.OrdinalIgnoreCase))
            {
                if (negative || rule.Query is "exact" or "exactorder" || !TryLiteralPattern(value, out var query) || query.Length > 0)
                    return SkipRule(label, "the query condition cannot be represented without changing its semantics", warnings);
                if (rule.Regex && rule.Url.EndsWith(PathQuerySuffix, StringComparison.Ordinal))
                    rule.Url = rule.Url[..^PathQuerySuffix.Length] + "$";
                rule.Query = "exact";
                continue;
            }
            if (nonQuery)
                return SkipRule(label, "multiple request conditions cannot be combined in a single plugin condition", warnings);
            nonQuery = true;
            rule.Match = condition[1].ToUpperInvariant() switch
            {
                "%{HTTP_REFERER}" => "referrer",
                "%{HTTP_USER_AGENT}" => "agent",
                "%{HTTP_HOST}" => "server",
                _ => "",
            };
            if (rule.Match.Length == 0)
                return SkipRule(label, "the request condition is not supported", warnings);
            if (rule.Match == "server")
            {
                if (!TryLiteralPattern(value, out var host) || host.Length == 0)
                    return SkipRule(label, "only an exact host condition is supported", warnings);
                rule.Condition.Value = "http://" + host;
            }
            else
            {
                rule.Condition.Regex = true;
                rule.Condition.Value = value.StartsWith("(?i)", StringComparison.Ordinal) || value.StartsWith("(?-i)", StringComparison.Ordinal)
                    ? value : (conditionFlags.Contains("NC") ? "(?i)" : "(?-i)") + value;
            }
            if (negative)
            {
                if (rule.Action == "error")
                    return SkipRule(label, "a negative condition on a targetless action is not supported", warnings);
                rule.UnmatchedTarget = rule.Target;
                rule.Target = "";
            }
        }
        return rule;
    }

    private static RedirectRule? ReadAliasRule(List<string> parts, string label, Notices warnings)
    {
        var index = 1;
        var code = 302;
        if (parts.Count > 1)
        {
            var specified = parts[1].ToLowerInvariant() switch { "permanent" => 301, "temp" => 302, "seeother" => 303, "gone" => 410, _ => int.TryParse(parts[1], CultureInfo.InvariantCulture, out var number) ? number : 0 };
            if (specified > 0)
            {
                code = specified;
                index++;
            }
        }
        var error = code >= 400;
        if (parts.Count != index + (error ? 1 : 2))
            return SkipRule(label, "the Redirect syntax is not supported", warnings);
        var source = parts[index];
        var target = error ? "" : parts[index + 1];
        var match = parts[0].Equals("redirectmatch", StringComparison.OrdinalIgnoreCase);
        if (!match)
        {
            if (!source.StartsWith('/') || target.Contains('?') || target.Contains('#') || target.Contains('$'))
                return SkipRule(label, "this prefix redirect target cannot preserve the unmatched path suffix", warnings);
            source = "^" + Regex.Escape(source) + SplatSuffix;
            if (!error)
                target += "$1";
        }
        else
        {
            var normalized = NormalizePathRegex(source);
            if (normalized is null)
                return SkipRule(label, "the path expression cannot be isolated from the query string", warnings);
            source = normalized;
        }
        return new RedirectRule { Url = source, Target = target, Regex = true, IgnoreCase = false, IgnoreSlash = false, Query = "pass", Action = error ? "error" : "url", Code = code };
    }

    private static string WriteServer(TransferBundle bundle, HashSet<string> sections, string format, DateTimeOffset now, Notices warnings)
    {
        RequireRedirects(sections, warnings);
        var output = new StringBuilder("# Created by NetPress Redirection\n# ").Append(now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)).Append('\n');
        if (format == "apache")
            output.Append("RewriteEngine On\n");
        var index = 0;
        var exported = 0;
        var disabledGroups = bundle.Groups.Where(static group => !group.Enabled).Select(static group => group.Id).ToHashSet();
        foreach (var rule in bundle.Redirects)
        {
            if (!rule.Enabled || disabledGroups.Contains(rule.GroupId))
            {
                warnings.Add($"Redirect {rule.Id}: disabled rules or groups are omitted from server configuration.");
                continue;
            }
            if (!ValidateRule(rule, $"Redirect {rule.Id}", warnings))
                continue;
            var lines = format switch
            {
                "redirects" => WriteRedirectsRule(rule),
                "apache" => WriteApacheRule(rule),
                _ => WriteNginxRule(rule, index++),
            };
            if (lines is null)
            {
                warnings.Add($"Redirect {rule.Id}: skipped because {format} cannot faithfully represent its action, condition, query, flags, or pattern; use JSON.");
            }
            else
            {
                output.Append(lines);
                exported++;
            }
            if (output.Length > MaxBytes)
                throw Invalid("content", "The file must not exceed 32 MB.");
        }
        output.Append("# Exported redirects: ").Append(Number(exported)).Append('\n');
        if (bundle.Redirects.Any(static rule => rule.ExcludeLogs))
            warnings.Add("Per-rule logging preferences are not represented in server configuration exports.");
        return output.ToString();
    }

    private static string? WriteRedirectsRule(RedirectRule rule)
    {
        if (rule.Match != "url" || rule.Action != "url" || !IsPortableCode(rule.Code) || rule.IgnoreCase || rule.IgnoreSlash || rule.Query != "pass" || rule.UnmatchedTarget.Length > 0)
            return null;
        var source = rule.Url;
        var target = rule.Target;
        if (rule.Regex)
        {
            if (!source.StartsWith('^') || !source.EndsWith(SplatSuffix, StringComparison.Ordinal) || !TryLiteralPattern(source[..^SplatSuffix.Length] + "$", out var prefix))
                return null;
            source = prefix + "*";
            var buffer = new StringBuilder();
            for (var i = 0; i < target.Length; i++)
            {
                if (target[i] != '$')
                {
                    buffer.Append(target[i]);
                    continue;
                }
                if (target.AsSpan(i).StartsWith("${1}", StringComparison.Ordinal))
                    i += 3;
                else if (i + 1 < target.Length && target[i + 1] == '1' && (i + 2 == target.Length || !char.IsAsciiDigit(target[i + 2])))
                    i++;
                else
                    return null;
                if (i + 1 < target.Length && (char.IsAsciiLetterOrDigit(target[i + 1]) || target[i + 1] == '_'))
                    return null;
                buffer.Append(":splat");
            }
            target = buffer.ToString();
        }
        else if (source.Contains('*') || target.Contains(":splat", StringComparison.Ordinal))
        {
            return null;
        }
        if (!source.StartsWith('/') || source.Contains('?') || source.Contains('#') || target.Length == 0 || HasPlaceholder(source)
            || HasPlaceholder(target.Replace(":splat", "", StringComparison.Ordinal)) || source.Any(char.IsWhiteSpace) || target.Any(char.IsWhiteSpace) || target.Contains('*'))
        {
            return null;
        }
        return $"{source} {target} {rule.Code}\n";
    }

    private static string? WriteApacheRule(RedirectRule rule)
    {
        if (!CanWriteServerRule(rule) || rule.Query == "pass" && (rule.Target.Contains('?') || rule.UnmatchedTarget.Contains('?')))
            return null;
        var source = ServerPattern(rule, true);
        if (source is null)
            return null;
        var output = new StringBuilder();
        foreach (var (target, negative) in Branches(rule))
        {
            if (RequiresEmptyQuery(rule))
                output.Append("RewriteCond %{QUERY_STRING} ^$\n");
            if (rule.Match != "url")
            {
                var variable = rule.Match switch { "referrer" => "HTTP_REFERER", "agent" => "HTTP_USER_AGENT", _ => "HTTP_HOST" };
                var condition = ConditionPattern(rule);
                if (condition is null)
                    return null;
                output.Append("RewriteCond %{").Append(variable).Append("} ").Append(ConfigQuote((negative ? "!" : "") + condition)).Append('\n');
            }
            var flags = new List<string>();
            if (rule.Action == "url")
                flags.Add("R=" + Number(rule.Code));
            else if (rule.Action == "error")
                flags.Add("R=" + Number(rule.Code));
            flags.Add("L");
            if (rule.IgnoreCase)
                flags.Add("NC");
            if (rule.Query != "pass")
                flags.Add("QSD");
            flags.Add("NE");
            output.Append("RewriteRule ").Append(ConfigQuote(source)).Append(' ').Append(ConfigQuote(rule.Action == "error" ? "-" : target)).Append(" [").AppendJoin(',', flags).Append("]\n");
        }
        return output.ToString();
    }

    private static string? WriteNginxRule(RedirectRule rule, int index)
    {
        if (!CanWriteServerRule(rule) || rule.Query == "pass" && (rule.Target.Contains('?') || rule.UnmatchedTarget.Contains('?')))
            return null;
        var source = ServerPattern(rule, false);
        if (source is null)
            return null;
        var output = new StringBuilder();
        var branch = 0;
        foreach (var (target, negative) in Branches(rule))
        {
            var marker = $"$netpress_redirection_{index}_{branch++}";
            var destination = marker + "_target";
            output.Append("set ").Append(marker).Append(" 0;\n");
            if (rule.Action != "error")
                output.Append("set ").Append(destination).Append(" \"\";\n");
            output.Append("if ($uri ").Append(rule.IgnoreCase ? "~* " : "~ ").Append(ConfigQuote(source)).Append(") {\n    set ").Append(marker).Append(" 1;\n");
            if (rule.Action != "error")
                output.Append("    set ").Append(destination).Append(' ').Append(ConfigQuote(target)).Append(";\n");
            output.Append("}\n");
            if (RequiresEmptyQuery(rule))
                output.Append("if ($args != \"\") { set ").Append(marker).Append(" 0; }\n");
            if (rule.Match != "url")
            {
                var variable = rule.Match switch { "referrer" => "$http_referer", "agent" => "$http_user_agent", _ => "$host" };
                var condition = ConditionPattern(rule);
                if (condition is null)
                    return null;
                output.Append("if (").Append(variable).Append(negative ? " ~ " : " !~ ").Append(ConfigQuote(condition)).Append(") { set ").Append(marker).Append(" 0; }\n");
            }
            output.Append("if (").Append(marker).Append(" = 1) { ");
            if (rule.Action == "pass")
                output.Append("rewrite ^ ").Append(destination).Append(rule.Query == "pass" ? " last;" : "? last;");
            else if (rule.Action == "error")
                output.Append("return ").Append(Number(rule.Code)).Append(';');
            else
                output.Append("return ").Append(Number(rule.Code)).Append(' ').Append(destination).Append(rule.Query == "pass" ? "$is_args$args;" : ";");
            output.Append(" }\n");
        }
        return output.ToString();
    }

    private static bool CanWriteServerRule(RedirectRule rule)
    {
        if (rule.Action is not ("url" or "error" or "pass") || rule.Match is not ("url" or "agent" or "referrer" or "server"))
            return false;
        if (!rule.Regex && (rule.Url.Contains('?') || rule.Url.Contains('#')) || rule.Action == "url" && rule.Code == 304)
            return false;
        if (!SafeConfigValue(rule.Url) || !SafeConfigValue(rule.Target) || !SafeConfigValue(rule.UnmatchedTarget) || !SafeConfigValue(rule.Condition.Value))
            return false;
        if (!PortableTarget(rule.Target) || !PortableTarget(rule.UnmatchedTarget))
            return false;
        if (rule.Action == "pass" && (!rule.Target.StartsWith('/') && rule.Target.Length > 0 || !rule.UnmatchedTarget.StartsWith('/') && rule.UnmatchedTarget.Length > 0))
            return false;
        return rule.Match != "url" || rule.UnmatchedTarget.Length == 0;
    }

    private static IEnumerable<(string Target, bool Negative)> Branches(RedirectRule rule)
    {
        if (rule.Action == "error" || rule.Target.Length > 0)
            yield return (rule.Target, false);
        if (rule.Match != "url" && rule.UnmatchedTarget.Length > 0 && rule.Action != "error")
            yield return (rule.UnmatchedTarget, true);
    }

    private static string? ConditionPattern(RedirectRule rule)
    {
        if (rule.Match == "server")
        {
            var host = Uri.TryCreate(rule.Condition.Value, UriKind.Absolute, out var uri) ? uri.Host : rule.Condition.Value;
            return host.Length == 0 ? null : "(?i)^" + Regex.Escape(host) + "$";
        }
        var value = rule.Condition.Value;
        var pattern = rule.Condition.Regex
            ? value.StartsWith("(?i)", StringComparison.Ordinal) || value.StartsWith("(?-i)", StringComparison.Ordinal) ? value : "(?i)" + value
            : "^" + Regex.Escape(value) + "$";
        return PortablePattern(pattern) ? pattern : null;
    }

    private static string? ServerPattern(RedirectRule rule, bool apache)
    {
        if (!rule.Regex)
        {
            var path = apache ? rule.Url.TrimStart('/') : rule.Url;
            if (rule.IgnoreSlash && path.EndsWith('/'))
                path = path.TrimEnd('/');
            return "^" + Regex.Escape(path) + (rule.IgnoreSlash ? "/?$" : "$");
        }
        if (!PortablePattern(rule.Url))
            return null;
        var pattern = rule.Url;
        if (pattern.EndsWith(PathQuerySuffix, StringComparison.Ordinal))
            pattern = pattern[..^PathQuerySuffix.Length] + "$";
        else if (!pattern.EndsWith('$') || NormalizePathRegex(pattern) != pattern[..^1] + PathQuerySuffix)
            return null;
        if (apache)
        {
            if (!pattern.StartsWith("^/", StringComparison.Ordinal))
                return null;
            pattern = "^" + pattern[2..];
        }
        return pattern;
    }

    private static bool RequiresEmptyQuery(RedirectRule rule) => rule.Regex ? !rule.Url.EndsWith(PathQuerySuffix, StringComparison.Ordinal) : rule.Query is "exact" or "exactorder";

    private static string? RewriteSource(string pattern, out bool regex, out bool ignoreSlash)
    {
        ignoreSlash = pattern.EndsWith("/?$", StringComparison.Ordinal);
        var literalPattern = ignoreSlash ? pattern[..^3] + "$" : pattern;
        if (TryLiteralPattern(literalPattern, out var literal))
        {
            regex = false;
            return "/" + literal.TrimStart('/');
        }
        ignoreSlash = false;
        regex = true;
        return NormalizePathRegex(pattern.StartsWith('^') && !pattern.StartsWith("^/", StringComparison.Ordinal) ? "^/" + pattern[1..] : pattern);
    }

    /// <summary>服务器正则只看到路径；将常见表达式转换为不会吞入查询串的等价子集，捕获编号保持不变。</summary>
    private static string? NormalizePathRegex(string pattern)
    {
        if (!pattern.StartsWith('^') || !PortablePattern(pattern))
            return null;
        var output = new StringBuilder();
        var depth = 0;
        var anchored = false;
        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (ch == '\\')
            {
                if (++i == pattern.Length || pattern[i] is '?' or 'x' or 'u' or 'c' or 'z' or 'Z' or 'A')
                    return null;
                output.Append(pattern[i] switch { 'D' => "[^\\d?]", 'S' => "[^\\s?]", 'W' => "[^\\w?]", _ => "\\" + pattern[i] });
            }
            else if (ch == '[')
            {
                var end = i + 1;
                for (; end < pattern.Length; end++)
                {
                    if (pattern[end] == '\\')
                        end++;
                    else if (pattern[end] == ']')
                        break;
                }
                if (end >= pattern.Length)
                    return null;
                var contents = pattern[(i + 1)..end];
                if (contents.StartsWith('^'))
                {
                    output.Append("[^").Append(contents.Contains('?') ? "" : "?").Append(contents.AsSpan(1)).Append(']');
                }
                else
                {
                    if (contents.Contains('?') || contents.Contains("\\x", StringComparison.Ordinal) || contents.Contains("\\u", StringComparison.Ordinal)
                        || contents.Contains("\\D", StringComparison.Ordinal) || contents.Contains("\\S", StringComparison.Ordinal) || contents.Contains("\\W", StringComparison.Ordinal))
                    {
                        return null;
                    }
                    for (var n = 1; n + 1 < contents.Length; n++)
                    {
                        if (contents[n] == '-' && !(char.IsAsciiLetter(contents[n - 1]) && char.IsAsciiLetter(contents[n + 1]) || char.IsAsciiDigit(contents[n - 1]) && char.IsAsciiDigit(contents[n + 1])))
                            return null;
                    }
                    output.Append('[').Append(contents).Append(']');
                }
                i = end;
            }
            else if (ch == '.')
            {
                output.Append("[^?]");
            }
            else if (ch == '$')
            {
                if (i != pattern.Length - 1)
                    return null;
                anchored = true;
            }
            else
            {
                if (ch == '(')
                {
                    depth++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '?' && !pattern.AsSpan(i).StartsWith("(?:", StringComparison.Ordinal)
                        && !pattern.AsSpan(i).StartsWith("(?i)", StringComparison.Ordinal) && !pattern.AsSpan(i).StartsWith("(?-i)", StringComparison.Ordinal))
                    {
                        return null;
                    }
                }
                else if (ch == ')')
                {
                    depth--;
                }
                else if (ch == '|' && depth == 0)
                {
                    return null;
                }
                output.Append(ch);
            }
        }
        if (!anchored)
            output.Append("[^?]*");
        return output.Append(PathQuerySuffix).ToString();
    }

    private static bool TryLiteralPattern(string pattern, out string literal)
    {
        literal = "";
        if (pattern.Length < 2 || pattern[0] != '^' || pattern[^1] != '$')
            return false;
        var buffer = new StringBuilder();
        for (var i = 1; i < pattern.Length - 1; i++)
        {
            var ch = pattern[i];
            if (ch == '\\')
            {
                if (++i >= pattern.Length - 1 || char.IsAsciiLetterOrDigit(pattern[i]))
                    return false;
                buffer.Append(pattern[i]);
            }
            else if (".*+?()[]{}|^$".Contains(ch, StringComparison.Ordinal))
            {
                return false;
            }
            else
            {
                buffer.Append(ch);
            }
        }
        literal = buffer.ToString();
        return true;
    }

    private static List<string>? Tokens(string text)
    {
        var values = new List<string>();
        var token = new StringBuilder();
        var quoted = false;
        var started = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (quoted && ch == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\')
            {
                token.Append(text[++i]);
            }
            else if (!quoted && char.IsWhiteSpace(ch))
            {
                if (started)
                {
                    values.Add(token.ToString());
                    token.Clear();
                    started = false;
                    if (values.Count > 64)
                        return null;
                }
            }
            else if (!quoted && ch == '#' && !started)
            {
                break;
            }
            else
            {
                token.Append(ch);
                started = true;
            }
        }
        if (quoted)
            return null;
        if (started)
            values.Add(token.ToString());
        return values;
    }

    private static HashSet<string>? ParseFlags(string text)
    {
        if (text.Length == 0)
            return new HashSet<string>(StringComparer.Ordinal);
        if (!text.StartsWith('[') || !text.EndsWith(']'))
            return null;
        return text[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static value => value.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
    }

    private static RedirectRule? SkipRule(string label, string reason, Notices warnings)
    {
        warnings.Add($"{label}: skipped because {reason}.");
        return null;
    }
    private static void RequireRedirects(HashSet<string> sections, Notices warnings)
    {
        if (!sections.Contains("redirects"))
            throw Invalid("sections", "This format only supports the redirects section.");
        if (sections.Count > 1)
            warnings.Add("This format only contains redirects; other selected sections are omitted.");
    }
    private static bool HasPlaceholder(string value)
    {
        for (var i = 0; i + 1 < value.Length; i++)
        {
            if (value[i] == ':' && (char.IsAsciiLetter(value[i + 1]) || value[i + 1] == '_'))
                return true;
        }
        return false;
    }
    private static bool HasConditionReference(string value)
    {
        for (var i = 0; i + 1 < value.Length; i++)
        {
            if (value[i] == '%' && char.IsAsciiDigit(value[i + 1]))
                return true;
        }
        return false;
    }
    private static bool ValidSplatTokens(string value)
    {
        var index = value.IndexOf(":splat", StringComparison.Ordinal);
        while (index >= 0)
        {
            var end = index + 6;
            if (end < value.Length && (char.IsAsciiLetterOrDigit(value[end]) || value[end] == '_'))
                return false;
            index = value.IndexOf(":splat", end, StringComparison.Ordinal);
        }
        return true;
    }
    private static bool PortableTarget(string value)
    {
        if (value.Contains("%{", StringComparison.Ordinal) || HasConditionReference(value))
            return false;
        foreach (var token in new[] { "%userid%", "%userlogin%", "[userid]", "[userlogin]", "[unixtime]", "[upper]", "[lower]", "[md5]", "[dashes]", "[underscores]" })
        {
            if (value.Contains(token, StringComparison.Ordinal))
                return false;
        }
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '$' && (i + 1 == value.Length || value[++i] is < '1' or > '9' || i + 1 < value.Length && char.IsAsciiDigit(value[i + 1])))
                return false;
        }
        return true;
    }
    private static bool PortablePattern(string value) => !value.Contains("(?<", StringComparison.Ordinal) && !value.Contains("(?'", StringComparison.Ordinal)
        && !value.Contains("(?(", StringComparison.Ordinal) && !value.Contains("\\k", StringComparison.Ordinal) && !value.Contains("\\p", StringComparison.Ordinal)
        && !value.Contains("\\P", StringComparison.Ordinal) && !value.Contains("${", StringComparison.Ordinal);
    private static bool SafeConfigValue(string value) => !value.Any(char.IsControl);
    private static string ConfigQuote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
