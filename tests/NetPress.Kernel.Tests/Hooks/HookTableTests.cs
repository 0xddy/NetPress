using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NetPress.Admin;
using NetPress.Hooks;
using NetPress.Kernel.Hooks;
using NetPress.Routing;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Hooks;

/// <summary>
/// 钩子表：无处理器时原样返回；同步过滤器按优先级 → 插件加载顺序 → 注册顺序，before / after 约束胜过数字优先级且可跨插件，
/// 约束指向不存在的处理器只告警、成环时构建失败；带键槽位合并整体订阅者、未订阅的键退化为整体订阅者、只订阅了键时整体触发不调键订阅者；
/// 处理器 ID 在插件内唯一、没给 ID 生成唯一 ID、按 ID 移除别人的处理器并记录是谁移除的、冻结后不能再注册；
/// 异常按策略隔离（事件、同步过滤器、接管）或直接抛出、取消不算故障；时间窗内达到阈值即熔断、开统计时记调用次数与错误数；
/// 递归超过深度上限报错；处理器类从作用域解析并注入服务、处理器可否决事件、异步过滤器按顺序流经并可解析服务。
/// </summary>
public sealed class HookTableTests
{
    private static readonly ShellDescriptor Shell = new() { Version = 1 };
    private static readonly PluginContext PluginA = new("acme.a", SemanticVersion.Parse("1.0.0"), "", false);
    private static readonly PluginContext PluginB = new("acme.b", SemanticVersion.Parse("1.0.0"), "", false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 无处理器原样返回_同步过滤器按优先级与约束排序()
    {
        // —— 步骤：无处理器时原样返回 ——
        var title = new FilterHook<string, int>("t.title");
        var saved = new ActionHook<int>("t.saved");
        var send = new TakeoverHook<int, string>("t.send");
        var normalize = new AsyncFilterHook<string, int>("t.normalize");
        var empty = new HookTableBuilder().Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var hooks = new HookDispatcher(empty, services, Shell);

        Assert.Equal("x", empty.Apply(title, "x", 0));
        Assert.Equal("x", hooks.Apply(title, "x", 0));
        Assert.Equal("x", await hooks.ApplyAsync(normalize, "x", 0, Ct));
        await hooks.DoAsync(saved, 1, Ct);
        Assert.False((await hooks.TakeoverAsync(send, 1, Ct)).Handled);
        Assert.False(hooks.HasHandlers(title));
        Assert.Empty(empty.Describe(title));

        // —— 步骤：按优先级再按插件加载顺序再按注册顺序 ——
        var ordered = new HookTableBuilder();
        var a = ordered.ForPlugin(PluginA);
        var b = ordered.ForPlugin(PluginB);
        b.Filter(title, static (v, _) => v + "|b.x", id: "x");
        a.Filter(title, static (v, _) => v + "|a.x", id: "x");
        a.Filter(title, static (v, _) => v + "|a.y", priority: HookPriority.Early, id: "y");
        a.Filter(title, static (v, _) => v + "|a.z", id: "z");
        var table = ordered.Build();

        Assert.Equal("|a.y|a.x|a.z|b.x", table.Apply(title, "", 0));
        Assert.Equal(["acme.a.y", "acme.a.x", "acme.a.z", "acme.b.x"], table.Describe(title).Select(static h => h.Id));
        Assert.True(table.HasHandlers(title));

        // —— 步骤：after / before 约束胜过数字优先级且可跨插件 ——
        var constrained = new HookTableBuilder();
        a = constrained.ForPlugin(PluginA);
        b = constrained.ForPlugin(PluginB);
        a.Filter(title, static (v, _) => v + "|x", id: "x");
        b.Filter(title, static (v, _) => v + "|y", priority: HookPriority.Early, id: "y", after: ["acme.a.x"]);
        b.Filter(title, static (v, _) => v + "|w", id: "w", before: ["acme.a.x"]);
        table = constrained.Build();

        Assert.Equal("|w|x|y", table.Apply(title, "", 0));
        Assert.Empty(table.Warnings);

        // —— 步骤：约束指向不存在的处理器只告警 ——
        var dangling = new HookTableBuilder();
        dangling.ForPlugin(PluginA).Filter(title, static (v, _) => v + "|x", id: "x", after: ["netpress.seo.title"]);
        table = dangling.Build();

        Assert.Equal("|x", table.Apply(title, "", 0));
        var warning = Assert.Single(table.Warnings);
        Assert.Contains("netpress.seo.title", warning, StringComparison.Ordinal);

        // —— 步骤：约束成环时构建失败并报出环上的处理器 ——
        var cyclic = new HookTableBuilder();
        a = cyclic.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v, id: "x", before: ["acme.a.y"]);
        a.Filter(title, static (v, _) => v, id: "y", before: ["acme.a.x"]);

        var ex = Assert.Throws<HookBuildException>(() => cyclic.Build());

        Assert.Contains("acme.a.x", ex.Message, StringComparison.Ordinal);
        Assert.Contains("acme.a.y", ex.Message, StringComparison.Ordinal);
        Assert.Equal("acme.a", ex.PluginId);
    }

