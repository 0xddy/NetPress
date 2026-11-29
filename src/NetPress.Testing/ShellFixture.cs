using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NetPress.Kernel;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;

namespace NetPress.Testing;

/// <summary>
/// 内存站点夹具：一行代码起一个带指定插件的站点（宿主容器 + Shell 管理器 + 内存站点描述存储），
/// 不碰数据库、不开 Kestrel。插件以类型给出，可以是测试程序集里的类。
/// </summary>
public sealed partial class ShellFixture : IAsyncDisposable
{
    /// <summary>可控时钟，初始为 2026-01-01T00:00:00Z。</summary>
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    /// <summary>起一个只有内核的站点（没有数据库与子系统，测内核与钩子用）：给出的插件全部可用并全部启用。要测内容、渲染、API 用带 <see cref="TestSiteOptions"/> 的重载。</summary>
    /// <param name="plugins">插件入口类（可带显式清单与来源）。</param>
    /// <param name="configure">调整内核：Shell 选项、管线、核心服务。</param>
    /// <param name="hostServices">往宿主容器里加服务（日志提供者、要转发的单例）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>站点。</returns>
    public async Task<TestSite> CreateSiteAsync(
        IReadOnlyList<TypePluginSource.Entry>? plugins = null,
        Action<KernelBuilder>? configure = null,
        Action<IServiceCollection>? hostServices = null,
        CancellationToken cancellationToken = default)
    {
        var entries = new List<TypePluginSource.Entry>(plugins ?? []);
        var source = new TypePluginSource(entries);
        var store = new InMemoryShellDescriptorStore();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostApplicationLifetime, ApplicationLifetime>();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<IShellDescriptorStore>(store);
        services.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = Environments.Development, ApplicationName = "NetPress.Testing", ContentRootPath = AppContext.BaseDirectory, ContentRootFileProvider = new PhysicalFileProvider(AppContext.BaseDirectory) });
        hostServices?.Invoke(services);
        services.AddNetPressKernel(configure: kernel =>
        {
            kernel.AddPluginSource(source);
            kernel.ConfigurePlugins(static options => options.WatchDevPaths = false);
            configure?.Invoke(kernel);
        });

        var host = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        try
        {
            var site = new TestSite(host, source, store);
            await site.ShellHost.BootAsync(site.DescriptorFor(entries, version: 1), cancellationToken);
            return site;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>夹具起的一个站点。</summary>
public sealed partial class TestSite : IAsyncDisposable
{
    private readonly ServiceProvider _host;
    private readonly TypePluginSource _source;

    internal TestSite(ServiceProvider host, TypePluginSource source, InMemoryShellDescriptorStore store)
    {
        _host = host;
        _source = source;
        Store = store;
        ShellHost = host.GetRequiredService<ShellHost>();
        Catalog = host.GetRequiredService<IPluginCatalog>();
        (host.GetService<IHostApplicationLifetime>() as ApplicationLifetime)?.NotifyStarted();
    }

    /// <summary>宿主容器。</summary>
    public IServiceProvider HostServices => _host;

    /// <summary>Shell 管理器。</summary>
    public ShellHost ShellHost { get; }

    /// <summary>插件目录。</summary>
    public IPluginCatalog Catalog { get; }

    /// <summary>内存站点描述存储。</summary>
    public InMemoryShellDescriptorStore Store { get; }

    /// <summary>当前 Shell。</summary>
    public ShellContext Shell => ShellHost.Current;

    /// <summary>为一组插件生成站点描述；不在目录里的类型会先加进去。</summary>
    /// <param name="plugins">插件。</param>
    /// <param name="version">描述版本号；缺省为当前版本 + 1。</param>
    /// <returns>描述。</returns>
    public ShellDescriptor DescriptorFor(IReadOnlyList<TypePluginSource.Entry> plugins, long? version = null)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var refs = new List<PluginRef>(plugins.Count);
        foreach (var entry in plugins.ToArray())
        {
            // 同一类型以最新给出的条目为准（显式清单、来源可能变了）
            var existing = _source.Entries.FirstOrDefault(e => e.Type == entry.Type);
            if (existing is not null)
            {
                _source.Entries.Remove(existing);
            }

            _source.Entries.Add(entry);

            var descriptor = TypePluginSource.Describe(entry);
            refs.Add(new PluginRef(descriptor.Id, descriptor.Version));
        }

        return new ShellDescriptor
        {
            Version = version ?? (ShellHost.IsReady ? ShellHost.Current.Descriptor.Version + 1 : 1),
            Plugins = refs,
            Theme = _host.GetRequiredService<IOptions<ShellOptions>>().Value.DefaultTheme,
        };
    }

    /// <summary>用另一组插件重建并切换。</summary>
    /// <param name="plugins">插件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<ShellReloadResult> ReloadAsync(IReadOnlyList<TypePluginSource.Entry> plugins, CancellationToken cancellationToken = default) =>
        ShellHost.ReloadAsync(DescriptorFor(plugins), cancellationToken);

    /// <summary>从当前 Shell 创建一个作用域（相当于一个请求）。</summary>
    /// <returns>作用域。</returns>
    public AsyncServiceScope CreateScope() => Shell.CreateScope();

    /// <summary>把一个请求送进 Shell 中间件（宿主端点未匹配 → 进入当前 Shell 的管线）。</summary>
    /// <param name="path">路径，可带查询串。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态码与响应正文。</returns>
    public Task<TestResponse> SendAsync(string path, CancellationToken cancellationToken = default) => SendAsync(path, null, cancellationToken);

    /// <summary>以某个身份把一个请求送进 Shell 中间件；宿主里有 <see cref="IHttpContextAccessor"/> 时同时设好它。</summary>
    /// <param name="path">路径，可带查询串。</param>
    /// <param name="user">请求身份；<see langword="null"/> 为匿名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态码与响应正文。</returns>
    public Task<TestResponse> SendAsync(string path, System.Security.Claims.ClaimsPrincipal? user, CancellationToken cancellationToken = default) =>
        SendAsync(new TestRequest(path) { User = user }, cancellationToken);

    /// <summary>把一个完整的请求（方法、正文、头、身份）送进 Shell 中间件；宿主里有 <see cref="IHttpContextAccessor"/> 时同时设好它。</summary>
    /// <param name="request">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态码、响应正文与响应头。</returns>
    public async Task<TestResponse> SendAsync(TestRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.Path;
        using var requestAborted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var context = new DefaultHttpContext { RequestServices = _host, RequestAborted = requestAborted.Token };
        var responseFeature = new TestResponseFeature();
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(responseFeature);
        if (request.User is not null)
        {
            context.User = request.User;
        }

        var accessor = _host.GetService<IHttpContextAccessor>();
        accessor?.HttpContext = context;

        context.Request.Method = request.Method;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        var question = path.IndexOf('?', StringComparison.Ordinal);
        context.Request.Path = question < 0 ? path : path[..question];
        context.Request.QueryString = question < 0 ? QueryString.Empty : new QueryString(path[question..]);
        foreach (var (name, value) in request.Headers)
        {
            context.Request.Headers[name] = value;
        }

        var requestBody = request.RawBody ?? (request.Body is { } text ? System.Text.Encoding.UTF8.GetBytes(text) : null);
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new BodyDetection(requestBody is not null));
        if (requestBody is not null)
        {
            context.Request.Body = new MemoryStream(requestBody);
            context.Request.ContentLength = requestBody.Length;
            context.Request.ContentType = request.ContentType;
        }

        using var body = new MemoryStream();
        context.Response.Body = body;
        var middleware = new ShellMiddleware(static http =>
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }, ShellHost);
        try
        {
            await middleware.InvokeAsync(context);
            await responseFeature.FireOnStartingAsync();
        }
        finally
        {
            try
            {
                await responseFeature.FireOnCompletedAsync();
            }
            finally
            {
                accessor?.HttpContext = null;
            }
        }

        return new TestResponse(context.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()), context.Response.Headers);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var lifetime = _host.GetService<IHostApplicationLifetime>();
        lifetime?.StopApplication();
        _scope?.Dispose();
        await _host.DisposeAsync();
        (lifetime as ApplicationLifetime)?.NotifyStopped();
        DisposeStack();
    }

    /// <summary>最小 API 按这个特性判断请求有没有正文（Kestrel 会提供，内存里的请求要自己给）。</summary>
    private sealed class BodyDetection(bool canHaveBody) : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }

    /// <summary>补齐内存请求的 OnStarting / OnCompleted 生命周期（按 LIFO 顺序触发，与 Kestrel 一致）。</summary>
    private sealed class TestResponseFeature : Microsoft.AspNetCore.Http.Features.HttpResponseFeature
    {
        private Stack<(Func<object, Task> Callback, object State)>? _starting;
        private Stack<(Func<object, Task> Callback, object State)>? _completed;
        private bool _started;

        public override bool HasStarted => _started;

        public override void OnStarting(Func<object, Task> callback, object state)
        {
            ArgumentNullException.ThrowIfNull(callback);
            if (_started)
            {
                throw new InvalidOperationException("Response has already started.");
            }

            (_starting ??= new()).Push((callback, state));
        }

        public override void OnCompleted(Func<object, Task> callback, object state)
        {
            ArgumentNullException.ThrowIfNull(callback);
            (_completed ??= new()).Push((callback, state));
        }

        public async Task FireOnStartingAsync()
        {
            if (_started)
            {
                return;
            }

            while (_starting is { Count: > 0 })
            {
                var (callback, state) = _starting.Pop();
                await callback(state);
            }

            _started = true;
        }

        public async Task FireOnCompletedAsync()
        {
            while (_completed is { Count: > 0 })
            {
                var (callback, state) = _completed.Pop();
                await callback(state);
            }
        }
    }
}

