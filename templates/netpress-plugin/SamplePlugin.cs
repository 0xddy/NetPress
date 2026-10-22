using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress;
using NetPress.Shells;

namespace Acme.Sample;

/// <summary>插件入口：在 <see cref="Configure"/> 里注册钩子和注册表项。</summary>
public sealed partial class SamplePlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        // 需要自己的服务时在这里注册，例如：
        // services.AddScoped<IMyService, MyService>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        // 示例：Shell 就绪时记一条日志。处理器 ID 会自动加上插件前缀，成为 "acme.sample.log-ready"。
        shell.Hooks.On(ShellHooks.Ready, static (e, ctx) =>
        {
            var logger = ctx.Services.GetRequiredService<ILogger<SamplePlugin>>();
            Log.Ready(logger, e.Descriptor.Version);
            return ValueTask.CompletedTask;
        }, id: "log-ready");
    }

    /// <summary>日志用 LoggerMessage 源生成：有类型、零分配。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Acme.Sample 已就绪（描述版本 {Version}）")]
        public static partial void Ready(ILogger logger, long version);
    }
}