    [Fact]
    public async Task 认证与管理栏钩子分派并在处理器作用域标记所属插件()
    {
        var builder = new HookTableBuilder();
        var registration = builder.ForPlugin(PluginA);
        var http = new DefaultHttpContext();
        var toolbar = new AdminMenuItem { Id = "diagnostic-tools", Label = "诊断工具", Url = "/admin/tools" };
        HttpContext? observedRequest = null;
        AdminMenuArgs? observedToolbar = null;
        Activity? beforeAwait = null;
        Activity? afterAwait = null;
        Activity? withinToolbar = null;

        registration.On(RequestHooks.Authenticated, async (request, _) =>
        {
            observedRequest = request;
            beforeAwait = Activity.Current;
            await Task.Yield();
            afterAwait = Activity.Current;
        }, id: "observe-request");
        registration.Filter(AdminHooks.Toolbar, (links, args) =>
        {
            observedToolbar = args;
            withinToolbar = Activity.Current;
            return [.. links, toolbar];
        }, id: "observe-toolbar");

        using var services = new ServiceCollection().BuildServiceProvider();
        var hooks = new HookDispatcher(builder.Build(), services, Shell);
        var menu = new AdminMenuArgs(http.User, new HashSet<string>(StringComparer.Ordinal));
        using var parent = new Activity("test.request").Start();
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "NetPress.Hooks",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ReferenceEquals(Activity.Current, parent)
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ReferenceEquals(Activity.Current, parent)
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (ReferenceEquals(activity.Parent, parent))
                {
                    stopped.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        Assert.True(hooks.HasHandlers(RequestHooks.Authenticated));
        Assert.True(hooks.HasHandlers(AdminHooks.Toolbar));

        await hooks.DoAsync(RequestHooks.Authenticated, http, Ct);
        Assert.Same(http, observedRequest);
        Assert.Same(parent, Activity.Current);
        var links = hooks.Apply(AdminHooks.Toolbar, Array.Empty<AdminMenuItem>(), menu);
        Assert.Same(toolbar, Assert.Single(links));
        Assert.Same(menu, observedToolbar);
        Assert.Same(parent, Activity.Current);

        Assert.Collection(stopped, request =>
        {
            AssertActivity(request, "request.authenticated", "acme.a.observe-request");
            Assert.Same(request, beforeAwait);
            Assert.Same(request, afterAwait);
        }, admin =>
        {
            AssertActivity(admin, "admin.toolbar", "acme.a.observe-toolbar");
            Assert.Same(admin, withinToolbar);
        });

        static void AssertActivity(Activity activity, string hook, string handler)
        {
            Assert.Equal("hook.handler", activity.OperationName);
            Assert.Equal(hook, activity.GetTagItem("netpress.hook.name"));
            Assert.Equal("acme.a", activity.GetTagItem("netpress.plugin.id"));
            Assert.Equal(handler, activity.GetTagItem("netpress.handler.id"));
        }
    }

    [Fact]
    public void 带键槽位合并整体订阅者且未订阅的键退化为整体订阅者()
    {
        // —— 步骤：带键槽位合并整体订阅者并按优先级排序 ——
        var keyed = new KeyedFilterHook<string, int>("t.keyed");
        var builder = new HookTableBuilder();
        var a = builder.ForPlugin(PluginA);
        a.Filter(keyed, static (v, _) => v + "|all", id: "all");
        a.Filter(keyed.For("post"), static (v, _) => v + "|post", priority: HookPriority.Early, id: "post");
        var table = builder.Build();

        Assert.Equal("|post|all", table.Apply(keyed.For("post"), "", 0));
        Assert.Equal("|all", table.Apply(keyed, "", 0));
        Assert.Equal(["acme.a.post", "acme.a.all"], table.Describe(keyed.For("post")).Select(static h => h.Id));

        // —— 步骤：未订阅的键退化为整体订阅者，包括冻结后才出现的键 ——
        var page = keyed.For("page");

        Assert.Equal("|all", table.Apply(page, "", 0));
        Assert.True(table.HasHandlers(page));
        Assert.Equal(["acme.a.all"], table.Describe(page).Select(static h => h.Id));

        // —— 步骤：只订阅了键时整体触发不调用键订阅者 ——
        var onlyKey = new HookTableBuilder();
        onlyKey.ForPlugin(PluginA).Filter(keyed.For("post"), static (v, _) => v + "|post", id: "post");
        table = onlyKey.Build();

        Assert.Equal("", table.Apply(keyed, "", 0));
        Assert.Equal("|post", table.Apply(keyed.For("post"), "", 0));
        Assert.False(table.HasHandlers(keyed));
    }

    [Fact]
    public void 处理器ID在插件内唯一_没给的自动生成_按ID移除并记录_冻结后不能再注册()
    {
        // —— 步骤：按 ID 移除别人的处理器并记录是谁移除的 ——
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

        // —— 步骤：冻结后不能再注册 ——
        Assert.Throws<InvalidOperationException>(() => a.Filter(title, static (v, _) => v, id: "late"));
        Assert.Throws<InvalidOperationException>(() => a.Remove("acme.b.x"));
        Assert.Throws<InvalidOperationException>(() => builder.ForPlugin(PluginB));
        Assert.Throws<InvalidOperationException>(() => builder.Build());

        // —— 步骤：处理器 ID 在插件内必须唯一 ——
        var other = new FilterHook<string, int>("t.other");
        var unique = new HookTableBuilder().ForPlugin(PluginA);
        unique.Filter(title, static (v, _) => v, id: "x");

        var ex = Assert.Throws<HookBuildException>(() => unique.Filter(other, static (v, _) => v, id: "x"));

        Assert.Contains("acme.a.x", ex.Message, StringComparison.Ordinal);
        Assert.Equal("acme.a", ex.PluginId);

        // —— 步骤：没给 ID 的处理器生成唯一 ID ——
        var anonymous = new HookTableBuilder();
        a = anonymous.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v);
        a.Filter(title, static (v, _) => v);
        table = anonymous.Build();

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
    public async Task 处理器异常按策略隔离或直接抛出且取消直接传播()
    {
        using var services = new ServiceCollection().BuildServiceProvider();

        // —— 步骤：事件处理器异常被隔离，其余继续执行并计入熔断 ——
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

        var list = new List<string>();
        await new HookDispatcher(table, services, Shell).DoAsync(saved, list, Ct);

        Assert.Equal(["1", "3"], list);
        Assert.False(table.Faults.IsFaulted("acme.a"));

        // —— 步骤：同步过滤器异常时丢弃该处理器的结果 ——
        var title = new FilterHook<string, int>("t.title");
        var filters = new HookTableBuilder();
        a = filters.ForPlugin(PluginA);
        a.Filter(title, static (v, _) => v + "|x", id: "x");
        a.Filter(title, static (_, _) => throw new InvalidOperationException("boom"), id: "bad");
        a.Filter(title, static (v, _) => v + "|z", id: "z");

        Assert.Equal("|x|z", filters.Build().Apply(title, "", 0));

        // —— 步骤：接管处理器异常视为未处理 ——
        var send = new TakeoverHook<int, string>("t.send");
        var takeovers = new HookTableBuilder();
        a = takeovers.ForPlugin(PluginA);
        a.Takeover(send, static (_, _) => throw new InvalidOperationException("boom"), id: "bad");
        a.Takeover(send, static (_, _) => ValueTask.FromResult(Takeover.Unhandled<string>()), id: "skip");
        a.Takeover(send, static (_, _) => ValueTask.FromResult(Takeover.Handled("ok")), id: "ok");
        a.Takeover(send, static (_, _) => ValueTask.FromResult(Takeover.Handled("never")), id: "never");

        var result = await new HookDispatcher(takeovers.Build(), services, Shell).TakeoverAsync(send, 1, Ct);

        Assert.True(result.Handled);
        Assert.Equal("ok", result.Value);

        // —— 步骤：开发策略下异常直接抛出 ——
        var action = new ActionHook<int>("t.action");
        var throwing = new HookTableBuilder(new HookOptions { ExceptionPolicy = HookExceptionPolicy.Throw });
        a = throwing.ForPlugin(PluginA);
        a.Filter(title, static (_, _) => throw new InvalidOperationException("filter"), id: "f");
        a.On(action, static (_, _) => throw new InvalidOperationException("action"), id: "a");
        table = throwing.Build();
        var hooks = new HookDispatcher(table, services, Shell);

        Assert.Throws<InvalidOperationException>(() => table.Apply(title, "", 0));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await hooks.DoAsync(action, 1, Ct));

        // —— 步骤：取消不算插件故障，直接传播 ——
        var cancelling = new HookTableBuilder(new HookOptions { FaultThreshold = 1 });
        cancelling.ForPlugin(PluginA).On(action, static (_, _) => throw new OperationCanceledException(), id: "cancel");
        table = cancelling.Build();
        hooks = new HookDispatcher(table, services, Shell);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await hooks.DoAsync(action, 1, Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await hooks.DoAsync(action, 1, new CancellationToken(canceled: true)));

        Assert.Empty(table.Faults.FaultedPlugins);
    }