/// <summary>一次测试请求。</summary>
/// <param name="Path">路径，可带查询串。</param>
public sealed record TestRequest(string Path)
{
    /// <summary>方法。</summary>
    public string Method { get; init; } = "GET";

    /// <summary>身份；<see langword="null"/> 为匿名。</summary>
    public System.Security.Claims.ClaimsPrincipal? User { get; init; }

    /// <summary>文本正文。</summary>
    public string? Body { get; init; }

    /// <summary>二进制正文（优先于 <see cref="Body"/>）。</summary>
    public byte[]? RawBody { get; init; }

    /// <summary>正文类型。</summary>
    public string ContentType { get; init; } = "application/json";

    /// <summary>请求头。</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>一次测试请求的结果。</summary>
/// <param name="StatusCode">状态码。</param>
/// <param name="Body">正文。</param>
/// <param name="Headers">响应头。</param>
public sealed record TestResponse(int StatusCode, string Body, IHeaderDictionary Headers);

/// <summary>内存里的站点描述存储，语义与数据库实现相同（版本号必须连续）。</summary>
public sealed class InMemoryShellDescriptorStore : IShellDescriptorStore
{
    private readonly Lock _lock = new();
    private ShellDescriptor? _current;

    /// <summary>当前描述。</summary>
    public ShellDescriptor? Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <inheritdoc />
    public Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

