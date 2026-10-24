using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

public sealed class ShellCancellationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("ready")]
    [InlineData("activated")]
    public async Task 提交前取消保留旧Shell_提交后取消完成切换与回收(string stage)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var signals = new ReloadCancellationSignals(cancellation);
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(ReloadCancellationPlugin)],
            configure: static kernel => kernel.ConfigureShell(static options => options.ForwardedServices.Add(typeof(ReloadCancellationSignals))),
            hostServices: services => services.AddSingleton(signals),
            cancellationToken: Ct);
        var old = site.Shell;
        signals.Stage = stage;

        if (stage == "ready")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => site.ReloadAsync([typeof(ReloadCancellationPlugin)], cancellation.Token));
            Assert.Same(old, site.Shell);
            Assert.False(old.IsRetired);
        }
        else
        {
            var result = await site.ReloadAsync([typeof(ReloadCancellationPlugin)], cancellation.Token);
            Assert.True(cancellation.IsCancellationRequested);
            Assert.True(result.Succeeded);
            Assert.NotSame(old, site.Shell);
            Assert.True(signals.ActivationCompleted);
            Assert.NotNull(result.Retirement);
            await result.Retirement.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.True(old.IsRetired);
            Assert.Throws<ObjectDisposedException>(() => old.CreateScope());
        }
    }
}

public sealed class ReloadCancellationSignals(CancellationTokenSource cancellation)
{
    public string? Stage { get; set; }

    public bool ActivationCompleted { get; private set; }

    public ValueTask Visit(string stage, HookContext context)
    {
        if (Stage == stage)
        {
            cancellation.Cancel();
            context.CancellationToken.ThrowIfCancellationRequested();
            ActivationCompleted = stage == "activated";
        }

        return ValueTask.CompletedTask;
    }
}

public sealed class ReloadCancellationPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.On(ShellHooks.Ready, static (_, context) => context.Services.GetRequiredService<ReloadCancellationSignals>().Visit("ready", context), id: "ready");
        shell.Hooks.On(ShellHooks.Activated, static (_, context) => context.Services.GetRequiredService<ReloadCancellationSignals>().Visit("activated", context), id: "activated");
    }
}
