using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

public sealed class JobPluginUnloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 执行自定义负载任务后停用插件可回收加载上下文()
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", "job-unload-" + Guid.NewGuid().ToString("N"));
        var pluginPath = Path.Combine(root, "plugin");
        Directory.CreateDirectory(pluginPath);
        try
        {
            var source = """
                using System.Threading.Tasks;
                using NetPress;
                using NetPress.Jobs;
                [assembly: NetPress.Plugins.PluginEntry(typeof(Acme.JobsPlugin))]
                namespace Acme;
                public sealed record Payload(string Message);
                public sealed class Handler : IJobHandler<Payload>
                {
                    public Task HandleAsync(Payload payload, JobContext context) => Task.CompletedTask;
                }
                public sealed class JobsPlugin : Plugin
                {
                    public override void Configure(IShellBuilder shell) => shell.Jobs.Add<Handler, Payload>("acme.unload");
                }
                """;
            await File.WriteAllBytesAsync(Path.Combine(pluginPath, "Acme.Jobs.dll"), PrivateDependencyPlugins.Emit("Acme.Jobs", source, PrivateDependencyPlugins.PlatformReferences()), Ct);
            await File.WriteAllTextAsync(Path.Combine(pluginPath, "plugin.json"), """{"id":"acme.jobs","name":"Jobs","version":"1.0.0","assembly":"Acme.Jobs.dll"}""", Ct);

            await using var fixture = new ShellFixture();
            await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), configure: kernel => kernel.ConfigurePlugins(options =>
            {
                options.DevPaths.Add(pluginPath);
                options.ShadowCopyDirectory = Path.Combine(root, "shadow");
            }), cancellationToken: Ct);
            var references = await EnableAndRunAsync(site);
            await DisableAsync(site);
            var loader = site.HostServices.GetRequiredService<PluginLoader>();
            Assert.Single(loader.Diagnostics().Unloaded);

            // STJ 访问器缓存按滑动过期、在下次生成元数据时清理。等待宽限期后触发一次正常序列化。
            await Task.Delay(PluginLoader.LeakGracePeriod, Ct);
            _ = JsonSerializer.Serialize(new { UnloadProbe = true }, new JobJson().Options);
            var alive = true;
            for (var i = 0; i < 10 && alive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                alive = loader.Diagnostics().Unloaded.Any(static context => context.IsAlive);
                if (alive)
                {
                    await Task.Delay(100, Ct);
                }
            }

            Assert.False(alive, $"执行过任务的插件仍被宿主缓存持有；Shell={references[0].IsAlive}，Runner={references[1].IsAlive}，JSON={references[2].IsAlive}");
        }
        finally
        {
            PrivateDependencyPlugins.DeleteDirectory(root);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference[]> EnableAndRunAsync(TestSite site)
    {
        var next = site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Plugins = [new PluginRef("acme.jobs", SemanticVersion.Parse("1.0.0"))] };
        var result = await site.ShellHost.ReloadAsync(next, Ct);
        Assert.True(result.Succeeded, result.Error?.Message);
        await result.Retirement!;
        Assert.True(Assert.Single(site.Shell.Plugins).Loaded.IsCollectible);
        await using var scope = site.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
        using var payload = JsonDocument.Parse("""{"message":"hello"}""");
        var job = await queue.EnqueueJsonAsync("acme.unload", payload.RootElement, cancellationToken: Ct);
        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(JobStatus.Succeeded, (await queue.GetAsync(job.Id, Ct))!.Status);
        return [new WeakReference(site.Shell), new WeakReference(site.Shell.Services.GetRequiredService<IJobRunner>()), new WeakReference(site.Shell.Services.GetRequiredService<JobJson>())];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task DisableAsync(TestSite site)
    {
        var result = await site.ReloadAsync([], Ct);
        Assert.True(result.Succeeded, result.Error?.Message);
        await result.Retirement!;
    }
}
