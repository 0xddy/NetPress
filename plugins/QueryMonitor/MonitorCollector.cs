using System.Data;
using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Localization;
using NetPress.Diagnostics;

namespace NetPress.Plugins.QueryMonitor;

/// <summary>将宿主诊断事件写入当前 Shell 中已启用监控的请求。</summary>
internal sealed class MonitorCollector : IDisposable
{
    private const string HookSource = "NetPress.Hooks";
    private const string HttpSource = "System.Net.Http";
    private const string BlockSource = "NetPress.Blocks";
    private const string CacheSource = "NetPress.Cache";
    private const string IdentitySource = "NetPress.Identity";
    private const string ApiSource = "NetPress.Api";
    private const string ExtensionSource = "NetPress.QueryMonitor";
    private const string HookOperation = "hook.handler";
    private const string EfListener = "Microsoft.EntityFrameworkCore";
    private const string SqlExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";
    private const string SqlExecuted = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted";
    private const string SqlError = "Microsoft.EntityFrameworkCore.Database.Command.CommandError";
    private const string CapturedActivity = "NetPress.QueryMonitor.CapturedActivity";
    private const int MetadataLimit = 200;
    private const int SqlLimit = 2048;
    private const int SqlScanLimit = 8192;

    private readonly IHttpContextAccessor _http;
    private readonly IStringLocalizer? _localizer;
    private readonly ActivityListener _activities;
    private readonly IDisposable _allListeners;
    private readonly object _subscriptionsLock = new();
    private readonly List<IDisposable> _subscriptions = [];
    private volatile bool _disposed;

    public MonitorCollector(IHttpContextAccessor http, TimeProvider clock, IStringLocalizerFactory? localizers = null)
    {
        _http = http;
        _localizer = localizers?.Create(QueryMonitorPlugin.Id, string.Empty);
        Memory = new RequestMemorySampler(clock);
        _allListeners = DiagnosticListener.AllListeners.Subscribe(new Observer<DiagnosticListener>(SubscribeToCommands));
        _activities = new ActivityListener
        {
            ShouldListenTo = static source => source.Name is HookSource or HttpSource or BlockSource or CacheSource or IdentitySource or ApiSource or ExtensionSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => Sample(),
            SampleUsingParentId = (ref ActivityCreationOptions<string> options) => Sample(),
            ActivityStarted = StartActivity,
            ActivityStopped = RecordActivity,
        };
        ActivitySource.AddActivityListener(_activities);
    }

    internal RequestMemorySampler Memory { get; }

    private RequestTrace? CurrentTrace()
    {
        var trace = _disposed ? null : _http.HttpContext?.Features.Get<RequestTrace>();
        return trace?.Owner == this ? trace : null;
    }

    private ActivitySamplingResult Sample() => CurrentTrace() is null
        ? ActivitySamplingResult.None
        : ActivitySamplingResult.AllData;

    private void SubscribeToCommands(DiagnosticListener listener)
    {
        if (listener.Name is not (EfListener or DbCommandDiagnostics.ListenerName))
        {
            return;
        }

        lock (_subscriptionsLock)
        {
            if (!_disposed)
            {
                // EF 缓存“命令诊断已关闭”的判断。订阅名称保持稳定，是否记入报告在事件处理时按请求判定。
                _subscriptions.Add(listener.Name == EfListener
                    ? listener.Subscribe(new Observer<KeyValuePair<string, object?>>(RecordEf),
                        static (name, _, _) => name is SqlExecuting or SqlExecuted or SqlError)
                    : listener.Subscribe(new Observer<KeyValuePair<string, object?>>(RecordDirectCommand),
                        (name, _, _) => name is (DbCommandDiagnostics.CommandExecuting or DbCommandDiagnostics.CommandCompleted) &&
                            CurrentTrace() is not null));
            }
        }
    }

    private void RecordEf(KeyValuePair<string, object?> entry)
    {
        if (CurrentTrace() is not { } trace)
        {
            return;
        }

        switch (entry.Value)
        {
            case CommandEventData starting when entry.Key == SqlExecuting && NearestHook(Activity.Current) is null:
                if (trace.NeedsCaller)
                    trace.RememberCaller(starting.CommandId, ApplicationCaller());
                break;
            case CommandExecutedEventData executed when entry.Key == SqlExecuted:
                RecordEfSql(trace, executed, executed.Duration, failed: false);
                break;
            case CommandErrorEventData error when entry.Key == SqlError:
                RecordEfSql(trace, error, error.Duration, failed: true);
                break;
        }
    }