    [Fact]
    public void 同一插件在时间窗内出错达到阈值即熔断_开统计时记调用次数与错误数()
    {
        // —— 步骤：时间窗内出错达到阈值即熔断，重置后恢复 ——
        var title = new FilterHook<string, int>("t.title");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var builder = new HookTableBuilder(new HookOptions { FaultThreshold = 3, FaultWindow = TimeSpan.FromMinutes(1) }, timeProvider: clock);
        builder.ForPlugin(PluginA).Filter(title, static (_, _) => throw new InvalidOperationException("boom"), id: "bad");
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

        // —— 步骤：开启统计时记录调用次数与错误数 ——
        var counting = new HookTableBuilder(new HookOptions { CollectStatistics = true });
        var calls = 0;
        counting.ForPlugin(PluginA).Filter(title, (v, _) => ++calls < 2 ? throw new InvalidOperationException("first") : v, id: "x");
        table = counting.Build();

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
    public async Task 过滤器或事件处理器里触发同一钩子超过深度上限时报错()
    {
        // —— 步骤：同步过滤器递归到缺省上限 ——
        var title = new FilterHook<string, int>("t.title");
        var builder = new HookTableBuilder(new HookOptions { ExceptionPolicy = HookExceptionPolicy.Throw });
        HookTable? table = null;
        builder.ForPlugin(PluginA).Filter(title, (v, depth) => table!.Apply(title, v, depth + 1), id: "recurse");
        table = builder.Build();

        var ex = Assert.Throws<HookRecursionException>(() => table.Apply(title, "", 0));

        Assert.Equal(32, ex.MaxDepth);
        Assert.Equal("t.title", ex.Hook);

        // —— 步骤：事件处理器递归到自定的上限 ——
        var saved = new ActionHook<int>("t.saved");
        var events = new HookTableBuilder(new HookOptions { ExceptionPolicy = HookExceptionPolicy.Throw, MaxDepth = 4 });
        HookDispatcher? hooks = null;
        events.ForPlugin(PluginA).On(saved, (depth, ctx) => hooks!.DoAsync(saved, depth + 1, ctx.CancellationToken), id: "recurse");
        using var services = new ServiceCollection().BuildServiceProvider();
        hooks = new HookDispatcher(events.Build(), services, Shell);

        var deep = await Assert.ThrowsAsync<HookRecursionException>(async () => await hooks.DoAsync(saved, 0, Ct));

        Assert.Equal(4, deep.MaxDepth);
    }

    [Fact]
    public async Task 处理器类从作用域解析并注入服务_可否决事件_异步过滤器按顺序流经()
    {
        using var services = new ServiceCollection().AddScoped<Collector>().BuildServiceProvider();
        using var scope = services.CreateScope();

        // —— 步骤：处理器类从当前作用域解析并注入服务 ——
        var saved = new ActionHook<int>("t.saved");
        var builder = new HookTableBuilder();
        builder.ForPlugin(PluginA).On<int, CollectHandler>(saved);
        var table = builder.Build();

        await new HookDispatcher(table, scope.ServiceProvider, Shell).DoAsync(saved, 7, Ct);

        Assert.Equal([7], scope.ServiceProvider.GetRequiredService<Collector>().Seen);
        Assert.Equal(["acme.a.CollectHandler"], table.Describe(saved).Select(static h => h.Id));

        // —— 步骤：处理器可以否决可否决的事件 ——
        var saving = new ActionHook<SavingArgs>("t.saving");
        var vetoing = new HookTableBuilder();
        vetoing.ForPlugin(PluginA).On(saving, static (e, _) =>
        {
            if (e.Title.Length == 0)
            {
                e.Veto("标题不能为空");
            }

            return ValueTask.CompletedTask;
        }, id: "require-title");
        var hooks = new HookDispatcher(vetoing.Build(), scope.ServiceProvider, Shell);

        var empty = new SavingArgs("");
        var ok = new SavingArgs("标题");
        await hooks.DoAsync(saving, empty, Ct);
        await hooks.DoAsync(saving, ok, Ct);

        Assert.True(empty.IsVetoed);
        Assert.Equal(["标题不能为空"], empty.VetoReasons);
        Assert.False(ok.IsVetoed);

        // —— 步骤：异步过滤器按顺序流经并可解析服务 ——
        var normalize = new AsyncFilterHook<string, int>("t.normalize");
        var flowing = new HookTableBuilder();
        var a = flowing.ForPlugin(PluginA);
        var b = flowing.ForPlugin(PluginB);
        b.FilterAsync(normalize, static (v, _, _) => ValueTask.FromResult(v + "|b"), id: "b");
        a.FilterAsync(normalize, static (v, _, ctx) => ValueTask.FromResult(v + "|" + ctx.Services.GetRequiredService<Collector>().Name), id: "a");

        var result = await new HookDispatcher(flowing.Build(), scope.ServiceProvider, Shell).ApplyAsync(normalize, "", 0, Ct);

        Assert.Equal("|collector|b", result);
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
