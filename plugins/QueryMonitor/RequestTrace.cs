using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using NetPress.Shells;

namespace NetPress.Plugins.QueryMonitor;

internal sealed record MonitorEvent(string Category, string Label, string Component, string Caller,
    double StartMs, double DurationMs, bool Failed, string? Detail, string? SqlKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SqlSource);

internal record RequestSummary(string Id, string Method, string Path, int Status, double ElapsedMs,
    int QueryCount, double QueryMs, DateTimeOffset StartedAt, int Dropped);

internal sealed record RequestMemory(long ManagedHeapStartBytes, long ManagedHeapEndBytes,
    long ManagedHeapPeakBytes, long ManagedAllocatedBytes, int SampleCount);

internal sealed record RequestReport([property: JsonIgnore] RequestSummary Summary, MonitorEvent[] Events,
    Dictionary<string, string> Environment, RequestMemory Memory)
    : RequestSummary(Summary.Id, Summary.Method, Summary.Path, Summary.Status, Summary.ElapsedMs,
        Summary.QueryCount, Summary.QueryMs, Summary.StartedAt, Summary.Dropped);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RequestSummary[]))]
[JsonSerializable(typeof(RequestReport))]
[JsonSerializable(typeof(MonitorSessionStatus))]
internal sealed partial class MonitorJsonContext : JsonSerializerContext;