    private void RecordDirectCommand(KeyValuePair<string, object?> entry)
    {
        if (CurrentTrace() is not { } trace)
            return;

        switch (entry.Value)
        {
            case Guid id when entry.Key == DbCommandDiagnostics.CommandExecuting:
                if (NearestHook(Activity.Current) is null && trace.NeedsCaller)
                    trace.RememberCaller(id, ApplicationCaller());
                break;
            case DbCommandCompleted completed when entry.Key == DbCommandDiagnostics.CommandCompleted:
                var hook = NearestHook(Activity.Current);
                var frame = trace.TakeCaller(completed.Id);
                var component = HookPlugin(hook) ?? frame?.Component ?? completed.Provider;
                var caller = HookHandler(hook) ?? frame?.Caller ?? "DbCommand";
                trace.SetDatabase(completed.Provider);
                RecordSql(trace, completed.CommandType, completed.CommandText, completed.Provider, component, caller,
                    completed.Duration, completed.Failed, "adoNet");
                break;
        }
    }

    private static (string Component, string Caller)? ApplicationCaller()
    {
        foreach (var frame in new StackTrace(false).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            var assembly = type?.Assembly.GetName().Name;
            if (type is null || IsFrameworkAssembly(assembly) ||
                type == typeof(DbCommandDiagnostics) || type.DeclaringType == typeof(DbCommandDiagnostics))
            {
                continue;
            }

            if (method!.Name == "MoveNext" && type.DeclaringType is { } parent && type.Name.StartsWith('<') &&
                type.Name.IndexOf('>') is > 1 and var end)
            {
                return (assembly!, parent.FullName + "." + type.Name[1..end]);
            }

            return (assembly!, type.FullName + "." + method.Name);
        }
        return null;
    }

    private static bool IsFrameworkAssembly(string? assembly) =>
        string.IsNullOrEmpty(assembly) ||
        assembly is "mscorlib" or "netstandard" ||
        assembly.StartsWith("System.", StringComparison.Ordinal) ||
        assembly.StartsWith("Microsoft.", StringComparison.Ordinal) ||
        assembly.StartsWith("NetPress.Plugins.QueryMonitor", StringComparison.Ordinal) ||
        assembly.StartsWith("Npgsql", StringComparison.Ordinal) ||
        assembly.StartsWith("MySqlConnector", StringComparison.Ordinal) ||
        assembly.StartsWith("MySql.", StringComparison.Ordinal) ||
        assembly.StartsWith("Enyim", StringComparison.Ordinal) ||
        assembly.StartsWith("StackExchange", StringComparison.Ordinal) ||
        assembly.StartsWith("FluentValidation", StringComparison.Ordinal) ||
        assembly.StartsWith("Polly", StringComparison.Ordinal) ||
        assembly.StartsWith("Fluid", StringComparison.Ordinal) ||
        assembly.StartsWith("AngleSharp", StringComparison.Ordinal) ||
        assembly.StartsWith("SkiaSharp", StringComparison.Ordinal) ||
        assembly.StartsWith("SixLabors", StringComparison.Ordinal) ||
        assembly.StartsWith("AWSSDK", StringComparison.Ordinal) ||
        assembly.StartsWith("Azure.", StringComparison.Ordinal) ||
        assembly.StartsWith("Google.", StringComparison.Ordinal) ||
        assembly.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ||
        assembly.StartsWith("testhost", StringComparison.OrdinalIgnoreCase);

    private void RecordEfSql(RequestTrace trace, CommandEventData data, TimeSpan duration, bool failed)
    {
        var contextType = data.Context?.GetType();
        var hook = NearestHook(Activity.Current);
        var frame = trace.TakeCaller(data.CommandId);
        var component = HookPlugin(hook) ?? frame?.Component ?? contextType?.Assembly.GetName().Name ?? "EF Core";
        var caller = HookHandler(hook) ?? frame?.Caller ?? contextType?.FullName ?? "DbCommand";
        var provider = data.Context?.Database.ProviderName;
        trace.SetDatabase(provider);
        RecordSql(trace, data.Command.CommandType, data.Command.CommandText, provider, component, caller, duration, failed, "efCore");
    }

