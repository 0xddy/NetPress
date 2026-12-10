using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Shells;

/// <summary>一次重建的结果。不暴露旧 Shell：任何拿着旧 Shell 引用的地方都会让它回收不掉。</summary>
public sealed record ShellReloadResult
{
    private ShellReloadResult()
    {
    }

    /// <summary>是否成功切换（含预期已变更而安全跳过的情况；真正完成切换可用 <see cref="Skipped"/> 区分）。</summary>
    public bool Succeeded => Error is null;

    /// <summary>本次是否因当前运行时已更换或处于安全模式而按条件跳过。</summary>
    public bool Skipped { get; private init; }

    /// <summary>新 Shell；失败时为 <see langword="null"/>。</summary>
    public ShellContext? Shell { get; private init; }

    /// <summary>构建失败的原因；成功时为 <see langword="null"/>。</summary>
    public ShellBuildException? Error { get; private init; }

    /// <summary>构建耗时（切换耗时实际上就是它）。</summary>
    public TimeSpan Build { get; private init; }

    /// <summary>交换耗时。</summary>
    public TimeSpan Exchange { get; private init; }

    /// <summary>旧 Shell 的下线任务；首次构建或失败时为 <see langword="null"/>。</summary>
    public Task<ShellRetireReport>? Retirement { get; private init; }

    internal static ShellReloadResult Success(ShellContext shell, TimeSpan build, TimeSpan exchange, Task<ShellRetireReport>? retirement) =>
        new() { Shell = shell, Build = build, Exchange = exchange, Retirement = retirement };

    internal static ShellReloadResult SkippedResult(ShellContext? shell) =>
        new() { Shell = shell, Skipped = true };

    internal static ShellReloadResult Failed(ShellBuildException error, TimeSpan build) =>
        new() { Error = error, Build = build };
}

/// <summary>安全模式的情况：原本的描述与构建失败的原因。</summary>
/// <param name="Requested">启动时想用的描述。</param>
/// <param name="Error">它为什么构建失败。</param>
public sealed record SafeModeInfo(ShellDescriptor Requested, ShellBuildException Error);

/// <summary>Shell 切换事件的参数。</summary>
/// <param name="Shell">新的当前 Shell。</param>
public sealed class ShellChangedEventArgs(ShellContext Shell) : EventArgs
{
    /// <summary>新的当前 Shell。</summary>
    public ShellContext Shell { get; } = Shell;
}

/// <summary>Shell 管理器的诊断快照。</summary>
/// <param name="Version">当前描述版本。</param>
/// <param name="IsSafeMode">是否安全模式。</param>
/// <param name="Report">当前 Shell 的构建报告。</param>
/// <param name="RetiredAlive">已下线但尚未被回收的旧 Shell 数。</param>
/// <param name="Loader">插件加载器的诊断。</param>
public sealed record ShellHostDiagnostics(long Version, bool IsSafeMode, ShellBuildReport Report, int RetiredAlive, PluginLoaderDiagnostics Loader)
{
    /// <summary>下线完成并经过宽限期和两轮完整 GC 后仍存活的旧 Shell 数；表示需要排查，不等同于已确认泄漏。</summary>
    public int RetiredLingering { get; init; }
}

/// <summary>
/// 宿主级 Shell 管理器：持有当前 Shell，串行化重建，原子切换，旧 Shell 后台回收。
/// 构建失败时旧 Shell 继续服务；启动时失败则退回安全模式（仅内置模块 + 默认主题）。
/// </summary>
public sealed class ShellHost : IAsyncDisposable
{
    private readonly IShellContextBuilder _builder;
    private readonly IPluginCatalog _catalog;
    private readonly PluginLoader _loader;
    private readonly IOptions<ShellOptions> _options;
    private readonly ILogger<ShellHost> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _reload = new(1, 1);
    private readonly List<RetiredShell> _retired = [];
    private readonly List<Task> _retirements = [];
    private readonly IPluginStateStore _states;
    private readonly object _previewGate = new();
    private readonly Dictionary<PreviewKey, TaskCompletionSource<ShellContext>> _previews = new();
    private ShellContext? _current;
    private int _disposed;