internal sealed class RequestTrace(MonitorCollector owner, long userId, string? session, HttpRequest request,
    ShellDescriptor shell, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private readonly List<MonitorEvent> _events = [];
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly byte[] _fingerprintKey = RandomNumberGenerator.GetBytes(32);
    private readonly Dictionary<Guid, (string Component, string Caller)> _callers = [];
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly long _allocationAtStart = GC.GetTotalAllocatedBytes();
    private readonly long _heapAtStart = GC.GetTotalMemory(forceFullCollection: false);
    private readonly string _method = request.Method;
    private readonly string _path = Clip(request.Path.Value ?? "/", 240);
    private readonly Dictionary<string, string> _environment = new(StringComparer.Ordinal)
    {
        ["Runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        ["NetPress SDK"] = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "",
        ["Theme"] = shell.Theme ?? "",
        ["HTTP"] = request.Protocol,
        ["Plugins"] = string.Join(", ", shell.Plugins.Take(64).Select(static plugin => plugin.ToString())),
        ["Shell"] = shell.Version.ToString(CultureInfo.InvariantCulture),
    };
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private double? _finishedMs;
    private int _status;
    private int _queryCount;
    private double _queryMs;
    private int _dropped;
    private long _heapPeak;
    private int _sampleCount = 1;
    private RequestMemory? _memory;

    internal Task Completion => _completion.Task;
    internal MonitorCollector Owner { get; } = owner;
    internal long UserId { get; } = userId;
    internal string? Session { get; } = session;
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal DateTimeOffset StartedAt { get; } = clock.GetUtcNow();

    internal void Add(string category, string label, string component, string caller, double durationMs,
        bool failed = false, string? detail = null, string? sqlKey = null, double offsetMs = 0, string? sqlSource = null)
    {
        lock (_gate)
        {
            if (_finishedMs.HasValue)
                return;

            if (category == "sql")
            {
                _queryCount++;
                _queryMs += durationMs;
            }
            var count = _counts.GetValueOrDefault(category);
            if (count >= 256 || _events.Count >= 1024)
            {
                _dropped++;
                return;
            }

            _counts[category] = count + 1;
            _events.Add(new MonitorEvent(category, Clip(label, 256), Clip(component, 200), Clip(caller, 200),
                Math.Max(0, Stopwatch.GetElapsedTime(_start).TotalMilliseconds - durationMs - offsetMs), durationMs,
                failed, detail is null ? null : Clip(detail, 2048), sqlKey, sqlSource));
        }
    }

    internal bool NeedsCaller
    {
        get
        {
            lock (_gate)
                return !_finishedMs.HasValue && _queryCount < 256 && _callers.Count < 256;
        }
    }

    internal void RememberCaller(Guid id, (string Component, string Caller)? caller)
    {
        if (caller is { } value)
        {
            lock (_gate)
            {
                if (_callers.Count < 256)
                    _callers[id] = value;
            }
        }
    }

    internal (string Component, string Caller)? TakeCaller(Guid id)
    {
        lock (_gate)
            return _callers.Remove(id, out var caller) ? caller : null;
    }

    internal string? Fingerprint(string sql) => sql.Length is > 0 and <= 65536
        ? Convert.ToHexString(HMACSHA256.HashData(_fingerprintKey, Encoding.UTF8.GetBytes(sql)).AsSpan(0, 16))
        : null;

    internal void SetDatabase(string? provider)
    {
        if (provider is null)
            return;
        lock (_gate)
            _environment.TryAdd("Database", provider);
    }

    internal void ResponseStarting(int status, string language)
    {
        lock (_gate)
        {
            _status = status;
            _environment["Language"] = language;
        }
    }

    internal void Finish()
    {
        lock (_gate)
        {
            if (!_finishedMs.HasValue)
            {
                _finishedMs = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
                var heapAtEnd = GC.GetTotalMemory(forceFullCollection: false);
                _memory = new RequestMemory(_heapAtStart, heapAtEnd,
                    Math.Max(_heapPeak, Math.Max(_heapAtStart, heapAtEnd)),
                    Math.Max(0, GC.GetTotalAllocatedBytes() - _allocationAtStart), _sampleCount + 1);
            }
        }
        _completion.TrySetResult();
    }

    internal void ObserveManagedHeap(long bytes)
    {
        lock (_gate)
        {
            if (!_finishedMs.HasValue)
            {
                _heapPeak = Math.Max(_heapPeak, bytes);
                _sampleCount++;
            }
        }
    }

    internal RequestSummary Summary()
    {
        lock (_gate)
        {
            return new RequestSummary(Id, _method, _path, _status, _finishedMs ?? Stopwatch.GetElapsedTime(_start).TotalMilliseconds,
                _queryCount, _queryMs, StartedAt, _dropped);
        }
    }

    internal RequestReport Report()
    {
        lock (_gate)
        {
            return new RequestReport(Summary(), [.. _events.OrderBy(static e => e.StartMs)],
                new(_environment, StringComparer.Ordinal), _memory!);
        }
    }

    private static string Clip(string text, int length) => text.Length > length ? text[..length] : text;
}

/// <summary>报告只在当前 Shell 的内存中保留十分钟，所有者与调试会话同时匹配才允许读取。</summary>
internal sealed class RequestHistory : IDisposable
{
    private readonly Lock _gate = new();
    private readonly LinkedList<RequestTrace> _requests = [];
    private readonly TimeProvider _clock;
    private readonly ITimer _cleanup;

    public RequestHistory(TimeProvider clock)
    {
        _clock = clock;
        // 后台清理定时器不应捕获首次监控请求的 ExecutionContext。
        using var flow = ExecutionContext.IsFlowSuppressed() ? default : ExecutionContext.SuppressFlow();
        _cleanup = clock.CreateTimer(static target => ((RequestHistory)target!).Prune(), this,
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    internal void Publish(RequestTrace trace)
    {
        lock (_gate)
        {
            _requests.AddFirst(trace);
            while (_requests.Count > 32)
                _requests.RemoveLast();
        }
    }

    internal RequestSummary[] List(long userId)
    {
        lock (_gate)
            return [.. _requests.Where(r => r.UserId == userId && r.Completion.IsCompleted && IsFresh(r)).Select(static r => r.Summary())];
    }

    internal async ValueTask<RequestReport?> FindAsync(string id, long userId, string? session, CancellationToken cancellationToken)
    {
        RequestTrace? trace;
        lock (_gate)
        {
            trace = _requests.FirstOrDefault(r => r.Id == id && r.UserId == userId &&
                (session is null || r.Session == session) && IsFresh(r));
        }

        if (trace is null)
            return null;

        // 浏览器收到响应后即可读取 ID，完成回调可能仍在收尾；限制等待窗口，避免流式响应长期占满工作线程。
        var remaining = trace.StartedAt.AddMinutes(10) - _clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
            return null;
        var wait = remaining > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : remaining;
        try
        {
            await trace.Completion.WaitAsync(wait, _clock, cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
        return IsFresh(trace) ? trace.Report() : null;
    }

    private bool IsFresh(RequestTrace r) => _clock.GetUtcNow() - r.StartedAt < TimeSpan.FromMinutes(10);

    private void Prune()
    {
        lock (_gate)
        {
            for (var node = _requests.First; node is not null;)
            {
                var next = node.Next;
                if (!IsFresh(node.Value))
                    _requests.Remove(node);
                node = next;
            }
        }
    }

    public void Dispose() => _cleanup.Dispose();
}
