using NetPress.Hooks;

namespace NetPress.Kernel.Tests.Hooks;

public sealed class HookKeyTests
{
    [Fact]
    public void 带键钩子的同一个键返回同一个槽位()
    {
        var hook = new KeyedActionHook<string>("test.saved");

        Assert.Same(hook.For("post"), hook.For("post"));
        Assert.NotSame(hook.For("post"), hook.For("page"));
    }

    [Fact]
    public void 槽位记录父钩子与键()
    {
        var hook = new KeyedFilterHook<string, int>("test.title");

        var slot = hook.For("event");

        Assert.False(hook.IsKeyed);
        Assert.Null(hook.Parent);
        Assert.True(slot.IsKeyed);
        Assert.Same(hook, slot.Parent);
        Assert.Equal("event", slot.Key);
        Assert.Equal("test.title", slot.Name);
        Assert.Equal("test.title[event]", slot.ToString());
    }

    [Fact]
    public void 四种带键钩子都能按键取槽位()
    {
        Assert.Equal("a[k]", new KeyedActionHook<int>("a").For("k").ToString());
        Assert.Equal("f[k]", new KeyedFilterHook<int, int>("f").For("k").ToString());
        Assert.Equal("af[k]", new KeyedAsyncFilterHook<int, int>("af").For("k").ToString());
        Assert.Equal("t[k]", new KeyedTakeoverHook<int, int>("t").For("k").ToString());
    }

    [Fact]
    public void 空名字与空键被拒绝()
    {
        Assert.Throws<ArgumentException>(() => new ActionHook<int>(" "));
        Assert.Throws<ArgumentException>(() => new KeyedActionHook<int>("x").For(""));
    }

    [Fact]
    public void 接管结果()
    {
        var handled = Takeover.Handled(42);
        var unhandled = Takeover.Unhandled<int>();

        Assert.True(handled.Handled);
        Assert.Equal(42, handled.Value);
        Assert.False(unhandled.Handled);
        Assert.Equal(default, unhandled.Value);
    }

    [Fact]
    public void 可否决参数记录全部理由()
    {
        var args = new SavingArgs("草稿");

        Assert.False(args.IsVetoed);
        Assert.Empty(args.VetoReasons);

        args.Veto("结束时间早于开始时间");
        args.Veto("名额不能为负");

        Assert.True(args.IsVetoed);
        Assert.Equal(["结束时间早于开始时间", "名额不能为负"], args.VetoReasons);
        Assert.Throws<ArgumentException>(() => args.Veto(""));
    }

    private sealed record SavingArgs(string Title) : VetoableArgs;
}
