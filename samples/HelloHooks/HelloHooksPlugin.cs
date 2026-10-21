using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Shells;

namespace NetPress.Samples.HelloHooks;

/// <summary>
/// 最小的示例插件。阶段 2 验收：用 Filter 给标题加「✦」、用 Action 记日志，
/// 停用后不重启进程，标题恢复原样。内容钩子在阶段 2 第 3 周出现后补上。
/// </summary>
public sealed partial class HelloHooksPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        shell.Hooks.On(ShellHooks.Ready, static (e, ctx) =>
        {
            var logger = ctx.Services.GetRequiredService<ILogger<HelloHooksPlugin>>();
            Log.Ready(logger, e.Descriptor.SiteId, e.Descriptor.Version);
            return ValueTask.CompletedTask;
        }, id: "log-ready");
    }

    /// <summary>日志用 LoggerMessage 源生成，不在热点路径装箱参数。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "HelloHooks 已就绪，站点 {SiteId}，描述版本 {Version}")]
        public static partial void Ready(ILogger logger, long siteId, long version);
    }
}
