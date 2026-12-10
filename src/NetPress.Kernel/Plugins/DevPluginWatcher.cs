using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Plugins;

/// <summary>
/// 监视开发目录：插件重新编译（程序集或清单变化）后，等一段安静期再用当前站点描述重建 Shell。
/// 加载器按文件修改时间区分版本，新编译的程序集会进新的加载上下文，旧的随旧 Shell 卸载。
/// </summary>
public sealed class DevPluginWatcher(ShellHost shellHost, IPluginCatalog catalog, IOptions<PluginOptions> options, ILogger<DevPluginWatcher> logger, TimeProvider timeProvider) : BackgroundService
{
    private readonly SemaphoreSlim _signal = new(0);
    private readonly List<FileSystemWatcher> _watchers = [];
    private long _lastChange;
    private int _disposed;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.WatchDevPaths || settings.DevPaths.Count == 0)
        {
            return;
        }

        foreach (var configured in settings.DevPaths)
        {
            var path = Path.GetFullPath(configured);
            if (!Directory.Exists(path))
            {
                continue;
            }

            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
            };
            watcher.Filters.Add("*.dll");
            watcher.Filters.Add("plugin.json");
            watcher.Changed += (_, e) => OnChanged(e.FullPath);
            watcher.Created += (_, e) => OnChanged(e.FullPath);
            watcher.Renamed += (_, e) => OnChanged(e.FullPath);
            watcher.Deleted += (_, e) => OnChanged(e.FullPath);
            watcher.Error += (_, e) => PluginLog.DevWatchError(logger, path, e.GetException());
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _signal.WaitAsync(stoppingToken);

                // 安静期：一次编译会连续写多个文件，等它们都写完
                while (true)
                {
                    await Task.Delay(settings.DevReloadDelay, timeProvider, stoppingToken);
                    if (timeProvider.GetTimestamp() - Volatile.Read(ref _lastChange) >= timeProvider.TimestampFrequency * settings.DevReloadDelay.TotalSeconds)
                    {
                        break;
                    }
                }

                while (_signal.CurrentCount > 0)
                {
                    await _signal.WaitAsync(stoppingToken);
                }

                if (!shellHost.IsReady)
                {
                    continue;
                }

                var expected = shellHost.Current;
                if (expected.IsSafeMode)
                {
                    continue;
                }

                try
                {
                    await catalog.RefreshAsync(stoppingToken);
                    await shellHost.ReloadIfCurrentAsync(expected, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    PluginLog.DevWatchError(logger, string.Join(", ", settings.DevPaths), ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }

        _watchers.Clear();
        _signal.Dispose();
        base.Dispose();
    }

    private void OnChanged(string path)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Volatile.Write(ref _lastChange, timeProvider.GetTimestamp());
        PluginLog.DevPathChanged(logger, path);
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
