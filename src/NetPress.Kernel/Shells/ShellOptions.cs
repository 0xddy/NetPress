using Microsoft.AspNetCore.Builder;
using NetPress.Kernel.Hooks;

namespace NetPress.Kernel.Shells;

/// <summary>Shell 的运行选项，绑定配置节 <c>Shell</c>；委托与类型列表只能在代码里设置。</summary>
public sealed class ShellOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Shell";

    /// <summary>没有站点描述（尚未安装）或进入安全模式时用的主题。</summary>
    public string? DefaultTheme { get; set; } = "twentytwentyfive";

    /// <summary>钩子表选项：异常策略、统计、递归深度、熔断阈值。</summary>
    public HookOptions Hooks { get; } = new();

    /// <summary>启动本 Shell 的后台服务（<c>IHostedService</c>）的总超时。</summary>
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>下线时停止后台服务的总超时。</summary>
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>下线时等进行中的请求归零的超时；超时后记下仍在途的数量并强制释放，避免长连接让旧 Shell 永远不释放。</summary>
    public TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>轮询站点描述版本号的间隔（命令行或其他实例改了描述后，本进程据此重建 Shell）；<see cref="TimeSpan.Zero"/> 关闭。</summary>
    public TimeSpan DescriptorPollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>除日志、配置、时钟、宿主环境之外还要转发进 Shell 容器的宿主单例类型（以实例注册，不归 Shell 容器所有）。</summary>
    public IList<Type> ForwardedServices { get; } = [];

    /// <summary>组装本 Shell 的请求管线。为空时管线只有一个返回 404 的兜底。</summary>
    public Action<IApplicationBuilder, ShellBuildContext>? ConfigurePipeline { get; set; }
}
