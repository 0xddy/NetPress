using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress;
using NetPress.Blocks;
using NetPress.Shells;

namespace Acme.Sample;

/// <summary>插件入口：在 <see cref="Configure"/> 里注册钩子和注册表项。</summary>
public sealed partial class SamplePlugin : Plugin
{
    /// <summary>提示框区块的名字：命名空间是插件 ID，名字只能小写字母、数字、连字符。</summary>
    public const string Callout = "acme.sample/callout";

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

        // 示例区块「提示框」：一个原子区块（没有行内内容也没有子区块），属性是「文字 + 样式」。
        shell.Blocks.Add(Callout, b => b
            // 插入器里显示的名字、说明、分类与图标
            .Title("提示框")
            .Description("一段带样式的提示文字。")
            .Category(BlockCategories.Design)
            .Icon("info")
            // 属性 schema：服务端照它校验、填缺省值，编辑器照它自动生成检查器控件（文字一个输入框、样式一组分段按钮）
            .Attribute(BlockAttributeDefinition.Text("text", "文字", "这里写提示", maxLength: 200))
            .Attribute(BlockAttributeDefinition.Enum("tone", ["info", "success", "warning"], "样式", "info"))
            // 内容模型：原子
            .Content(BlockContent.None)
            // 通用能力：允许宽幅与通栏对齐，class 由核心包在根元素上
            .Supports(new BlockSupports { Align = ["wide", "full"] })
            // 前台样式表（相对插件 wwwroot）：页面上出现这个区块时才进资源队列
            .Assets(style: "callout.css")
            // 编辑模块与它在编辑器里的样式（相对插件 wwwroot，由 editor/ 工程构建出来）。
            // 去掉这一行也能用：编辑界面就是「自动生成的检查器 + 服务端预览」。
            .Editor("admin/callout.js", "admin/callout.css")
            // 渲染：一个 C# 渲染器（也可以 .RenderLiquid("callout.liquid") 用模板）
            .RenderWith<CalloutBlock>());
    }

    /// <summary>日志用 LoggerMessage 源生成：有类型、零分配。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Acme.Sample 已就绪（描述版本 {Version}）")]
        public static partial void Ready(ILogger logger, long version);
    }
}
