using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Shells;

namespace NetPress.Samples.HelloHooks;

/// <summary>
/// 最小的示例插件，也是阶段 2 的验收用例：用 Filter 给所有标题加「✦」、文章发布时用 Action 记日志、
/// Shell 就绪时记日志。停用后不重启进程，标题恢复原样。
/// </summary>
public sealed partial class HelloHooksPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 1. 同步 Filter：输出标题时加后缀。ID 自动加插件前缀，成为 netpress.samples.hello-hooks.suffix
        shell.Hooks.Filter(ContentHooks.Title, static (title, _) => title + " ✦", id: "suffix");

        // 2. Action：文章发布时记日志；ctx 提供请求作用域的服务
        shell.Hooks.On(ContentHooks.Published.For("post"), static (e, ctx) =>
        {
            var logger = ctx.Services.GetRequiredService<ILogger<HelloHooksPlugin>>();
            Log.Published(logger, e.Content.Id, e.Content.Title);
            return ValueTask.CompletedTask;
        }, id: "log-publish");

        // 3. Shell 生命周期
        shell.Hooks.On(ShellHooks.Ready, static (e, ctx) =>
        {
            var logger = ctx.Services.GetRequiredService<ILogger<HelloHooksPlugin>>();
            Log.Ready(logger, e.Descriptor.Version);
            return ValueTask.CompletedTask;
        }, id: "log-ready");
    }

    /// <summary>日志用 LoggerMessage 源生成，不在热点路径装箱参数。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "HelloHooks 已就绪，描述版本 {Version}")]
        public static partial void Ready(ILogger logger, long version);

        [LoggerMessage(Level = LogLevel.Information, Message = "HelloHooks：文章 {Id}「{Title}」已发布")]
        public static partial void Published(ILogger logger, long id, string title);
    }
}
