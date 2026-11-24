using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NetPress.Plugins.Redirection.Transfer;

/// <summary>独立转换 Redirection 5.10.1 文件；只处理内存数据，不执行规则或访问站点。</summary>
public sealed partial class RedirectionTransfer : IRedirectionTransfer
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxItems = 100_000;
    private const int MaxRecordChars = 65_536;
    private const int MaxPatternChars = 8_192;
    private static readonly string[] SectionNames = ["redirects", "groups", "logs", "errors_404", "settings"];
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly JsonSerializerOptions PrettyJson = new(RedirectionJson.Default.Options) { WriteIndented = true };

    /// <inheritdoc />
    public TransferBundle Parse(ImportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var content = request.Content ?? "";
        EnsureSize(content);
        var sections = Sections(request.Sections);
        var warnings = new Notices();
        try
        {
            var result = request.Format?.ToLowerInvariant() switch
            {
                "json" => ReadJson(content.TrimStart('\uFEFF'), sections, warnings),
                "csv" => ReadCsv(content.TrimStart('\uFEFF'), sections, request.GroupId, warnings),
                "apache" => ReadApache(content.TrimStart('\uFEFF'), sections, request.GroupId, warnings),
                "redirects" => ReadRedirects(content.TrimStart('\uFEFF'), sections, request.GroupId, warnings),
                _ => throw Invalid("format", "The import format is not supported."),
            };
            EnsureCount((long)result.Redirects.Count + result.Groups.Count + result.Logs.Count + result.Errors404.Count);
            result.Warnings = warnings.Values;
            return result;
        }
        catch (JsonException)
        {
            throw Invalid("content", "The JSON content is invalid or exceeds the supported nesting depth.");
        }
    }

    /// <inheritdoc />
    public ExportFile Write(TransferBundle bundle, ExportRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(request);
        var sections = Sections(request.Sections);
        EnsureCount((long)bundle.Redirects.Count + bundle.Groups.Count + bundle.Logs.Count + bundle.Errors404.Count);
        var warnings = new Notices();
        foreach (var notice in bundle.Warnings)
            warnings.Add(notice);
        var format = request.Format?.ToLowerInvariant();
        if (request.Query.GroupBy.Length > 0 && sections.Count == 1 && (sections.Contains("logs") || sections.Contains("errors_404")))
            return WriteLogSummary(bundle, request, now, sections, format, warnings);
        var columns = LogColumns(request.Columns, sections);
        var content = format switch
        {
            "json" => WriteJson(bundle, sections, now, warnings, columns),
            "csv" => WriteCsv(bundle, sections, warnings, columns),
            "apache" or "nginx" or "redirects" => WriteServer(bundle, sections, format, now, warnings),
            _ => throw Invalid("format", "The export format is not supported."),
        };
        EnsureSize(content);
        var extension = format switch { "apache" => "htaccess", "nginx" => "conf", _ => format };
        var filename = format == "redirects" ? "_redirects" : $"redirection-{now.UtcDateTime:yyyyMMdd-HHmmss}.{extension}";
        var contentType = format switch { "json" => "application/json; charset=utf-8", "csv" => "text/csv; charset=utf-8", _ => "text/plain; charset=utf-8" };
        return new ExportFile(filename, contentType, content, warnings.Values);
    }

    private static ExportFile WriteLogSummary(TransferBundle bundle, ExportRequest request, DateTimeOffset now, HashSet<string> sections, string? format, Notices warnings)
    {
        var key = request.Query.GroupBy;
        if (key is not ("url" or "agent" or "ip") || format is not ("json" or "csv"))
            throw Invalid("format", "Log summaries support JSON or CSV and a valid grouping.");
        var logs = sections.Contains("logs") ? bundle.Logs : bundle.Errors404;
        var grouped = logs.GroupBy(log => key == "url" ? log.Url : key == "agent" ? log.Agent : log.Ip, StringComparer.Ordinal)
            .OrderBy(static group => group.Key, StringComparer.Ordinal).ToArray();
        string content;
        if (format == "csv")
        {
            var output = new StringBuilder();
            CsvLine(output, [key, "count"]);
            foreach (var group in grouped)
                CsvLine(output, [group.Key, Number(group.Count())]);
            content = output.ToString();
        }
        else
        {
            var items = new JsonArray([.. grouped.Select(group => (JsonNode)new JsonObject { [key] = group.Key, ["count"] = group.Count() })]);
            content = new JsonObject { ["groupBy"] = key, ["items"] = items }.ToJsonString(PrettyJson);
        }
        EnsureSize(content);
        return new ExportFile($"redirection-log-summary-{now.UtcDateTime:yyyyMMdd-HHmmss}.{format}", format == "csv" ? "text/csv; charset=utf-8" : "application/json; charset=utf-8", content, warnings.Values);
    }

    // 显示列使用管理 API 的 camelCase 名称，文件仍沿用原版字段名；空选择为完整备份。
    private static readonly Dictionary<string, string> LogColumnNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["id"] = "id",
        ["kind"] = "kind",
        ["createdAt"] = "created",
        ["url"] = "url",
        ["target"] = "sent_to",
        ["code"] = "http_code",
        ["method"] = "request_method",
        ["agent"] = "agent",
        ["referrer"] = "referrer",
        ["ip"] = "ip",
        ["ipAnonymized"] = "ip_anonymized",
        ["domain"] = "domain",
        ["redirectBy"] = "redirect_by",
        ["ruleId"] = "redirection_id",
        ["count"] = "count",
        ["headers"] = "request_data",
    };

    private static string[] LogColumns(IReadOnlyList<string>? columns, HashSet<string> sections)
    {
        if (columns is null || columns.Count == 0)
            return [];
        if (sections.Count != 1 || !sections.Overlaps(["logs", "errors_404"]))
            throw Invalid("columns", "Column selection is available only for one log section.");
        if (columns.Count > LogColumnNames.Count || columns.Any(column => column is null || !LogColumnNames.ContainsKey(column)))
            throw Invalid("columns", "Choose valid log columns to export.");
        return columns.Distinct(StringComparer.Ordinal).Select(column => LogColumnNames[column]).ToArray();
    }

    private static HashSet<string> Sections(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
            throw Invalid("sections", "Select at least one data section.");
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (!SectionNames.Contains(value, StringComparer.Ordinal))
                throw Invalid("sections", "A selected data section is not supported.");
            result.Add(value);
        }
        return result;
    }

    private static void EnsureSize(string content)
    {
        if (content.Length > MaxBytes || Encoding.UTF8.GetByteCount(content) > MaxBytes)
            throw Invalid("content", "The file must not exceed 32 MB.");
    }

    private static void EnsureCount(long count)
    {
        if (count > MaxItems)
            throw Invalid("content", "The file must not contain more than 100,000 records.");
    }

    private static RedirectionException Invalid(string field, string message) => new("redirection.transfer.invalid", message, 400, field);

    private static bool ValidateRule(RedirectRule rule, string label, Notices warnings, bool strict = false)
    {
        string? reason = null;
        var malformed = false;
        if (string.IsNullOrWhiteSpace(rule.Url) || rule.Condition is null || rule.Target is null || rule.UnmatchedTarget is null
            || rule.Condition.Value is null || rule.Condition.Name is null || rule.Title is null)
        {
            reason = "the source or condition is missing";
            malformed = true;
        }
        else if (rule.Match is not ("url" or "login" or "role" or "referrer" or "agent" or "cookie" or "ip" or "server" or "header" or "custom" or "page" or "language"))
        {
            reason = "the match type is not supported";
        }
        else if (rule.Action is not ("url" or "random" or "pass" or "error" or "nothing"))
        {
            reason = "the action type is not supported";
        }
        else if (rule.Query is not ("exact" or "exactorder" or "ignore" or "pass"))
        {
            reason = "the query matching mode is not supported";
        }
        else if (rule.Action is "url" or "random" && !IsRedirectCode(rule.Code))
        {
            reason = "the redirect status is not supported";
            malformed = true;
        }
        else if (rule.Action == "error" && !IsErrorCode(rule.Code))
        {
            reason = "the error status is not supported";
            malformed = true;
        }
        else if (rule.Match == "page" && rule.Condition.Value is not ("" or "404"))
        {
            reason = "only the 404 page condition is supported";
        }
        else if (rule.Url.Length > MaxPatternChars || rule.Condition.Value.Length > MaxPatternChars || rule.Target.Length > MaxPatternChars || rule.UnmatchedTarget.Length > MaxPatternChars)
        {
            reason = "a rule value exceeds 8,192 characters";
            malformed = true;
        }
        else if (rule.Regex && !ValidRegex(rule.Url, checkMixedGroups: true)
            || rule.Condition.Regex && !ValidRegex(rule.Condition.Value, checkMixedGroups: false))
        {
            reason = "a regular expression is invalid or is not supported by .NET";
            malformed = true;
        }
        if (reason is null)
            return true;
        if (strict && malformed)
            throw Invalid("content", $"{label}: {reason}.");
        warnings.Add($"{label}: skipped because {reason}.");
        return false;
    }

    private static bool ValidRegex(string pattern, bool checkMixedGroups)
    {
        try
        {
            var expression = new Regex(Uri.UnescapeDataString(pattern), RegexOptions.CultureInvariant | RegexOptions.Singleline, PatternTimeout);
            if (!checkMixedGroups)
                return true;
            var names = expression.GetGroupNames();
            return !(names.Any(static name => !int.TryParse(name, out _)) && names.Any(static name => name != "0" && int.TryParse(name, out _)));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsRedirectCode(int code) => code is 301 or 302 or 303 or 304 or 307 or 308;
    private static bool IsErrorCode(int code) => code is 400 or 401 or 403 or 404 or 410 or 418 or 451 or 500 or 501 or 502 or 503 or 504;
    private static bool IsPortableCode(int code) => code is 301 or 302 or 303 or 307 or 308;
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Iso(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);

    private static DateTime? Date(string value)
    {
        if (value.Length == 0 || value is "-" or "0000-00-00 00:00:00")
            return null;
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds is >= -62_135_596_800 and <= 253_402_300_799)
            return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime : null;
    }

    private static IEnumerable<(int Number, string Text)> Lines(string content)
    {
        using var reader = new StringReader(content);
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (++count > MaxItems * 8)
                throw Invalid("content", "The text file contains too many lines.");
            if (line.Length > MaxRecordChars)
                throw Invalid("content", "A text line must not exceed 65,536 characters.");
            yield return (count, line.Trim());
        }
    }

    private static bool SensitiveHeader(string name) => name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)
        || name.Contains("token", StringComparison.OrdinalIgnoreCase)
        || name.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || name.Contains("password", StringComparison.OrdinalIgnoreCase)
        || name.Contains("credential", StringComparison.OrdinalIgnoreCase)
        || name.Contains("api-key", StringComparison.OrdinalIgnoreCase)
        || name.Contains("apikey", StringComparison.OrdinalIgnoreCase);

    /// <summary>限制逐行警告数量，避免错误文件产生无界诊断。</summary>
    private sealed class Notices
    {
        private readonly List<string> _values = [];
        public IReadOnlyList<string> Values => _values;
        public void Add(string value)
        {
            if (_values.Count < 1_000)
                _values.Add(value);
            else if (_values.Count == 1_000)
                _values.Add("Further warnings were omitted after the first 1,000 entries.");
        }
    }
}