    private void RecordSql(RequestTrace trace, CommandType type, string commandText, string? provider, string component,
        string caller, TimeSpan duration, bool failed, string source)
    {
        var (verb, text) = SqlSummary(type, commandText, provider, _localizer);
        trace.Add("sql", verb, Limit(component), Limit(caller), duration.TotalMilliseconds, failed, text,
            trace.Fingerprint(commandText), sqlSource: source);
    }

    private void StartActivity(Activity activity)
    {
        if (CurrentTrace() is { } trace)
        {
            // 其他监听者可能保留活动，仅使用 BCL 字符串，不把插件程序集挂在活动上。
            activity.SetCustomProperty(CapturedActivity, trace.Id);
        }
    }

    private void RecordActivity(Activity activity)
    {
        if (CurrentTrace() is not { } trace ||
            activity.GetCustomProperty(CapturedActivity) is not string captured || captured != trace.Id)
        {
            return;
        }

        activity.SetCustomProperty(CapturedActivity, null);
        var duration = activity.Duration.TotalMilliseconds;
        var failed = activity.Status == ActivityStatusCode.Error;
        switch (activity.Source.Name, activity.OperationName)
        {
            case (HookSource, HookOperation) when Tag(activity, "netpress.hook.name") is { } hook:
                trace.Add("hook", Limit(hook), Limit(HookPlugin(activity) ?? "NetPress"),
                    Limit(HookHandler(activity) ?? hook), duration, failed);
                break;
            case (HttpSource, "System.Net.Http.HttpRequestOut"):
                RecordHttp(trace, activity, failed);
                break;
            case (BlockSource, "block.render") when Tag(activity, "netpress.block.type") is { } block:
                var attributes = Tag(activity, "netpress.block.attributes");
                trace.Add("block", Limit(block), Limit(HookPlugin(activity) ?? BlockSource), Limit(block),
                    duration, failed, attributes is null ? null : Limit(attributes));
                break;
            case (CacheSource, "cache.read") when Tag(activity, "netpress.cache.result") is { } result && result is "hit" or "miss":
                trace.Add("cache", result, CacheSource, "cache.read", duration, failed);
                break;
            case (IdentitySource, "capability.check") when Tag(activity, "netpress.capability.name") is { } capability:
                var decision = activity.GetTagItem("netpress.capability.granted") switch
                {
                    true or "allow" => "allow",
                    false or "deny" => "deny",
                    _ => null,
                };
                trace.Add("capability", Limit(capability), IdentitySource, "capability.check", duration, failed, decision);
                break;
            case (ExtensionSource, _):
                var parent = NearestHook(activity.Parent);
                trace.Add("log", Limit(activity.DisplayName), Limit(HookPlugin(parent) ?? ExtensionSource),
                    Limit(HookHandler(parent) ?? activity.OperationName), duration, failed);
                foreach (var marker in activity.Events.Take(32))
                {
                    var age = (activity.StartTimeUtc + activity.Duration - marker.Timestamp.UtcDateTime).TotalMilliseconds;
                    trace.Add("log", Limit(marker.Name), Limit(HookPlugin(parent) ?? ExtensionSource),
                        Limit(activity.DisplayName), 0, offsetMs: Math.Clamp(age, 0, duration));
                }
                break;
            case (ApiSource, "request.error"):
                trace.Add("error", Limit(Tag(activity, "error.type") ?? "request.error"), ApiSource,
                    Limit(Tag(activity, "code.function.name") ?? "request.error"), duration, failed: true);
                break;
        }
    }

