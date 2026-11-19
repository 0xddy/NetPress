using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NetPress.Plugins.Redirection.Transfer;

public sealed partial class RedirectionTransfer
{
    private const string FormulaPrefix = "[FORMULA] ";

    private static TransferBundle ReadCsv(string content, HashSet<string> sections, long groupId, Notices warnings)
    {
        var result = new TransferBundle();
        var rules = new List<RedirectRule>();
        var groups = new List<RedirectGroup>();
        var logs = new List<RedirectLog>();
        Dictionary<string, int>? headers = null;
        var section = "redirects";
        var first = true;
        var index = 0;
        foreach (var row in CsvRows(content))
        {
            EnsureCount(++index - (headers is null ? 0 : 1));
            if (row.All(static cell => cell.Length == 0))
                continue;
            if (first)
            {
                first = false;
                var names = row.Select(static cell => cell.Trim().ToLowerInvariant().Replace(' ', '_')).ToArray();
                var isRuleHeader = names.Contains("source", StringComparer.Ordinal) || names.Contains("source_url", StringComparer.Ordinal);
                var isLogHeader = names.Contains("url", StringComparer.Ordinal) && (names.Contains("created", StringComparer.Ordinal) || names.Contains("createdat", StringComparer.Ordinal));
                var isGroupHeader = names.Contains("name", StringComparer.Ordinal) && (names.Contains("module_id", StringComparer.Ordinal) || names.Contains("module", StringComparer.Ordinal));
                if (isRuleHeader || isLogHeader || isGroupHeader)
                {
                    headers = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var n = 0; n < names.Length; n++)
                    {
                        if (!headers.TryAdd(names[n], n))
                            throw Invalid("content", "CSV column names must be unique.");
                    }
                    section = isGroupHeader ? "groups" : isLogHeader ? sections.SetEquals(["errors_404"]) ? "errors_404" : "logs" : "redirects";
                    if (!sections.Contains(section))
                        throw Invalid("sections", "The CSV data type is not selected for import.");
                    continue;
                }
                if (!sections.Contains("redirects"))
                    throw Invalid("content", "A CSV file without a header can only contain redirects.");
            }
            var label = $"CSV row {index}";
            if (section == "groups")
            {
                var module = CsvInt(row, headers, "module_id", -1, CsvInt(row, headers, "module", -1, 1));
                if (module is < 1 or > 3)
                {
                    warnings.Add($"{label}: skipped because the execution module is not supported.");
                    continue;
                }
                groups.Add(new RedirectGroup
                {
                    Id = CsvLong(row, headers, "id"),
                    Name = Cell(row, headers, "name"),
                    Module = module,
                    Position = CsvInt(row, headers, "position"),
                    Count = CsvLong(row, headers, "count"),
                    Enabled = Cell(row, headers, "status", -1, "enabled") != "disabled",
                });
                continue;
            }
            if (section is "logs" or "errors_404")
            {
                var kind = Cell(row, headers, "kind", -1, section == "errors_404" ? "404" : "redirect");
                var actualSection = kind == "404" ? "errors_404" : "logs";
                if (actualSection != section)
                {
                    if (logs.Count > 0 || !sections.Contains(actualSection))
                        throw Invalid("content", "A CSV file must contain only one selected log type.");
                    section = actualSection;
                }
                var date = Date(Cell(row, headers, "created", -1, Cell(row, headers, "createdat")));
                if (date is null)
                {
                    warnings.Add($"{label}: skipped because the creation date is invalid.");
                    continue;
                }
                var ruleId = CsvLong(row, headers, "redirection_id");
                logs.Add(new RedirectLog
                {
                    Id = CsvLong(row, headers, "id"),
                    Kind = section == "errors_404" ? "404" : "redirect",
                    CreatedAt = date.Value,
                    Url = Cell(row, headers, "url"),
                    Ip = Cell(row, headers, "ip"),
                    IpAnonymized = Cell(row, headers, "ip_anonymized") is { Length: > 0 } masked ? CsvBool(masked, false) : null,
                    Domain = Cell(row, headers, "domain"),
                    RedirectBy = Cell(row, headers, "redirect_by").ToLowerInvariant(),
                    Target = Cell(row, headers, "sent_to"),
                    Agent = Cell(row, headers, "agent"),
                    Referrer = Cell(row, headers, "referrer"),
                    Code = CsvInt(row, headers, "http_code", -1, section == "errors_404" ? 404 : 0),
                    Method = Cell(row, headers, "request_method", -1, "GET"),
                    RuleId = ruleId == 0 ? null : ruleId,
                    Count = CsvLong(row, headers, "count", -1, 1),
                    Headers = CsvHeaders(Cell(row, headers, "request_data")),
                });
                continue;
            }
            if (row.Count < 2)
            {
                warnings.Add($"{label}: skipped because source and target columns are required.");
                continue;
            }
            var source = Cell(row, headers, "source", 0, Cell(row, headers, "source_url"));
            var code = CsvInt(row, headers, "code", 3, 301);
            var rule = new RedirectRule
            {
                Url = source,
                Target = Cell(row, headers, "target", 1, Cell(row, headers, "target_url")),
                Regex = CsvBool(Cell(row, headers, "regex", 2), source.IndexOfAny(['(', ')', '[', ']', '$', '^', '*']) >= 0),
                Code = code,
                Action = Cell(row, headers, "type", 4, IsErrorCode(code) ? "error" : "url"),
                Title = Cell(row, headers, "title", 6),
                Hits = CsvLong(row, headers, "hits", 5),
                Enabled = Cell(row, headers, "status", 7, "active") != "disabled",
                GroupId = CsvLong(row, headers, "group_id", -1, groupId),
                Position = CsvInt(row, headers, "position"),
                IgnoreCase = CsvBool(Cell(row, headers, "ignore_case"), true),
                IgnoreSlash = CsvBool(Cell(row, headers, "ignore_slash"), true),
                Query = Cell(row, headers, "query", -1, "exact"),
                LastAccess = Date(Cell(row, headers, "last_access")),
                ExcludeLogs = CsvBool(Cell(row, headers, "exclude_logs"), false),
                Match = Cell(row, headers, "match", -1, "url"),
                UnmatchedTarget = Cell(row, headers, "unmatched_target"),
            };
            if (rule.Match != "url" || rule.UnmatchedTarget.Length > 0 || rule.Action is not ("url" or "error"))
                warnings.Add($"{label}: skipped because CSV cannot describe this condition or action; use JSON.");
            else if (ValidateRule(rule, label, warnings, strict: true))
                rules.Add(rule);
        }
        result.Redirects = rules;
        result.Groups = groups;
        if (section == "errors_404")
            result.Errors404 = logs;
        else
            result.Logs = logs;
        return result;
    }

    private static string WriteCsv(TransferBundle bundle, HashSet<string> sections, Notices warnings, string[] columns)
    {
        if (sections.Count != 1 || sections.Contains("settings"))
            throw Invalid("sections", "CSV exports require exactly one section: redirects, groups, logs, or errors_404.");
        var output = new StringBuilder();
        if (sections.Contains("redirects"))
        {
            CsvLine(output, ["source", "target", "regex", "code", "type", "hits", "title", "status", "group_id", "position", "ignore_case", "ignore_slash", "query", "last_access", "exclude_logs"]);
            foreach (var rule in bundle.Redirects)
            {
                if (!ValidateRule(rule, $"Redirect {rule.Id}", warnings))
                    continue;
                if (rule.Match != "url" || rule.UnmatchedTarget.Length > 0 || rule.Action is not ("url" or "error"))
                {
                    warnings.Add($"Redirect {rule.Id}: skipped because CSV cannot describe this condition or action; use JSON.");
                    continue;
                }
                CsvLine(output, [rule.Url, rule.Target, rule.Regex ? "1" : "0", Number(rule.Code), rule.Action, Number(rule.Hits), rule.Title,
                    rule.Enabled ? "active" : "disabled", Number(rule.GroupId), Number(rule.Position), rule.IgnoreCase ? "1" : "0", rule.IgnoreSlash ? "1" : "0",
                    rule.Query, rule.LastAccess is { } date ? Iso(date) : "", rule.ExcludeLogs ? "1" : "0"]);
            }
            if (bundle.Redirects.Count > 0)
                warnings.Add("CSV includes NetPress columns for source flags, groups, and statistics. Other importers may ignore these columns; use JSON for a complete backup.");
        }
        else if (sections.Contains("groups"))
        {
            CsvLine(output, ["id", "name", "module_id", "status", "position", "count"]);
            foreach (var group in bundle.Groups)
                CsvLine(output, [Number(group.Id), group.Name, Number(group.Module), group.Enabled ? "enabled" : "disabled", Number(group.Position), Number(group.Count)]);
        }
        else
        {
            IReadOnlyList<string> names = columns.Length > 0 ? columns : ["id", "created", "url", "ip", "agent", "referrer", "http_code", "request_method", "redirection_id", "sent_to", "count", "request_data", "kind", "domain", "redirect_by", "ip_anonymized"];
            CsvLine(output, names);
            var logs = sections.Contains("logs") ? bundle.Logs : bundle.Errors404;
            foreach (var row in WriteLogs(logs, warnings, columns))
            {
                var values = names.Select(name => row?[name] is { } value ? name == "request_data" ? value.ToJsonString() : value.ToString() : "");
                CsvLine(output, values);
            }
        }
        return output.ToString();
    }

    private static IEnumerable<List<string>> CsvRows(string content)
    {
        var separator = CsvSeparator(content);
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var closed = false;
        var recordChars = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (++recordChars > MaxRecordChars)
                throw Invalid("content", "A CSV record must not exceed 65,536 characters.");
            var ch = content[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                        closed = true;
                    }
                }
                else
                {
                    cell.Append(ch);
                }
                continue;
            }
            if (ch == separator || ch is '\r' or '\n')
            {
                row.Add(UnescapeCsv(cell.ToString()));
                if (row.Count > 128)
                    throw Invalid("content", "A CSV record must not contain more than 128 columns.");
                cell.Clear();
                closed = false;
                if (ch is '\r' or '\n')
                {
                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                        i++;
                    yield return row;
                    row = [];
                    recordChars = 0;
                }
                continue;
            }
            if (closed)
            {
                if (ch is ' ' or '\t')
                    continue;
                throw Invalid("content", "Unexpected text follows a quoted CSV field.");
            }
            if (ch == '"')
            {
                if (cell.Length != 0)
                    throw Invalid("content", "A CSV quote must start a field or be escaped inside a quoted field.");
                quoted = true;
            }
            else
            {
                cell.Append(ch);
            }
        }
        if (quoted)
            throw Invalid("content", "A quoted CSV field is not closed.");
        if (cell.Length > 0 || row.Count > 0 || closed)
        {
            row.Add(UnescapeCsv(cell.ToString()));
            yield return row;
        }
    }

    private static char CsvSeparator(string content)
    {
        var counts = new int[3];
        var quoted = false;
        foreach (var ch in content.AsSpan(0, Math.Min(content.Length, MaxRecordChars)))
        {
            if (ch == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted)
            {
                if (ch is '\r' or '\n')
                    break;
                if (ch == ',')
                    counts[0]++;
                else if (ch == ';')
                    counts[1]++;
                else if (ch == '|')
                    counts[2]++;
            }
        }
        return counts[1] > counts[0] && counts[1] >= counts[2] ? ';' : counts[2] > counts[0] ? '|' : ',';
    }

    private static void CsvLine(StringBuilder output, IEnumerable<string> values)
    {
        var first = true;
        foreach (var value in values)
        {
            if (!first)
                output.Append(',');
            first = false;
            var safe = value.StartsWith(FormulaPrefix, StringComparison.Ordinal) || Formula(value) ? FormulaPrefix + value : value;
            output.Append('"').Append(safe.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        }
        output.Append("\r\n");
        if (output.Length > MaxBytes)
            throw Invalid("content", "The file must not exceed 32 MB.");
    }

    private static bool Formula(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
                continue;
            return ch is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠';
        }
        return false;
    }
    private static string UnescapeCsv(string value)
    {
        if (!value.StartsWith(FormulaPrefix, StringComparison.Ordinal))
            return value;
        var rest = value[FormulaPrefix.Length..];
        return rest.StartsWith(FormulaPrefix, StringComparison.Ordinal) || Formula(rest) ? rest : value;
    }
    private static string Cell(IReadOnlyList<string> row, Dictionary<string, int>? headers, string name, int position = -1, string fallback = "")
    {
        var index = headers is null ? position : headers.TryGetValue(name, out var found) ? found : -1;
        return index >= 0 && index < row.Count ? row[index] : fallback;
    }
    private static long CsvLong(IReadOnlyList<string> row, Dictionary<string, int>? headers, string name, int position = -1, long fallback = 0) => long.TryParse(Cell(row, headers, name, position), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static int CsvInt(IReadOnlyList<string> row, Dictionary<string, int>? headers, string name, int position = -1, int fallback = 0) => int.TryParse(Cell(row, headers, name, position), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static bool CsvBool(string value, bool fallback) => value.Trim().ToLowerInvariant() switch { "1" or "true" => true, "0" or "false" => false, _ => fallback };
    private static Dictionary<string, string> CsvHeaders(string value)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (value.Length == 0)
            return result;
        using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 8 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw Invalid("content", "CSV request headers must be a JSON object.");
        foreach (var header in document.RootElement.EnumerateObject())
        {
            if (!SensitiveHeader(header.Name) && header.Value.ValueKind == JsonValueKind.String)
                result[header.Name] = header.Value.GetString() ?? "";
        }
        return result;
    }
}
