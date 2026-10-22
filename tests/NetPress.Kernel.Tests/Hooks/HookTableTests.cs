using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NetPress.Hooks;
using NetPress.Kernel.Hooks;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Hooks;

public sealed class HookTableTests
{
    private static readonly ShellDescriptor Shell = new() { Version = 1 };
    private static readonly PluginContext PluginA = new("acme.a", SemanticVersion.Parse("1.0.0"), "", false);
    private static readonly PluginContext PluginB = new("acme.b", SemanticVersion.Parse("1.0.0"), "", false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 无处理器时原样返回()
    {
        var title = new FilterHook<string, int>("t.title");
        var saved = new ActionHook<int>("t.saved");
        var send = new TakeoverHook<int, string>("t.send");
        var normalize = new AsyncFilterHook<string, int>("t.normalize");
        var table = new HookTableBuilder().Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var hooks = new HookDispatcher(table, services, Shell);

        Assert.Equal("x", table.Apply(title, "x", 0));
        Assert.Equal("x", hooks.Apply(title, "x", 0));
        Assert.Equal("x", await hooks.ApplyAsync(normalize, "x", 0, Ct));
        await hooks.DoAsync(saved, 1, Ct);
        Assert.False((await hooks.TakeoverAsync(send, 1, Ct)).Handled);
        Assert.False(hooks.HasHandlers(title));
        Assert.Empty(table.Describe(title));
    }

    [Fact]
    public void 同步过滤器按优先级再按插件加载顺序再按注册顺序()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        var b = builder.ForPlugin(PluginB);
        b.Filter(title, static (v, _) => v + "|b.x", id: "x");
        a.Filter(title, static (v, _) => v + "|a.x", id: "x");
        a.Filter(title, static (v, _) => v + "|a.y", priority: HookPriority.Early, id: "y");
        a.Filter(title, static (v, _) => v + "|a.z", id: "z");

        var table = builder.Build();

        Assert.Equal("|a.y|a.x|a.z|b.x", table.Apply(title, "", 0));
        Assert.Equal(["acme.a.y", "acme.a.x", "acme.a.z", "acme.b.x"], table.Describe(title).Select(static h => h.Id));
        Assert.True(table.HasHandlers(title));
    }

    [Fact]
    public void after约束胜过数字优先级且可跨插件()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        var b = builder.ForPlugin(PluginB);
        a.Filter(title, static (v, _) => v + "|x", id: "x");
        b.Filter(title, static (v, _) => v + "|y", priority: HookPriority.Early, id: "y", after: ["acme.a.x"]);
        b.Filter(title, static (v, _) => v + "|w", id: "w", before: ["acme.a.x"]);

        var table = builder.Build();

