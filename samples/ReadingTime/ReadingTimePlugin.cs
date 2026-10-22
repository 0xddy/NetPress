using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Rendering;

namespace NetPress.Samples.ReadingTime;

/// <summary>
/// 示例插件：同一个估算，三个出口。<c>{{ content.body | reading_minutes }}</c> 给模板，
/// <c>&lt;meta name="reading-time"&gt;</c> 给单页的 <c>&lt;head&gt;</c>，<c>readingMinutes</c> 给内容接口的响应。
/// 只依赖 NetPress.Sdk。
/// </summary>
public sealed class ReadingTimePlugin : Plugin
{
    /// <summary><c>&lt;meta&gt;</c> 的名字。</summary>
    public const string MetaName = "reading-time";

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 1. 过滤器：输入是文本或 Html，输出分钟数
        shell.Liquid.Filter("reading_minutes", static (input, _, _) => ValueTask.FromResult<object?>(ReadingEstimate.Minutes(input)));

        // 2. 单页的 head：正文先由区块渲染器渲染成 HTML，再去标签数字数
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, request, context) =>
        {
            if (!request.IsSingular || request.Content is not { } content)
            {
                return new ValueTask<Html>(html);
            }

            var minutes = MinutesOf(content.Body, context.Services);
            return new ValueTask<Html>(new Html($"{html.Value}<meta name=\"{MetaName}\" content=\"{minutes.ToString(CultureInfo.InvariantCulture)}\">\n"));
        }, id: "meta");

        // 3. 内容接口的响应：不带键注册就是「所有内容类型」
        shell.Hooks.FilterAsync(ApiHooks.ContentResponse, static (json, e, context) =>
            new ValueTask<JsonObject>(json.With("readingMinutes", MinutesOf(e.Content.Body, context.Services))), id: "field");
    }

    private static int MinutesOf(BlockTree body, IServiceProvider services) =>
        ReadingEstimate.Minutes(services.GetRequiredService<IBlockRenderer>().Render(body));
}