    /// <summary>创建管理器。</summary>
    /// <param name="builder">Shell 构建器。</param>
    /// <param name="catalog">插件目录。</param>
    /// <param name="loader">插件加载器。</param>
    /// <param name="options">选项。</param>
    /// <param name="logger">日志。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="states">插件激活状态存储；空为内存实现（测试）。</param>
    public ShellHost(IShellContextBuilder builder, IPluginCatalog catalog, PluginLoader loader, IOptions<ShellOptions> options, ILogger<ShellHost> logger, TimeProvider timeProvider, IPluginStateStore? states = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _states = states ?? new MemoryPluginStateStore();
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _builder = builder;
        _catalog = catalog;
        _loader = loader;
        _options = options;
        _logger = logger;
        _time = timeProvider;
    }

    /// <summary>当前 Shell 被替换后触发。</summary>
    public event EventHandler<ShellChangedEventArgs>? Changed;

    /// <summary>是否已有当前 Shell。</summary>
    public bool IsReady => Volatile.Read(ref _current) is not null;

    /// <summary>当前 Shell。</summary>
    /// <exception cref="ShellNotReadyException">尚未就绪。</exception>
    public ShellContext Current => Volatile.Read(ref _current) ?? throw new ShellNotReadyException();

    /// <summary>安全模式的情况；正常时为 <see langword="null"/>。</summary>
    public SafeModeInfo? SafeMode { get; private set; }

    /// <summary>给 <see cref="ShellSwitch"/> 记日志用。</summary>
    internal ILogger Logger => _logger;

    /// <summary>取当前 Shell 并进入（请求计数 +1）；撞上正在下线的 Shell 就重取。调用方用完必须 <see cref="ShellContext.Exit"/>。</summary>
    /// <returns>已进入的 Shell。</returns>
    /// <exception cref="ShellNotReadyException">尚未就绪。</exception>
    public ShellContext Enter()
    {
        while (true)
        {
            var shell = Current;
            if (shell.TryEnter())
            {
                return shell;
            }
        }
    }

    /// <summary>默认描述：目录里默认启用的内置模块与默认主题。没有站点描述（尚未安装）和安全模式时用。</summary>
    /// <param name="version">描述版本号。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>描述。</returns>
    public async Task<ShellDescriptor> CreateDefaultDescriptorAsync(long version = 0, CancellationToken cancellationToken = default)
    {
        await _catalog.RefreshAsync(cancellationToken);
        return new ShellDescriptor
        {
            Version = version,
            Plugins = [.. _catalog.Plugins.Where(static p => p.IsBuiltIn && p.EnabledByDefault).GroupBy(static p => p.Id, StringComparer.Ordinal).Select(static g => new PluginRef(g.Key, g.First().Version)).OrderBy(static r => r.Id, StringComparer.Ordinal)],
            Theme = _options.Value.DefaultTheme,
        };
    }

    /// <summary>
    /// 启动：用给定描述构建；失败则记录原因并用安全模式描述再试；仍失败就抛出，进程不能启动。
    /// </summary>
    /// <param name="descriptor">站点描述。</param>
    /// <param name="cancellationToken">取消构建；新 Shell 生效后仍完成激活、生命周期记录和旧 Shell 回收。</param>
    /// <returns>最终生效的重建结果。</returns>
    /// <exception cref="ShellNotReadyException">安全模式也构建失败。</exception>
    public async Task<ShellReloadResult> BootAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var result = await ReloadCoreAsync(descriptor, null, cancellationToken);
        if (result.Succeeded)
        {
            return result;
        }