    /// <inheritdoc />
    public Task<long?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current?.Version);

    /// <inheritdoc />
    public Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        lock (_lock)
        {
            var current = _current?.Version;
            if (descriptor.Version != (current ?? 0) + 1)
            {
                throw new ShellDescriptorConflictException(descriptor.Version - 1, current);
            }

            _current = descriptor;
        }

        return Task.CompletedTask;
    }
}

/// <summary>测试里常用的日志辅助。</summary>
public static class TestLogging
{
    /// <summary>把日志收进内存列表，断言用。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="sink">收集器。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddLogSink(this IServiceCollection services, LogSink sink)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(sink);
        return services.AddLogging(logging => logging.AddProvider(sink));
    }
}

/// <summary>内存日志收集器。</summary>
public sealed class LogSink : ILoggerProvider
{
    private readonly List<LogEntry> _entries = [];
    private readonly Lock _lock = new();

    /// <summary>收到的日志。</summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new SinkLogger(this, categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private void Add(LogEntry entry)
    {
        lock (_lock)
        {
            _entries.Add(entry);
        }
    }

    private sealed class SinkLogger(LogSink sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Add(new LogEntry(category, logLevel, formatter(state, exception), exception));
    }
}

/// <summary>一条日志。</summary>
/// <param name="Category">类别。</param>
/// <param name="Level">级别。</param>
/// <param name="Message">消息。</param>
/// <param name="Exception">异常。</param>
public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);
