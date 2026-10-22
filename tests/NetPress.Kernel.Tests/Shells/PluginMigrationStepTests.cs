using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>把执行顺序与「拿到的作用域能解析 Shell 服务」写进记录器的假迁移。</summary>
internal sealed class RecordingMigrator(string pluginId, string name, bool fail = false) : IPluginMigrator
{
    public string PluginId => pluginId;

    public Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var scoped = services.GetService<ShellDescriptor>() is not null;   // 拿到的确实是 Shell 容器的一个作用域
        services.GetRequiredService<Recorder>().Add($"migrate:{name}:{scoped}");
        return fail ? throw new InvalidOperationException("迁移炸了") : Task.CompletedTask;
    }
}

/// <summary>在 ConfigureServices 里登记两个迁移，并在就绪钩子里记一笔：断言迁移在就绪之前。</summary>
public sealed class MigratingPlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddSingleton<IPluginMigrator>(new RecordingMigrator(context.Id, "first"));
        services.AddSingleton<IPluginMigrator>(new RecordingMigrator(context.Id, "second"));
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.On(ShellHooks.Ready, static (e, ctx) =>
        {
            ctx.Services.GetRequiredService<Recorder>().Add("ready:" + e.Descriptor.Version);
            return ValueTask.CompletedTask;
        }, id: "ready");
    }
}

/// <summary>迁移抛异常的插件。</summary>
public sealed class FailingMigrationPlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddSingleton<IPluginMigrator>(new RecordingMigrator(context.Id, "boom", fail: true));
    }
}

/// <summary>Shell 构建的迁移步（冻结之后、就绪之前）：按顺序各开一个作用域执行、失败带着插件 ID 让构建失败、在分布式锁里串行。</summary>
public sealed class PluginMigrationStepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 登记的迁移在就绪之前依次执行()
    {
        var recorder = new Recorder();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, recorder, [typeof(MigratingPlugin)]);

        Assert.Equal(["migrate:first:True", "migrate:second:True", "ready:1"], recorder.Events);

        var migrations = site.Shell.Report.Migrations;
        Assert.Equal(2, migrations.Count);
        Assert.Equal([TestPlugin.IdOf<MigratingPlugin>(), TestPlugin.IdOf<MigratingPlugin>()], migrations.Select(static m => m.PluginId));
        Assert.All(migrations, static m => Assert.True(m.Elapsed >= TimeSpan.Zero, "迁移耗时应当记下来"));

        var steps = site.Shell.Report.Steps.Select(static s => s.Step).ToList();
        Assert.Contains(ShellBuildStep.Migrate, steps);
        Assert.True(steps.IndexOf(ShellBuildStep.Freeze) < steps.IndexOf(ShellBuildStep.Migrate), "迁移应当在冻结之后");
        Assert.True(steps.IndexOf(ShellBuildStep.Migrate) < steps.IndexOf(ShellBuildStep.Ready), "迁移应当在就绪之前");
    }

    [Fact]
    public async Task 迁移失败时构建失败并指出插件()
    {
        var recorder = new Recorder();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, recorder, [typeof(AlphaPlugin)]);
        var before = site.Shell;

        var result = await site.ReloadAsync([typeof(AlphaPlugin), TestPlugin.Of<FailingMigrationPlugin>(origin: PluginOrigin.Development)], Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(ShellBuildStep.Migrate, result.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<FailingMigrationPlugin>(), result.Error.PluginId);
        Assert.Contains("迁移炸了", result.Error.Message, StringComparison.Ordinal);
        Assert.Same(before, site.Shell);
        Assert.False(before.IsRetired);
    }

    [Fact]
    public async Task 启动时迁移失败退回安全模式()
    {
        var recorder = new Recorder();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, recorder, [typeof(AlphaPlugin), TestPlugin.Of<FailingMigrationPlugin>(origin: PluginOrigin.Development)]);

        Assert.True(site.Shell.IsSafeMode);
        Assert.Equal(ShellBuildStep.Migrate, site.ShellHost.SafeMode!.Error.Step);
        Assert.Equal(TestPlugin.IdOf<FailingMigrationPlugin>(), site.ShellHost.SafeMode.Error.PluginId);
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
    }

    [Fact]
    public async Task 分布式锁被占着时构建等到放锁()
    {
        var recorder = new Recorder();
        var migrationLock = new InProcessLock();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, recorder, [typeof(AlphaPlugin)], migrationLock);

        var handle = await migrationLock.AcquireAsync("netpress:migrations", Ct);
        var reload = site.ReloadAsync([typeof(AlphaPlugin), typeof(MigratingPlugin)], Ct);
        try
        {
            await Task.Delay(200, Ct);
            Assert.False(reload.IsCompleted, "锁被占着时迁移步不该往下走");
            Assert.Empty(recorder.Events);
        }
        finally
        {
            await handle.DisposeAsync();
        }

        var result = await reload.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["migrate:first:True", "migrate:second:True", "ready:2"], recorder.Events);
    }

    private static Task<TestSite> CreateAsync(ShellFixture fixture, Recorder recorder, IReadOnlyList<TypePluginSource.Entry> plugins, IDistributedLock? migrationLock = null) =>
        fixture.CreateSiteAsync(
            plugins: plugins,
            configure: static k => k.ConfigureShell(static o => o.ForwardedServices.Add(typeof(Recorder))),
            hostServices: services =>
            {
                services.AddSingleton(recorder);
                if (migrationLock is not null)
                {
                    services.AddSingleton(migrationLock);
                }
            },
            cancellationToken: Ct);
}