        var safe = await CreateDefaultDescriptorAsync(descriptor.Version, cancellationToken);
        ShellLog.EnteringSafeMode(_logger, result.Error!.Step, result.Error.PluginId ?? "-", result.Error.Message);
        var fallback = await ReloadCoreAsync(safe, new SafeModeInfo(descriptor, result.Error), cancellationToken);
        return fallback.Succeeded ? fallback : throw new ShellNotReadyException($"安全模式也无法构建 Shell：{fallback.Error!.Message}", fallback.Error);
    }

    /// <summary>用新描述重建并切换。构建失败时旧 Shell 继续服务，错误带着插件 ID 返回。</summary>
    /// <param name="next">新描述。</param>
    /// <param name="cancellationToken">取消构建；新 Shell 生效后仍完成激活、生命周期记录和旧 Shell 回收。</param>
    /// <returns>结果。</returns>
    public Task<ShellReloadResult> ReloadAsync(ShellDescriptor next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(next);
        return ReloadCoreAsync(next, null, cancellationToken);
    }

    /// <summary>候选构建成功后先保存描述（及可选原子插件更新状态），再发布运行时；保存失败时释放候选并保留当前 Shell。</summary>
    internal Task<ShellReloadResult> ReloadAsync(
        ShellDescriptor next,
        IShellDescriptorStore? store,
        CancellationToken cancellationToken,
        PluginUpdateStateMutation? updateMutation = null,
        IReadOnlyDictionary<string, PluginOrigin>? preferredOrigins = null) =>
        ReloadCoreAsync(next, null, cancellationToken, store, onlyNewer: false, updateMutation: updateMutation, preferredOrigins: preferredOrigins);

    /// <summary>只接收更大的已持久化版本；在重建锁内判断，避免轮询或冲突恢复覆盖较新的运行时。</summary>
    internal Task<ShellReloadResult> RefreshAsync(ShellDescriptor next, CancellationToken cancellationToken) =>
        ReloadCoreAsync(next, null, cancellationToken, onlyNewer: true);

    /// <summary>仅当当前仍运行预期的非安全模式 <see cref="ShellContext"/> 时才按其描述原地重建，避免轮询或文件监视回退新切换的 Shell 或逃逸安全模式。</summary>
    internal Task<ShellReloadResult> ReloadIfCurrentAsync(ShellContext expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return ReloadCoreAsync(expected.Descriptor, null, cancellationToken, expectedCurrent: expected);
    }

    /// <summary>停机：当前 Shell 与正在排空的旧 Shell 全部下线并释放。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        await _reload.WaitAsync(cancellationToken);
        Task[] pending;
        try
        {
            var old = ExchangeCurrent(null, out var previews);
            RetirePreviews(previews);
            if (old is not null)
            {
                await RetireAsync(old);
            }

            lock (_retired)
            {
                _retirements.RemoveAll(static t => t.IsCompleted);
                pending = [.. _retirements];
            }
        }
        finally
        {
            _reload.Release();
        }

        if (pending.Length > 0)
        {
            await Task.WhenAll(pending);
        }
    }

    /// <summary>
    /// 取（没有就构建）某个候选主题的预览 Shell：站点描述同当前、只换主题；构建但不激活（不启动后台服务）；按「站点描述版本 + 主题」缓存，
    /// 当前 Shell 重建或关闭时一并下线。构建失败抛 <see cref="ShellBuildException"/>，下次再试。
    /// </summary>
    /// <param name="themeId">候选主题。</param>
    /// <param name="cancellationToken">取消令牌（只取消等待，不取消构建）。</param>
    /// <returns>预览 Shell。</returns>
    public Task<ShellContext> GetPreviewAsync(string themeId, CancellationToken cancellationToken = default) =>
        GetPreviewAsync(themeId, [], cancellationToken);

    /// <summary>在 <see cref="Microsoft.AspNetCore.Http.HttpContext.Items"/> 中传递本次预览请求是否新建或等待了预览 Shell 构建。</summary>
    public const string PreviewBuiltOrAwaitedItemKey = "NetPress.ShellHost.PreviewBuiltOrAwaited";

    /// <summary>
    /// 同 <see cref="GetPreviewAsync(string, CancellationToken)"/>，但预览描述里再加上几个插件（主题要求而当前没启用的，见 <see cref="ThemeRequirementResolver"/>）：
    /// 同 ID 已在描述里的换成给的版本。缓存键带上这些插件，加不加、加哪些各是一个预览 Shell。
    /// </summary>
    /// <param name="themeId">候选主题。</param>
    /// <param name="extraPlugins">预览时一并启用的插件。</param>
    /// <param name="cancellationToken">取消令牌（只取消等待，不取消构建）。</param>
    /// <returns>预览 Shell。</returns>
    public async Task<ShellContext> GetPreviewAsync(string themeId, IReadOnlyList<PluginRef> extraPlugins, CancellationToken cancellationToken = default) =>
        (await GetPreviewWithStatusAsync(themeId, extraPlugins, cancellationToken)).Shell;

    /// <summary>
    /// 获取或构建预览 Shell，并返回本次请求是否新建了构建或等待了在途构建（已完成的缓存命中返回 <see langword="false"/>）。
    /// </summary>
    /// <param name="themeId">候选主题。</param>
    /// <param name="extraPlugins">预览时一并启用的插件。</param>
    /// <param name="cancellationToken">取消令牌（只取消等待，不取消构建）。</param>
    /// <returns>预览 Shell 及是否发生或等待了构建。</returns>
    public async Task<(ShellContext Shell, bool BuiltOrAwaited)> GetPreviewWithStatusAsync(string themeId, IReadOnlyList<PluginRef> extraPlugins, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(extraPlugins);
        var extras = extraPlugins.GroupBy(static p => p.Id, StringComparer.Ordinal).Select(static g => g.Last()).OrderBy(static p => p.Id, StringComparer.Ordinal).ToList();
        PreviewKey key;
        TaskCompletionSource<ShellContext> entry;
        ShellDescriptor? descriptor = null;
        bool builtOrAwaited;
        lock (_previewGate)
        {
            var current = Current;
            if (current.IsSafeMode)
            {
                throw new ShellBuildException(ShellBuildStep.Theme, themeId, "安全模式下无法启动主题预览。");
            }

            key = new PreviewKey(current.Descriptor.Version, themeId, string.Join(",", extras.Select(static p => $"{p.Id}@{p.Version.ToNormalizedString()}")));
            if (!_previews.TryGetValue(key, out entry!))
            {
                // 先登记完成信号，再在锁外构建；清理方即使遇到尚未开始的构建也能接管回收。
                entry = new TaskCompletionSource<ShellContext>(TaskCreationOptions.RunContinuationsAsynchronously);
                _previews.Add(key, entry);
                var plugins = current.Descriptor.Plugins.Where(p => !extras.Any(e => e.Id == p.Id)).Concat(extras).ToList();
                descriptor = current.Descriptor with { Theme = themeId, Plugins = plugins };
                builtOrAwaited = true;
            }
            else
            {
                builtOrAwaited = !entry.Task.IsCompletedSuccessfully;
            }
        }

        if (descriptor is not null)
        {
            _ = BuildPreviewAsync(key, descriptor, themeId, entry);
        }

        return (await entry.Task.WaitAsync(cancellationToken), builtOrAwaited);
    }

    /// <summary>当前有几个预览 Shell（含正在构建的）。</summary>
    public int PreviewCount
    {
        get
        {
            lock (_previewGate)
            {
                return _previews.Count;
            }
        }
    }

    /// <summary>
    /// 下线某个主题的全部预览 Shell（不同描述版本、不同附加插件的都算）：未启用的主题被更新、替换或删除后调用，下次预览按新文件重建。
    /// 只按预览描述里的主题 ID 匹配；以它为父主题的子主题的预览要调用方逐个丢。当前 Shell 重建时全部预览本来就会下线。
    /// </summary>
    /// <param name="themeId">主题 ID。</param>
    /// <returns>丢掉了几个。</returns>
    public int DropPreviews(string themeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        KeyValuePair<PreviewKey, TaskCompletionSource<ShellContext>>[] entries;
        lock (_previewGate)
        {
            entries = [.. _previews.Where(e => string.Equals(e.Key.ThemeId, themeId, StringComparison.Ordinal))];
            foreach (var entry in entries)
            {
                _previews.Remove(entry.Key);
            }
        }

        foreach (var entry in entries)
        {
            _ = RetirePreviewAsync(entry.Value.Task);
        }

        if (entries.Length > 0)
        {
            ShellLog.ThemePreviewsDropped(_logger, themeId, entries.Length);
        }

        return entries.Length;
    }

    private async Task BuildPreviewAsync(PreviewKey key, ShellDescriptor descriptor, string themeId, TaskCompletionSource<ShellContext> completion)
    {
        try
        {
            var started = Stopwatch.GetTimestamp();
            var shell = await _builder.BuildPreviewAsync(descriptor, CancellationToken.None);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            ShellLog.PreviewBuilt(_logger, themeId, descriptor.Version, elapsed);
            completion.SetResult(shell);
        }
        catch (Exception ex)
        {
            lock (_previewGate)
            {
                if (_previews.TryGetValue(key, out var cached) && ReferenceEquals(cached, completion))
                {
                    _previews.Remove(key);
                }
            }

            completion.SetException(ex);
        }
    }

    /// <summary>切换当前 Shell 与摘除旧预览使用同一边界，不能在清理之后登记旧描述的预览。</summary>
    private ShellContext? ExchangeCurrent(ShellContext? next, out Task<ShellContext>[] previews)
    {
        lock (_previewGate)
        {
            var old = Interlocked.Exchange(ref _current, next);
            previews = [.. _previews.Values.Select(static entry => entry.Task)];
            _previews.Clear();
            return old;
        }
    }

    private void RetirePreviews(Task<ShellContext>[] previews)
    {
        foreach (var preview in previews)
        {
            _ = RetirePreviewAsync(preview);
        }

        if (previews.Length > 0)
        {
            ShellLog.PreviewsDropped(_logger, previews.Length);
        }
    }

    private async Task RetirePreviewAsync(Task<ShellContext> building)
    {
        ShellContext shell;
        try
        {
            shell = await building;
        }
        catch (Exception)
        {
            return;   // 构建失败的没有实例可释放；异常由等待预览的调用方接收。
        }

        await RetireAsync(shell);
    }

    /// <summary>诊断快照。</summary>
    /// <returns>快照。</returns>
    /// <exception cref="ShellNotReadyException">尚未就绪。</exception>
    public ShellHostDiagnostics Diagnostics()
    {
        var current = Current;
        int alive;
        int lingering;
        lock (_retired)
        {
            _retired.RemoveAll(static w => !w.Reference.IsAlive);
            alive = _retired.Count;
            var now = _time.GetUtcNow();
            var collections = GC.CollectionCount(GC.MaxGeneration);
            lingering = _retired.Count(w => w.CompletedAt is { } completed &&
                now - completed >= PluginLoader.LeakGracePeriod && collections - w.Collections >= 2);
        }

        return new ShellHostDiagnostics(current.Descriptor.Version, current.IsSafeMode, current.Report, alive, _loader.Diagnostics()) { RetiredLingering = lingering };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await ShutdownAsync();
        _reload.Dispose();
    }

    private async Task<ShellReloadResult> ReloadCoreAsync(
        ShellDescriptor next,
        SafeModeInfo? safeMode,
        CancellationToken cancellationToken,
        IShellDescriptorStore? store = null,
        bool onlyNewer = false,
        PluginUpdateStateMutation? updateMutation = null,
        IReadOnlyDictionary<string, PluginOrigin>? preferredOrigins = null,
        ShellContext? expectedCurrent = null)
    {
        await _reload.WaitAsync(cancellationToken);
        using var callbackGuard = SiteMutationLock.EnterReloadCallbackGuard("shell-reload");
        try
        {
            if (expectedCurrent is not null && (!ReferenceEquals(_current, expectedCurrent) || _current.IsSafeMode))
                return ShellReloadResult.SkippedResult(_current);

            if (onlyNewer && _current is { } current && next.Version <= current.Descriptor.Version)
                return ShellReloadResult.Success(current, TimeSpan.Zero, TimeSpan.Zero, null);

            var started = Stopwatch.GetTimestamp();
            ShellContext candidate;
            try
            {
                candidate = safeMode is null
                    ? (preferredOrigins is null
                        ? await _builder.BuildAsync(next, cancellationToken)
                        : await _builder.BuildAsync(next, preferredOrigins, cancellationToken))
                    : await _builder.BuildSafeModeAsync(next, cancellationToken);
            }
            catch (ShellBuildException ex)
            {
                ShellLog.BuildFailed(_logger, next.Version, ex.Step, ex.PluginId ?? "-", ex.Message, ex);
                return ShellReloadResult.Failed(ex, Stopwatch.GetElapsedTime(started));
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 描述写入是持久化切换的提交点；一旦开始，完成保存与发布，不再受请求取消影响。
                if (store is not null)
                {
                    if (updateMutation is not null)
                    {
                        await store.SaveAsync(candidate.Descriptor, updateMutation, CancellationToken.None);
                    }
                    else
                    {
                        await store.SaveAsync(candidate.Descriptor, CancellationToken.None);
                    }
                }
            }
            catch
            {
                await candidate.DisposeAsync();
                throw;
            }

            candidate.IsSafeMode = safeMode is not null;
            var build = Stopwatch.GetElapsedTime(started);
            var old = ExchangeCurrent(candidate, out var previews);
            var exchange = Stopwatch.GetElapsedTime(started) - build;
            SafeMode = safeMode;
            RetirePreviews(previews);

            Task<ShellRetireReport>? retirement = null;
            try
            {
                // 已经发布：完成激活、生命周期记录和旧 Shell 回收，不再受请求取消影响。
                var options = _options.Value;
                await candidate.ActivateAsync(options.StartTimeout, _time, CancellationToken.None);
                await RunLifecycleAsync(old, candidate, CancellationToken.None);
            }
            finally
            {
                if (old is not null)
                {
                    var retired = new RetiredShell(new WeakReference(old));
                    lock (_retired)
                    {
                        _retired.Add(retired);
                    }

                    retirement = RetireAsync(old, retired);
                }
            }

            ShellLog.Switched(_logger, candidate.Descriptor.Version, candidate.Plugins.Count, build.TotalMilliseconds, candidate.IsSafeMode);
            if (Changed is { } listeners)
            {
                var args = new ShellChangedEventArgs(candidate);
                foreach (EventHandler<ShellChangedEventArgs> handler in listeners.GetInvocationList())
                {
                    try
                    {
                        handler(this, args);
                    }
                    catch (Exception ex)
                    {
                        ShellLog.LifecycleCallbackFailed(_logger, nameof(Changed), candidate.Descriptor.Theme ?? "-", ex);
                    }
                }
            }

            return ShellReloadResult.Success(candidate, build, exchange, retirement);
        }
        finally
        {
            _reload.Release();
        }
    }

    /// <summary>
    /// 生命周期回调，以持久化的激活状态为准（跨重启）：没记录过或记录为停用的插件收到 <see cref="Plugin.OnActivatedAsync"/>（从没启用过的带「首次」标记）；
    /// 记录的版本与现在不同的收到 <see cref="Plugin.OnUpgradedAsync"/>；从新 Shell 里消失的收到 <see cref="Plugin.OnDeactivatingAsync"/>（在旧 Shell 的作用域里）。
    /// 停用期间换了版本再启用的先收到升级回调再收到启用回调。重启（旧 Shell 为空）时已记录为启用且版本相同的不再回调。回调失败只记日志。
    /// </summary>
    private async Task RunLifecycleAsync(ShellContext? old, ShellContext current, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, PluginState> states;
        try
        {
            states = await _states.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShellLog.LifecycleStateUnavailable(_logger, ex);   // 没装站点、表还没建：这次不回调，下次重建再说
            return;
        }

        var now = _time.GetUtcNow();
        var currentIds = current.Plugins.Select(static p => p.Context.Id).ToHashSet(StringComparer.Ordinal);
        var oldIds = old?.Plugins.Select(static p => p.Context.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var plugin in current.Plugins)
        {
            var id = plugin.Context.Id;
            var version = plugin.Context.Version;
            states.TryGetValue(id, out var state);
            var wasActive = oldIds is not null ? oldIds.Contains(id) : state?.IsActive == true;
            if (!wasActive)
            {
                var first = state is null;
                var previous = state?.PreviousVersion;
                if (state is not null && state.Version < version)
                {
                    // 停用期间换了版本：先给它升级的机会（跑升级逻辑），再当作再次启用
                    var upgradedFrom = state.Version;
                    await InvokeAsync(current, plugin, "OnUpgradedAsync", context => plugin.Instance.OnUpgradedAsync(context, upgradedFrom, version), cancellationToken, previousVersion: upgradedFrom);
                    ShellLog.PluginUpgraded(_logger, id, upgradedFrom, version);
                    previous = upgradedFrom;
                }

                await InvokeAsync(current, plugin, "OnActivatedAsync", plugin.Instance.OnActivatedAsync, cancellationToken, isFirst: first);
                ShellLog.PluginActivated(_logger, id, version, first);
                // 再次启用也清掉熔断暂停的标记（管理员手动启用 = 恢复）
                await SaveStateAsync(new PluginState(id, version, state?.FirstActivatedAt ?? now, now, true) { PreviousVersion = previous, AutoUpdate = state?.AutoUpdate ?? false }, cancellationToken);
            }
            else if (state is not null && state.Version < version)
            {
                var from = state.Version;
                await InvokeAsync(current, plugin, "OnUpgradedAsync", context => plugin.Instance.OnUpgradedAsync(context, from, version), cancellationToken, previousVersion: from);
                ShellLog.PluginUpgraded(_logger, id, from, version);
                await SaveStateAsync(state with { Version = version, PreviousVersion = from, ActivatedAt = now, IsActive = true }, cancellationToken);
            }
            else if (state is not null && state.Version > version)
            {
                // 回滚：切回旧版本不回调（15「回滚：无」），只改记录；回滚之后没有「上一版本」，再回滚是空操作而不是来回翻
                ShellLog.PluginRolledBack(_logger, id, state.Version, version);
                await SaveStateAsync(state with { Version = version, PreviousVersion = null, ActivatedAt = now, IsActive = true }, cancellationToken);
            }
            else if (state is null || !state.IsActive)
            {
                // 旧 Shell 里已经启用但没有记录（这个版本之前的站点）：补记录，不回调
                await SaveStateAsync(new PluginState(id, version, state?.FirstActivatedAt ?? now, now, true), cancellationToken);
            }
        }

        if (old is not null)
        {
            foreach (var plugin in old.Plugins.Where(p => !currentIds.Contains(p.Context.Id)))
            {
                await InvokeAsync(old, plugin, "OnDeactivatingAsync", plugin.Instance.OnDeactivatingAsync, cancellationToken);
                ShellLog.PluginDeactivated(_logger, plugin.Context.Id);
                if (states.TryGetValue(plugin.Context.Id, out var state))
                {
                    await SaveStateAsync(state with { IsActive = false }, cancellationToken);
                }
            }
        }
        else
        {
            foreach (var state in states.Values.Where(s => s.IsActive && !currentIds.Contains(s.Id)))
            {
                await SaveStateAsync(state with { IsActive = false }, cancellationToken);   // 宿主没在跑的时候被拿掉了：没有实例可回调，只改记录
            }
        }
    }

    private async Task InvokeAsync(ShellContext shell, ShellPlugin plugin, string callback, Func<PluginLifecycleContext, Task> invoke, CancellationToken cancellationToken, bool isFirst = false, SemanticVersion? previousVersion = null)
    {
        await using var scope = shell.CreateScope();
        try
        {
            await invoke(new PluginLifecycleContext { Plugin = plugin.Context, Services = scope.ServiceProvider, IsFirstActivation = isFirst, PreviousVersion = previousVersion, CancellationToken = cancellationToken });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            ShellLog.LifecycleCallbackFailed(_logger, callback, plugin.Context.Id, ex);
        }
    }

    private async Task SaveStateAsync(PluginState state, CancellationToken cancellationToken)
    {
        try
        {
            // 仅更新生命周期所属列，避免覆盖并存的自动更新开关、观察期与坏版本抑制字段。
            await _states.SaveLifecycleAsync(state, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShellLog.LifecycleStateUnavailable(_logger, ex);
        }
    }

    /// <summary>
    /// 启动旧 Shell 的下线流程，返回一个与它脱钩的任务：异步方法的状态机持有 <c>this</c>（旧 Shell）和全部提升的局部变量，
    /// 直接把那个任务交出去，拿着它的人就拿着旧 Shell，回收不掉；用 TaskCompletionSource 只传出结果。
    /// </summary>
    private Task<ShellRetireReport> RetireAsync(ShellContext old, RetiredShell? retired = null)
    {
        var options = _options.Value;
        var detached = new TaskCompletionSource<ShellRetireReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = old.RetireAsync(options.StopTimeout, options.DrainTimeout, _time).ContinueWith(
            static (task, state) =>
            {
                var (host, entry, completion) = ((ShellHost, RetiredShell?, TaskCompletionSource<ShellRetireReport>))state!;
                if (entry is not null && task.IsCompletedSuccessfully)
                {
                    lock (host._retired)
                    {
                        entry.CompletedAt = host._time.GetUtcNow();
                        entry.Collections = GC.CollectionCount(GC.MaxGeneration);
                    }
                }
                completion.SetFromTask(task);
            },
            (this, retired, detached),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        lock (_retired)
        {
            _retirements.RemoveAll(static t => t.IsCompleted);
            _retirements.Add(detached.Task);
        }

        return detached.Task;
    }

    private sealed class RetiredShell(WeakReference reference)
    {
        public WeakReference Reference { get; } = reference;
        public DateTimeOffset? CompletedAt { get; set; }
        public int Collections { get; set; }
    }

    /// <summary>预览缓存键：描述版本、主题、附加插件（<c>id@version</c> 排序后逗号连接）。</summary>
    private readonly record struct PreviewKey(long Version, string ThemeId, string Extras);
}
