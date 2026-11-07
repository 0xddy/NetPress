using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>预览 Shell 的登记、共享构建、失败重试与并发回收。</summary>
public sealed class PreviewRetirementTests
{
    private const string PreviewTheme = "preview-retirement";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 按主题摘除仍在同步构建的预览并回收实例()
    {
        await using var fixture = new ShellFixture();
        await using var site = await CreateGatedSiteAsync(fixture);
        var host = site.ShellHost;
        var gate = site.HostServices.GetRequiredService<BlockingPreviewBuilder>();
        var building = Task.Run(() => host.GetPreviewAsync(PreviewTheme, Ct), Ct);

        int dropped;
        try
        {
            await gate.Started.WaitAsync(Timeout, Ct);
            dropped = await Task.Run(() => host.DropPreviews(PreviewTheme), Ct).WaitAsync(Timeout, Ct);
        }
        finally
        {
            gate.Release();
        }

        await using var preview = await building.WaitAsync(Timeout, Ct);
        Assert.Equal(1, dropped);
        await gate.Disposed.Task.WaitAsync(Timeout, Ct);
        Assert.True(preview.IsRetired);
        Assert.Equal(0, host.PreviewCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 切换或停机摘除并回收仍在构建的旧代预览(bool shutdown)
    {
        await using var fixture = new ShellFixture();
        await using var site = await CreateGatedSiteAsync(fixture);
        var host = site.ShellHost;
        var gate = site.HostServices.GetRequiredService<BlockingPreviewBuilder>();
        var initial = host.Current.Descriptor;
        var next = initial with { Version = initial.Version + 1 };
        var building = Task.Run(() => host.GetPreviewAsync(PreviewTheme, Ct), Ct);

        try
        {
            await gate.Started.WaitAsync(Timeout, Ct);
            if (shutdown)
            {
                await Task.Run(() => host.ShutdownAsync(Ct), Ct).WaitAsync(Timeout, Ct);
                Assert.False(host.IsReady);
            }
            else
            {
                var reload = await Task.Run(() => host.ReloadAsync(next, Ct), Ct).WaitAsync(Timeout, Ct);
                Assert.True(reload.Succeeded, reload.Error?.Message);
            }

            Assert.Equal(0, host.PreviewCount);
        }
        finally
        {
            gate.Release();
        }

        await using var preview = await building.WaitAsync(Timeout, Ct);
        Assert.Equal(initial.Version, preview.Descriptor.Version);
        await gate.Disposed.Task.WaitAsync(Timeout, Ct);
        Assert.True(preview.IsRetired);
        Assert.Equal(0, host.PreviewCount);

        if (!shutdown)
        {
            var replacement = await host.GetPreviewAsync(PreviewTheme, Ct).WaitAsync(Timeout, Ct);
            Assert.Equal(next.Version, replacement.Descriptor.Version);
            Assert.Same(replacement, await host.GetPreviewAsync(PreviewTheme, Ct).WaitAsync(Timeout, Ct));
            Assert.Equal(1, host.PreviewCount);
        }
    }

    [Fact]
    public async Task 同键调用共享构建且发起者取消等待不影响其他等待者()
    {
        await using var fixture = new ShellFixture();
        await using var site = await CreateGatedSiteAsync(fixture);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var host = site.ShellHost;
        var gate = site.HostServices.GetRequiredService<BlockingPreviewBuilder>();
        var canceled = Task.Run(() => host.GetPreviewAsync(PreviewTheme, cancellation.Token), Ct);

        Task<ShellContext> shared;
        try
        {
            await gate.Started.WaitAsync(Timeout, Ct);
            shared = host.GetPreviewAsync(PreviewTheme, Ct);

            gate.ReleaseInvocation();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.WaitAsync(Timeout, Ct));
            Assert.False(shared.IsCompleted);
            Assert.Equal(1, gate.BuildCount);
        }
        finally
        {
            gate.Release();
        }

        var preview = await shared.WaitAsync(Timeout, Ct);
        Assert.Same(preview, await host.GetPreviewAsync(PreviewTheme, Ct).WaitAsync(Timeout, Ct));
        Assert.Equal(1, host.PreviewCount);
        Assert.Equal(1, gate.BuildCount);
        await host.ShutdownAsync(Ct).WaitAsync(Timeout, Ct);
        await gate.Disposed.Task.WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task 构建失败移除同键缓存后允许重试()
    {
        var attempts = 0;
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            configure: kernel => kernel.AddShellServices((_, context) =>
            {
                if (context.Descriptor.Theme == PreviewTheme && Interlocked.Increment(ref attempts) == 1)
                {
                    throw new InvalidOperationException("首次预览构建失败");
                }
            }),
            cancellationToken: Ct);
        var host = site.ShellHost;

        var failure = await Assert.ThrowsAsync<ShellBuildException>(() => host.GetPreviewAsync(PreviewTheme, Ct).WaitAsync(Timeout, Ct));
        Assert.Equal(ShellBuildStep.ConfigureServices, failure.Step);
        Assert.Equal(0, host.PreviewCount);

        var preview = await host.GetPreviewAsync(PreviewTheme, Ct).WaitAsync(Timeout, Ct);
        Assert.Same(preview, await host.GetPreviewAsync(PreviewTheme, Ct).WaitAsync(Timeout, Ct));
        Assert.Equal(1, host.PreviewCount);
        Assert.Equal(2, attempts);
    }

    private static Task<TestSite> CreateGatedSiteAsync(ShellFixture fixture) =>
        fixture.CreateSiteAsync(
            configure: static kernel => kernel.AddShellServices(static (services, context) =>
                services.AddSingleton(_ => new DisposalProbe(context.HostServices.GetRequiredService<BlockingPreviewBuilder>().Disposed))),
            hostServices: static services => services
                .AddSingleton<ShellBuilder>()
                .AddSingleton<BlockingPreviewBuilder>()
                .AddSingleton<IShellContextBuilder>(static sp => sp.GetRequiredService<BlockingPreviewBuilder>()),
            cancellationToken: Ct);

    /// <summary>在首个预览返回构建任务之前同步暂停，也可继续异步等待真正开始构建。</summary>
    private sealed class BlockingPreviewBuilder(ShellBuilder inner) : IShellContextBuilder
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseInvocation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseBuild = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _buildCount;

        public Task Started => _started.Task;

        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int BuildCount => Volatile.Read(ref _buildCount);

        public void ReleaseInvocation() => _releaseInvocation.TrySetResult();

        public void Release()
        {
            ReleaseInvocation();
            _releaseBuild.TrySetResult();
        }

        /// <inheritdoc />
        public Task<ShellContext> BuildAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default)
        {
            if (descriptor.Theme != PreviewTheme || Interlocked.Increment(ref _buildCount) != 1)
            {
                return inner.BuildAsync(descriptor, cancellationToken);
            }

            _started.SetResult();
            if (!_releaseInvocation.Task.Wait(TimeSpan.FromSeconds(30), cancellationToken))
            {
                throw new TimeoutException("首个预览构建未被放行。");
            }

            return BuildTrackedPreviewAsync(descriptor, cancellationToken);
        }

        private async Task<ShellContext> BuildTrackedPreviewAsync(ShellDescriptor descriptor, CancellationToken cancellationToken)
        {
            await _releaseBuild.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            var shell = await inner.BuildAsync(descriptor, cancellationToken);
            _ = shell.Services.GetRequiredService<DisposalProbe>();
            return shell;
        }
    }

    /// <summary>由预览容器拥有的服务，释放时通知测试。</summary>
    private sealed class DisposalProbe(TaskCompletionSource disposed) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => disposed.TrySetResult();
    }
}