    private void RecordHttp(RequestTrace trace, Activity activity, bool failed)
    {
        var method = activity.GetTagItem("http.request.method") as string ?? "HTTP";
        var host = activity.GetTagItem("server.address") as string;
        if (host is null && activity.GetTagItem("url.full") is string url &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            host = uri.IdnHost;
        }

        var status = activity.GetTagItem("http.response.status_code") is int code ? code : (int?)null;
        var parentHook = NearestHook(activity.Parent);
        trace.Add("http", Limit(method + " " + (host ?? L(_localizer, "未知主机"))),
            Limit(HookPlugin(parentHook) ?? "System.Net.Http"),
            Limit(HookHandler(parentHook) ?? "HttpClient"), activity.Duration.TotalMilliseconds,
            failed || status >= 400, status?.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static Activity? NearestHook(Activity? activity)
    {
        for (var current = activity; current is not null; current = current.Parent)
        {
            if (IsHook(current))
            {
                return current;
            }
        }

        return null;
    }

    private static bool IsHook(Activity activity) =>
        activity.Source.Name == HookSource && activity.OperationName == HookOperation;

    private static string? HookPlugin(Activity? activity) =>
        activity?.GetTagItem("netpress.plugin.id") as string;

    private static string? HookHandler(Activity? activity) =>
        activity?.GetTagItem("netpress.handler.id") as string;

    private static string? Tag(Activity activity, string name) => activity.GetTagItem(name) as string;

    private static string Limit(string value) => value.Length <= MetadataLimit ? value : value[..MetadataLimit];

    private static (string Verb, string Text) SqlSummary(CommandType type, string text, string? provider, IStringLocalizer? localizer)
    {
        if (type != CommandType.Text)
        {
            return ("SQL", L(localizer, "已隐藏非文本命令"));
        }

        var sql = text.AsSpan();
        var input = sql[..Math.Min(sql.Length, SqlScanLimit)];
        var output = new StringBuilder(Math.Min(input.Length, SqlLimit));
        var verb = "SQL";
        var index = 0;
        var hasVerb = false;
        while (index < input.Length && output.Length < SqlLimit)
        {
            var ch = input[index];
            if (char.IsWhiteSpace(ch))
            {
                AppendSpace(output);
                index++;
            }
            else if (input[index..].StartsWith("--", StringComparison.Ordinal) || ch == '#')
            {
                // 非标准注释起始符无法跨提供程序安全重建，隐藏整条命令。
                if (ch == '#' || (index + 2 < input.Length && !char.IsWhiteSpace(input[index + 2])))
                    return ("SQL", L(localizer, "已隐藏包含方言注释的命令"));
                while (index < input.Length && input[index] is not ('\r' or '\n'))
                {
                    index++;
                }

                AppendSpace(output);
            }
            else if (input[index..].StartsWith("/*", StringComparison.Ordinal))
            {
                SkipBlockComment(input, ref index);
                AppendSpace(output);
            }
            else if (!hasVerb)
            {
                var start = index;
                while (index < input.Length && char.IsAsciiLetter(input[index]))
                {
                    index++;
                }

                if (index - start is < 1 or > 8 || (index < input.Length && IsWord(input[index])))
                {
                    return ("SQL", L(localizer, "已隐藏非数据查询命令"));
                }

                verb = input[start..index].ToString().ToUpperInvariant();
                if (verb is not ("SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "REPLACE" or "MERGE" or "VALUES"))
                {
                    return ("SQL", L(localizer, "已隐藏非数据查询命令"));
                }

                hasVerb = true;
                output.Append(verb);
            }
            else if (ch == ';')
            {
                // 在首条命令结束处停止，避免显示批次中未经检查的命令。
                return (verb, output.ToString().TrimEnd());
            }
            else if (ch is '\'' or '"' or '`' or '[')
            {
                var start = index;
                var end = ch == '[' ? ']' : ch;
                if (!SkipQuoted(input, ref index, end))
                {
                    return (verb, L(localizer, "已隐藏包含未识别引号的命令"));
                }

                // SQLite/MySQL 的双引号也可能代表字符串。只保留明确的标识符位置。
                var simple = input[(start + 1)..(index - 1)];
                var identifier = ch == '`' || provider is "Npgsql" or "Npgsql.EntityFrameworkCore.PostgreSQL" ||
                    input[index..].TrimStart().StartsWith(".", StringComparison.Ordinal) ||
                    input[..start].TrimEnd().EndsWith(".", StringComparison.Ordinal) || IsTablePosition(input[..start]);
                if (ch is not ('\'' or '[') && identifier && simple.Length is > 0 and <= 128 && IsSimpleName(simple))
                    output.Append(input[start..index]);
                else
                    output.Append('?');
            }
            else if (ch is '@' or ':' or '?' or '$')
            {
                // PostgreSQL 的美元引号可能包含任意正文。除纯数字占位符外，整条命令隐藏。
                if (ch == '$' && (index + 1 == input.Length || !char.IsAsciiDigit(input[index + 1])))
                {
                    return (verb, L(localizer, "已隐藏包含美元引号的命令"));
                }

                index++;
                while (index < input.Length && IsWord(input[index]))
                {
                    index++;
                }

                output.Append('?');
            }
            else if (char.IsAsciiDigit(ch) || (ch == '.' && index + 1 < input.Length && char.IsAsciiDigit(input[index + 1])))
            {
                SkipNumber(input, ref index);
                output.Append('?');
            }
            else if (IsWord(ch) || ch is '(' or ')' or ',' or '.' or '=' or '<' or '>' or '!' or '+' or '-' or '*' or '/' or '%' or '|' or '&' or '^' or '~')
            {
                output.Append(ch);
                index++;
            }
            else
            {
                return (verb, L(localizer, "已隐藏包含未识别字符的命令"));
            }
        }

        if (!hasVerb)
        {
            return ("SQL", L(localizer, "已隐藏非数据查询命令"));
        }

        if (index < sql.Length)
        {
            output.Length = Math.Min(output.Length, SqlLimit - 1);
            output.Append('…');
        }

        return (verb, output.ToString().TrimEnd());
    }

    private static bool IsTablePosition(ReadOnlySpan<char> prefix)
    {
        prefix = prefix.TrimEnd();
        var start = prefix.Length;
        while (start > 0 && IsWord(prefix[start - 1]))
            start--;
        var word = prefix[start..];
        return word.Equals("FROM", StringComparison.OrdinalIgnoreCase) || word.Equals("JOIN", StringComparison.OrdinalIgnoreCase) ||
            word.Equals("INTO", StringComparison.OrdinalIgnoreCase) || word.Equals("UPDATE", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSimpleName(ReadOnlySpan<char> name)
    {
        foreach (var ch in name)
        {
            if (!IsWord(ch))
                return false;
        }

        return true;
    }

    private static bool IsWord(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static void SkipNumber(ReadOnlySpan<char> input, ref int index)
    {
        while (index < input.Length)
        {
            var ch = input[index];
            if (IsWord(ch) || ch == '.' ||
                (ch is '+' or '-' && index > 0 && input[index - 1] is 'e' or 'E'))
            {
                index++;
                continue;
            }

            break;
        }
    }

    private static void AppendSpace(StringBuilder output)
    {
        if (output.Length != 0 && output[output.Length - 1] != ' ')
        {
            output.Append(' ');
        }
    }

    private static void SkipBlockComment(ReadOnlySpan<char> input, ref int index)
    {
        index += 2;
        var depth = 1;
        while (index < input.Length && depth > 0)
        {
            var remaining = input[index..];
            if (remaining.StartsWith("/*", StringComparison.Ordinal))
            {
                depth++;
                index += 2;
            }
            else if (remaining.StartsWith("*/", StringComparison.Ordinal))
            {
                depth--;
                index += 2;
            }
            else
            {
                index++;
            }
        }
    }

    private static bool SkipQuoted(ReadOnlySpan<char> input, ref int index, char end)
    {
        index++;
        while (index < input.Length)
        {
            var ch = input[index++];
            if (ch == '\\')
            {
                // 各数据库对反斜线转义的解释不同，遇到歧义时隐藏命令。
                return false;
            }

            if (ch != end)
            {
                continue;
            }

            if (index == input.Length || input[index] != end)
            {
                return true;
            }

            index++;
        }

        return false;
    }

    public void Dispose()
    {
        lock (_subscriptionsLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _activities.Dispose();
        _allListeners.Dispose();
        Memory.Dispose();

        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
    }

    private static string L(IStringLocalizer? localizer, string key) =>
        localizer is not null && localizer[key] is { ResourceNotFound: false } found ? found.Value : key;

    private sealed class Observer<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnNext(T value) => onNext(value);

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }
    }
}