        Assert.Equal("|w|x|y", table.Apply(title, "", 0));
        Assert.Empty(table.Warnings);
    }

    [Fact]
    public void 约束成环时构建失败并报出环上的处理器()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v, id: "x", before: ["acme.a.y"]);
        a.Filter(title, static (v, _) => v, id: "y", before: ["acme.a.x"]);

        var ex = Assert.Throws<HookBuildException>(() => builder.Build());

        Assert.Contains("acme.a.x", ex.Message, StringComparison.Ordinal);
        Assert.Contains("acme.a.y", ex.Message, StringComparison.Ordinal);
        Assert.Equal("acme.a", ex.PluginId);
    }

    [Fact]
    public void 约束指向不存在的处理器只告警()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v + "|x", id: "x", after: ["netpress.seo.title"]);

        var table = builder.Build();

        Assert.Equal("|x", table.Apply(title, "", 0));
        var warning = Assert.Single(table.Warnings);
        Assert.Contains("netpress.seo.title", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void 带键槽位合并整体订阅者并按优先级排序()
    {
        var keyed = new KeyedFilterHook<string, int>("t.keyed");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(keyed, static (v, _) => v + "|all", id: "all");
        a.Filter(keyed.For("post"), static (v, _) => v + "|post", priority: HookPriority.Early, id: "post");

        var table = builder.Build();

        Assert.Equal("|post|all", table.Apply(keyed.For("post"), "", 0));
        Assert.Equal("|all", table.Apply(keyed, "", 0));
        Assert.Equal(["acme.a.post", "acme.a.all"], table.Describe(keyed.For("post")).Select(static h => h.Id));
    }

    [Fact]
    public void 未订阅的键退化为整体订阅者_包括冻结后才出现的键()
    {
        var keyed = new KeyedFilterHook<string, int>("t.keyed");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(keyed, static (v, _) => v + "|all", id: "all");
        var table = builder.Build();

        var page = keyed.For("page");

        Assert.Equal("|all", table.Apply(page, "", 0));
        Assert.True(table.HasHandlers(page));
        Assert.Equal(["acme.a.all"], table.Describe(page).Select(static h => h.Id));
    }

    [Fact]
    public void 只订阅了键时整体触发不调用键订阅者()
    {
        var keyed = new KeyedFilterHook<string, int>("t.keyed");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(keyed.For("post"), static (v, _) => v + "|post", id: "post");
        var table = builder.Build();

        Assert.Equal("", table.Apply(keyed, "", 0));
        Assert.Equal("|post", table.Apply(keyed.For("post"), "", 0));
        Assert.False(table.HasHandlers(keyed));
    }

    [Fact]
    public void 按ID移除别人的处理器并记录是谁移除的()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        var b = builder.ForPlugin(PluginB);
        b.Remove("acme.a.x");
        b.Remove("acme.a.nope");
        a.Filter(title, static (v, _) => v + "|x", id: "x");
        a.Filter(title, static (v, _) => v + "|y", id: "y");

        var table = builder.Build();

        Assert.Equal("|y", table.Apply(title, "", 0));
        Assert.Equal(["acme.a.y"], table.Describe(title).Select(static h => h.Id));
        var removed = Assert.Single(table.Handlers, static h => h.Id == "acme.a.x");
        Assert.Equal("acme.b", removed.RemovedBy);
        Assert.True(removed.IsRemoved);
        var warning = Assert.Single(table.Warnings);
        Assert.Contains("acme.a.nope", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void 处理器ID在插件内必须唯一()
    {
        var title = new FilterHook<string, int>("t.title");
        var other = new FilterHook<string, int>("t.other");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v, id: "x");

        var ex = Assert.Throws<HookBuildException>(() => a.Filter(other, static (v, _) => v, id: "x"));

        Assert.Contains("acme.a.x", ex.Message, StringComparison.Ordinal);
        Assert.Equal("acme.a", ex.PluginId);
    }

    [Fact]
    public void 没给ID的处理器生成唯一ID()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v);
        a.Filter(title, static (v, _) => v);

        var table = builder.Build();

        var ids = table.Describe(title).Select(static h => h.Id).ToArray();
        Assert.Equal(2, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, static id => Assert.StartsWith("acme.a.t.title#", id, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("has space")]
    [InlineData("with#hash")]
    public void 非法的处理器ID被拒绝(string id)
    {
        var title = new FilterHook<string, int>("t.title");
        var a = new HookTableBuilder().ForPlugin(PluginA);

        Assert.Throws<ArgumentException>(() => a.Filter(title, static (v, _) => v, id: id));
    }

    [Fact]
    public async Task 事件处理器异常被隔离_其余继续执行并计入熔断()
    {
        var saved = new ActionHook<List<string>>("t.saved");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.On(saved, static (list, _) =>
        {
            list.Add("1");
            return ValueTask.CompletedTask;
        }, id: "one");
        a.On(saved, static (_, _) => throw new InvalidOperationException("boom"), id: "two");
        a.On(saved, static (list, _) =>
        {
            list.Add("3");
            return ValueTask.CompletedTask;
        }, id: "three");
        var table = builder.Build();
        using var services = new ServiceCollection().BuildServiceProvider();

        var list = new List<string>();
        await new HookDispatcher(table, services, Shell).DoAsync(saved, list, Ct);

        Assert.Equal(["1", "3"], list);
        Assert.False(table.Faults.IsFaulted("acme.a"));
    }

    [Fact]
    public void 同步过滤器异常时丢弃该处理器的结果()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v + "|x", id: "x");
        a.Filter(title, static (_, _) => throw new InvalidOperationException("boom"), id: "bad");
        a.Filter(title, static (v, _) => v + "|z", id: "z");

        var table = builder.Build();

        Assert.Equal("|x|z", table.Apply(title, "", 0));
    }

    [Fact]
    public async Task 接管处理器异常视为未处理()
    {
        var send = new TakeoverHook<int, string>("t.send");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Takeover(send, static (_, _) => throw new InvalidOperationException("boom"), id: "bad");
        a.Takeover(send, static (_, _) => ValueTask.FromResult(Takeover.Unhandled<string>()), id: "skip");
        a.Takeover(send, static (_, _) => ValueTask.FromResult(Takeover.Handled("ok")), id: "ok");
        a.Takeover(send, static (_, _) => ValueTask.FromResult(Takeover.Handled("never")), id: "never");
        var table = builder.Build();
        using var services = new ServiceCollection().BuildServiceProvider();

        var result = await new HookDispatcher(table, services, Shell).TakeoverAsync(send, 1, Ct);

        Assert.True(result.Handled);
        Assert.Equal("ok", result.Value);
    }

    [Fact]
    public async Task 开发策略下异常直接抛出()
    {
        var title = new FilterHook<string, int>("t.title");
        var saved = new ActionHook<int>("t.saved");
        var builder = new HookTableBuilder(new HookOptions { ExceptionPolicy = HookExceptionPolicy.Throw });
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (_, _) => throw new InvalidOperationException("filter"), id: "f");
        a.On(saved, static (_, _) => throw new InvalidOperationException("action"), id: "a");
        var table = builder.Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var hooks = new HookDispatcher(table, services, Shell);

        Assert.Throws<InvalidOperationException>(() => table.Apply(title, "", 0));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await hooks.DoAsync(saved, 1, Ct));
    }

    [Fact]
    public async Task 取消不算插件故障直接传播()
    {
        var saved = new ActionHook<int>("t.saved");
        var builder = new HookTableBuilder(new HookOptions { FaultThreshold = 1 });
        var a = builder.ForPlugin(PluginA);
        a.On(saved, static (_, _) => throw new OperationCanceledException(), id: "cancel");
        var table = builder.Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var hooks = new HookDispatcher(table, services, Shell);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await hooks.DoAsync(saved, 1, Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await hooks.DoAsync(saved, 1, new CancellationToken(canceled: true)));

        Assert.Empty(table.Faults.FaultedPlugins);
    }

    [Fact]
    public void 同一插件在时间窗内出错达到阈值即熔断()
    {
        var title = new FilterHook<string, int>("t.title");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var builder = new HookTableBuilder(new HookOptions { FaultThreshold = 3, FaultWindow = TimeSpan.FromMinutes(1) }, timeProvider: clock);
        var a = builder.ForPlugin(PluginA);
        a.Filter(title, static (_, _) => throw new InvalidOperationException("boom"), id: "bad");
        var table = builder.Build();
        var raised = new List<PluginFaultedEventArgs>();
        table.Faults.Faulted += (_, e) => raised.Add(e);

        table.Apply(title, "", 0);
        table.Apply(title, "", 0);
        clock.Advance(TimeSpan.FromMinutes(2));
        table.Apply(title, "", 0);
        Assert.False(table.Faults.IsFaulted("acme.a"));

        table.Apply(title, "", 0);
        table.Apply(title, "", 0);
        Assert.True(table.Faults.IsFaulted("acme.a"));
        var fault = Assert.Single(raised);
        Assert.Equal("acme.a", fault.PluginId);
        Assert.Equal(3, fault.ErrorsInWindow);

        table.Apply(title, "", 0);
        Assert.Single(raised);
        Assert.Equal(["acme.a"], table.Faults.FaultedPlugins);

        table.Faults.Reset("acme.a");
        Assert.False(table.Faults.IsFaulted("acme.a"));
    }

    [Fact]
    public void 同步过滤器里触发同一钩子超过深度上限时报错()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder(new HookOptions { ExceptionPolicy = HookExceptionPolicy.Throw });
        var a = builder.ForPlugin(PluginA);
        HookTable? table = null;
        a.Filter(title, (v, depth) => table!.Apply(title, v, depth + 1), id: "recurse");
        table = builder.Build();

        var ex = Assert.Throws<HookRecursionException>(() => table.Apply(title, "", 0));

        Assert.Equal(32, ex.MaxDepth);
        Assert.Equal("t.title", ex.Hook);
    }

    [Fact]
    public async Task 事件处理器里触发同一钩子超过深度上限时报错()
    {
        var saved = new ActionHook<int>("t.saved");
        var builder = new HookTableBuilder(new HookOptions { ExceptionPolicy = HookExceptionPolicy.Throw, MaxDepth = 4 });
        var a = builder.ForPlugin(PluginA);
        HookDispatcher? hooks = null;
        a.On(saved, (depth, ctx) => hooks!.DoAsync(saved, depth + 1, ctx.CancellationToken), id: "recurse");
        var table = builder.Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        hooks = new HookDispatcher(table, services, Shell);

        var ex = await Assert.ThrowsAsync<HookRecursionException>(async () => await hooks.DoAsync(saved, 0, Ct));

        Assert.Equal(4, ex.MaxDepth);
    }

    [Fact]
    public async Task 处理器类从当前作用域解析并注入服务()
    {
        var saved = new ActionHook<int>("t.saved");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.On<int, CollectHandler>(saved);
        var table = builder.Build();
        using var services = new ServiceCollection().AddScoped<Collector>().BuildServiceProvider();
        using var scope = services.CreateScope();

        await new HookDispatcher(table, scope.ServiceProvider, Shell).DoAsync(saved, 7, Ct);

        Assert.Equal([7], scope.ServiceProvider.GetRequiredService<Collector>().Seen);
        Assert.Equal(["acme.a.CollectHandler"], table.Describe(saved).Select(static h => h.Id));
    }

    [Fact]
    public async Task 处理器可以否决可否决的事件()
    {
        var saving = new ActionHook<SavingArgs>("t.saving");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.On(saving, static (e, _) =>
        {
            if (e.Title.Length == 0)
            {
                e.Veto("标题不能为空");
            }

            return ValueTask.CompletedTask;
        }, id: "require-title");
        var table = builder.Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var hooks = new HookDispatcher(table, services, Shell);

        var empty = new SavingArgs("");
        var ok = new SavingArgs("标题");
        await hooks.DoAsync(saving, empty, Ct);
        await hooks.DoAsync(saving, ok, Ct);

        Assert.True(empty.IsVetoed);
        Assert.Equal(["标题不能为空"], empty.VetoReasons);
        Assert.False(ok.IsVetoed);
    }

    [Fact]
    public async Task 异步过滤器按顺序流经并可解析服务()
    {
        var normalize = new AsyncFilterHook<string, int>("t.normalize");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        var b = builder.ForPlugin(PluginB);
        b.FilterAsync(normalize, static (v, _, _) => ValueTask.FromResult(v + "|b"), id: "b");
        a.FilterAsync(normalize, static (v, _, ctx) => ValueTask.FromResult(v + "|" + ctx.Services.GetRequiredService<Collector>().Name), id: "a");
        var table = builder.Build();
        using var services = new ServiceCollection().AddScoped<Collector>().BuildServiceProvider();
        using var scope = services.CreateScope();

        var result = await new HookDispatcher(table, scope.ServiceProvider, Shell).ApplyAsync(normalize, "", 0, Ct);

        Assert.Equal("|collector|b", result);
    }

    [Fact]
    public void 开启统计时记录调用次数与错误数()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder(new HookOptions { CollectStatistics = true });
        var a = builder.ForPlugin(PluginA);
        var calls = 0;
        a.Filter(title, (v, _) => ++calls < 2 ? throw new InvalidOperationException("first") : v, id: "x");
        var table = builder.Build();

        table.Apply(title, "", 0);
        table.Apply(title, "", 0);
        table.Apply(title, "", 0);

        Assert.True(table.CollectsStatistics);
        var stats = Assert.Single(table.Statistics());
        Assert.Equal("acme.a.x", stats.HandlerId);
        Assert.Equal(3, stats.Calls);
        Assert.Equal(1, stats.Errors);
    }

    [Fact]
    public void 冻结后不能再注册()
    {
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        builder.Build();

        Assert.Throws<InvalidOperationException>(() => a.Filter(title, static (v, _) => v, id: "late"));
        Assert.Throws<InvalidOperationException>(() => a.Remove("acme.b.x"));
        Assert.Throws<InvalidOperationException>(() => builder.ForPlugin(PluginB));
        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    private sealed record SavingArgs(string Title) : VetoableArgs;

    private sealed class Collector
    {
        public List<int> Seen { get; } = [];

        public string Name { get; } = "collector";
    }

    private sealed class CollectHandler(Collector collector) : IActionHandler<int>
    {
        public ValueTask HandleAsync(int args, HookContext context)
        {
            collector.Seen.Add(args);
            return ValueTask.CompletedTask;
        }
    }
}
