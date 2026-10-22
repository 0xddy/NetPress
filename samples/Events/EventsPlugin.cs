using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Contents;
using NetPress.Samples.Events.Contracts;
using NetPress.Users;

namespace NetPress.Samples.Events;

/// <summary>
/// 示例插件：一个完整的自定义内容类型。注册「活动」类型（字段 + 固定链接 + 归档）与「活动分类」分类法，
/// 用可否决的保存钩子校验起止时间，开一个「即将开始」的插件端点与同名 Liquid 标签，再给活动单页排一张样式表。
/// 除 NetPress.Sdk 外只引用自己的契约程序集，不需要其他插件。
/// </summary>
/// <remarks>
/// 本插件把 <see cref="IEventCalendar"/> 放在单独的程序集 <c>NetPress.Samples.Events.Contracts</c> 里，
/// 并在清单的 <c>exports</c> 中导出：别的插件声明依赖本插件后就能从容器里解析它，拿到的是本插件加载上下文里的那个类型。
/// </remarks>
public sealed class EventsPlugin : Plugin
{
    /// <summary>内容类型名。</summary>
    public const string EventType = "event";

    /// <summary>活动分类（分类法名）。</summary>
    public const string CategoryTaxonomy = "event-category";

    /// <summary>开始时间字段。</summary>
    public const string StartsAtField = "starts_at";

    /// <summary>结束时间字段。</summary>
    public const string EndsAtField = "ends_at";

    /// <summary>样式表句柄（输出成 <c>&lt;link id="events-css"&gt;</c>）。</summary>
    public const string StyleHandle = "events";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 导出的契约：本插件提供实现，依赖本插件的插件从同一个容器里解析它
        services.AddScoped<IEventCalendar, EventCalendar>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 1. 内容类型：固定链接 /events/{slug}，归档 /events，不进首页列表；四个字段，两个可查询
        shell.ContentTypes.Add(EventType, t => t
            .Label("活动")
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Excerpt | ContentFeature.FeaturedImage | ContentFeature.Author)
            .Public("/events/{slug}", archive: "events", showOnFrontPage: false)
            .Fields(f => f
                .DateTime(StartsAtField, "开始时间", required: true, indexed: true)
                .DateTime(EndsAtField, "结束时间")
                .Text("venue", "地点", maxLength: 200)
                .Integer("capacity", "名额", indexed: true, min: 0)));

        // 2. 分类法：扁平，归档 /event-category/{slug}，只挂在活动上
        shell.Taxonomies.Add(CategoryTaxonomy, t => t.Label("活动分类").Public(CategoryTaxonomy).For(EventType));

        // 3. 保存前校验：结束时间不能早于开始时间。否决不是异常，消息会回到编辑器与 API
        shell.Hooks.On(ContentHooks.Saving.For(EventType), static (e, _) =>
        {
            var starts = UpcomingEvents.Time(e.Draft.Fields, StartsAtField);
            var ends = UpcomingEvents.Time(e.Draft.Fields, EndsAtField);
            if (starts is { } from && ends is { } to && to < from)
            {
                e.Veto("结束时间早于开始时间");
            }

            return ValueTask.CompletedTask;
        }, id: "check-dates");

        // 4. 插件端点：/api/netpress.samples.events/v1/upcoming
        shell.Api.Map("v1", static api => api.MapGet("/upcoming", static async (HttpContext http, int? limit) =>
        {
            var calendar = http.RequestServices.GetRequiredService<IEventCalendar>();
            EventSummary[] items = [.. await calendar.UpcomingAsync(limit ?? EventCalendar.DefaultLimit, http.RequestAborted)];
            return Results.Json(items, EventsJsonContext.Default.EventSummaryArray);
        }));

        // 5. 模板标签：{% upcoming_events limit: 3 %}
        shell.Liquid.Tag("upcoming_events", UpcomingEvents.RenderAsync);

        // 6. 样式：登记在插件目录下，只在活动单页排队
        shell.Assets.Style(StyleHandle, "wwwroot/events.css");
        shell.Hooks.On(AssetHooks.Enqueue, static (e, _) =>
        {
            if (e.Request.IsSingularOf(EventType))
            {
                e.Queue.Enqueue(StyleHandle);
            }

            return ValueTask.CompletedTask;
        }, id: "enqueue");
    }

    /// <inheritdoc />
    public override async Task OnActivatedAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // 启用后把活动的内容能力授给编辑。授予是幂等的，所以这里不看 IsFirstActivation
        // （内核目前只在 Shell 重建时回调，首次引导不回调，IsFirstActivation 也恒为 false）
        var capabilities = context.Services.GetRequiredService<ICapabilityRegistry>().ForContentType(EventType);
        if (capabilities.Count > 0)
        {
            _ = await context.Services.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Editor, capabilities, context.CancellationToken);
        }
    }
}
