using System.Globalization;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Kernel.Hooks;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Benchmarks;

/// <summary>钩子调度基准。docs/design/14-hooks.html 的目标：无处理器 &lt; 2 ns；5 个同步 Filter &lt; 50 ns；无分配。</summary>
[MemoryDiagnoser]
public class HookBenchmarks
{
    private static readonly FilterHook<string, int> Empty = new("bench.empty");
    private static readonly FilterHook<string, int> Five = new("bench.five");
    private static readonly KeyedFilterHook<string, int> Keyed = new("bench.keyed");
    private static readonly ActionHook<int> EmptyEvent = new("bench.empty-event");
    private static readonly ActionHook<int> OneEvent = new("bench.one-event");

    private HookTable _table = null!;
    private HookDispatcher _hooks = null!;
    private FilterHook<string, int> _unknownKey = null!;
    private ServiceProvider _services = null!;

    /// <summary>同时测量生产默认的逐处理器统计，以及关闭统计后的调度开销。</summary>
    [Params(true, false)]
    public bool CollectStatistics { get; set; }

    /// <summary>登记 5 个空过滤器、1 个整体键订阅者、1 个空事件处理器。</summary>
    [GlobalSetup]
    public void Setup()
    {
        var builder = new HookTableBuilder(new HookOptions { CollectStatistics = CollectStatistics });
        var plugin = builder.ForPlugin(new PluginContext("bench.plugin", SemanticVersion.Parse("1.0.0"), "", true));
        for (var i = 0; i < 5; i++)
        {
            plugin.Filter(Five, static (value, _) => value, id: "f" + i.ToString(CultureInfo.InvariantCulture));
        }

        plugin.Filter(Keyed, static (value, _) => value, id: "keyed-all");
        plugin.On(OneEvent, static (_, _) => ValueTask.CompletedTask, id: "one");
        _table = builder.Build();
        _unknownKey = Keyed.For("post");
        _services = new ServiceCollection().BuildServiceProvider();
        _hooks = new HookDispatcher(_table, _services, new ShellDescriptor { Version = 1 });
    }

    /// <summary>释放容器。</summary>
    [GlobalCleanup]
    public void Cleanup() => _services.Dispose();

    /// <summary>没有处理器的同步过滤器：一次数组读取。</summary>
    [Benchmark(Baseline = true)]
    public string Apply_NoHandlers() => _table.Apply(Empty, "title", 1);

    /// <summary>5 个同步过滤器。</summary>
    [Benchmark]
    public string Apply_FiveFilters() => _table.Apply(Five, "title", 1);

    /// <summary>冻结后才出现的键：退化为整体订阅者（1 个处理器）。</summary>
    [Benchmark]
    public string Apply_KeyedUnknownKey() => _table.Apply(_unknownKey, "title", 1);

    /// <summary>没有处理器的事件。</summary>
    [Benchmark]
    public ValueTask Do_NoHandlers() => _hooks.DoAsync(EmptyEvent, 1);

    /// <summary>一个空事件处理器（含 HookContext 分配）。</summary>
    [Benchmark]
    public ValueTask Do_OneHandler() => _hooks.DoAsync(OneEvent, 1);
}
