using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Samples.Events.Contracts;
using NetPress.Shells;

namespace NetPress.Samples.EventReminders;

/// <summary>
/// 示例插件：依赖另一个插件。清单里声明 <c>dependencies: { "netpress.samples.events": "*" }</c>，
/// 本程序集只编译期引用 Events 导出的契约程序集 <c>NetPress.Samples.Events.Contracts</c>，自己的输出目录里没有它的副本。
/// </summary>
/// <remarks>
/// 运行期那一份契约由内核解析到 Events 的加载上下文：两个插件各自私有加载，但
/// <see cref="IEventCalendar"/> 是同一个 <see cref="Type"/>，所以从容器里取 Events 注册的实现能直接用。
/// </remarks>
public sealed partial class EventRemindersPlugin : Plugin
{
    /// <summary>提醒看前几场。</summary>
    private const int Take = 5;

    /// <summary>没有即将开始的活动时标签输出的文字。</summary>
    private const string None = "暂无活动";

    /// <summary>契约程序集的全名，预先算好（CA1873：日志参数里不要现算属性链）。</summary>
    private static readonly string ContractAssemblyName = typeof(IEventCalendar).Assembly.FullName ?? "";

    /// <summary>本程序集看到的契约类型。测试用它断言跨插件的类型一致（只读属性，不是可变静态状态）。</summary>
    public static Type ContractType => typeof(IEventCalendar);

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 1. Shell 就绪时数一遍即将开始的活动。日历是 Events 注册的作用域服务，就绪钩子本身跑在一个作用域里
        shell.Hooks.On(ShellHooks.Ready, static async (_, context) =>
        {
            var upcoming = await context.Services.GetRequiredService<IEventCalendar>().UpcomingAsync(Take, context.CancellationToken);
            var logger = context.Services.GetRequiredService<ILogger<EventRemindersPlugin>>();
            Log.Reminder(logger, upcoming.Count, ContractAssemblyName);
        }, id: "remind");

        // 2. 模板标签：{% event_reminder %}，下一场的标题
        shell.Liquid.Tag("event_reminder", static async (_, context) =>
        {
            if (context.Services is not { } services)
            {
                return WebUtility.HtmlEncode(None);
            }

            var upcoming = await services.GetRequiredService<IEventCalendar>().UpcomingAsync(1, context.CancellationToken);
            return WebUtility.HtmlEncode(upcoming.Count == 0 ? None : upcoming[0].Title);
        });
    }

    /// <summary>日志用 LoggerMessage 源生成，不在热点路径装箱参数。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "事件提醒：{Count} 场即将开始；契约来自 {Assembly}")]
        public static partial void Reminder(ILogger logger, int count, string assembly);
    }
}
