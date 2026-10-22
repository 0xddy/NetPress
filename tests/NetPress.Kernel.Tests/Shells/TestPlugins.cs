using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Plugins;
using NetPress.Shells;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>测试用的钩子。</summary>
internal static class TestHooks
{
    public static readonly FilterHook<string, int> Title = new("tests.title");
    public static readonly ActionHook<string> Ping = new("tests.ping");
}

/// <summary>从宿主转发进 Shell 的记录器：插件把发生的事写进来，测试断言。</summary>
public sealed class Recorder
{
    private readonly List<string> _events = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_lock)
            {
                return [.. _events];
            }
        }
    }

    public void Add(string entry)
    {
        lock (_lock)
        {
            _events.Add(entry);
        }
    }
}

public interface IGreeting
{
    string Say();
}

public sealed class CoreGreeting : IGreeting
{
    public string Say() => "core";
}

public sealed class PluginGreeting : IGreeting
{
    public string Say() => "plugin";
}

public interface IColorRegistry : IRegistry
{
    IReadOnlyList<string> Colors { get; }

    void Add(string color);
}

public sealed class ColorRegistry : IColorRegistry
{
    private readonly List<string> _colors = [];

    public string Name => "colors";

    public IReadOnlyList<string> Colors => _colors;

    public void Add(string color) => _colors.Add(color);
}

internal static class TestPlugin
{
    /// <summary>带显式清单的类型插件。</summary>
    public static TypePluginSource.Entry Of<TPlugin>(Action<PluginManifest>? configure = null, PluginOrigin origin = PluginOrigin.BuiltIn)
        where TPlugin : Plugin
    {
        var manifest = new PluginManifest
        {
            Id = IdOf<TPlugin>(),
            Name = typeof(TPlugin).Name,
            Version = "1.0.0",
            Assembly = "NetPress.Kernel.Tests.dll",
        };
        configure?.Invoke(manifest);
        return new TypePluginSource.Entry(typeof(TPlugin), manifest, origin);
    }

    /// <summary>合成清单给类型的 ID。</summary>
    public static string IdOf<TPlugin>()
        where TPlugin : Plugin
        => TypePluginSource.Describe(typeof(TPlugin)).Id;
}

public sealed class AlphaPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(TestHooks.Title, static (v, _) => v + "|alpha", id: "suffix");
        shell.Hooks.On(TestHooks.Ping, static (args, ctx) =>
        {
            ctx.Services.GetRequiredService<Recorder>().Add("alpha:" + args);
            return ValueTask.CompletedTask;
        }, id: "ping");
    }
}

public sealed class BetaPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(TestHooks.Title, static (v, _) => v + "|beta", id: "suffix");
    }
}

public sealed class ThrowingConfigurePlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => throw new InvalidOperationException("Configure 炸了");
}

public sealed class ThrowingServicesPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) => throw new InvalidOperationException("ConfigureServices 炸了");
}

public sealed class ReplacingPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
        services.Replace(ServiceDescriptor.Singleton<IGreeting, PluginGreeting>());
}

public sealed class AnotherReplacingPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
        services.Replace(ServiceDescriptor.Singleton<IGreeting, PluginGreeting>());
}

public sealed class RegistryProviderPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => shell.AddRegistry<IColorRegistry>(new ColorRegistry());
}

public sealed class RegistryConsumerPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => shell.Registry<IColorRegistry>().Add("red");
}

public sealed class LifecyclePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.On(ShellHooks.PluginsConfigured, static (e, ctx) => Record(ctx, "plugins-configured", e), id: "configured");
        shell.Hooks.On(ShellHooks.Ready, static (e, ctx) => Record(ctx, "ready", e), id: "ready");
        shell.Hooks.On(ShellHooks.Activated, static (e, ctx) => Record(ctx, "activated", e), id: "activated");
        shell.Hooks.On(ShellHooks.Retiring, static (e, ctx) => Record(ctx, "retiring", e), id: "retiring");
    }

    public override Task OnActivatedAsync(PluginLifecycleContext context)
    {
        context.Services.GetRequiredService<Recorder>().Add("on-activated");
        return Task.CompletedTask;
    }

    public override Task OnDeactivatingAsync(PluginLifecycleContext context)
    {
        context.Services.GetRequiredService<Recorder>().Add("on-deactivating");
        return Task.CompletedTask;
    }

    private static ValueTask Record(HookContext ctx, string what, ShellLifecycleArgs e)
    {
        ctx.Services.GetRequiredService<Recorder>().Add($"{what}:{e.Descriptor.Version}");
        return ValueTask.CompletedTask;
    }
}

public sealed class HostedServicePlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddHostedService<Ticker>();

    private sealed class Ticker(Recorder recorder) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            recorder.Add("ticker:start");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            recorder.Add("ticker:stop");
            return Task.CompletedTask;
        }
    }
}

public sealed class BrokenDependencyPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton<NeedsMissing>();

    public sealed class NeedsMissing(IMissing missing)
    {
        public IMissing Missing { get; } = missing;
    }

    public interface IMissing;
}
