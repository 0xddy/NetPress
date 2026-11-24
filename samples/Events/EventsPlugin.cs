using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Admin;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Samples.Events.Contracts;
using NetPress.Samples.Events.Data;
using NetPress.Users;
using NuGet.Versioning;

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
public sealed partial class EventsPlugin : Plugin
{
    /// <summary>内容类型名。</summary>
    public const string EventType = "event";

    /// <summary>活动分类（分类法名）。</summary>
    public const string CategoryTaxonomy = "event-category";

    /// <summary>开始时间字段。</summary>
    public const string StartsAtField = "starts_at";

    /// <summary>后台设置页的设置键。</summary>
    public const string SettingsKey = "netpress.samples.events";

    /// <summary>结束时间字段。</summary>
    public const string EndsAtField = "ends_at";

    /// <summary>样式表句柄（输出成 <c>&lt;link id="events-css"&gt;</c>）。</summary>
    public const string StyleHandle = "events";

    /// <summary>JS 应用页「日历」的地址。</summary>
    public const string CalendarUrl = "/admin/events/calendar";

    /// <summary>活动卡片区块名。</summary>
    public const string EventCard = "netpress.samples.events/event-card";

    /// <summary>近期活动区块名。</summary>
    public const string Upcoming = "netpress.samples.events/upcoming";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 导出的契约：本插件提供实现，依赖本插件的插件从同一个容器里解析它
        services.AddScoped<IEventCalendar, EventCalendar>();

        // 自建表（报名）：上下文按站点的数据库提供者配置，Data/Migrations 由 Shell 构建的迁移步执行
        _ = services.AddPluginDbContext<EventsDbContext>(context);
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
            .Admin(icon: "calendar", order: 30)
            .Fields(f => f
                .DateTime(StartsAtField, "开始时间", required: true, indexed: true)
                .DateTime(EndsAtField, "结束时间")
                .Text("venue", "地点", maxLength: 200)
                .Text("binding_text", "绑定文本", maxLength: 200)
                .Text("binding_url", "绑定图片地址", maxLength: 2048)
                .Text("binding_alt", "绑定替代文本", maxLength: 2000)
                .Integer("capacity", "名额", indexed: true, min: 0)));

        EventTextBindings.Register(shell);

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

        // 4. 插件端点：/api/netpress.samples.events/v1/…
        shell.Api.Map("v1", static api =>
        {
            _ = api.MapGet("/upcoming", static async (HttpContext http, int? limit) =>
            {
                var calendar = http.RequestServices.GetRequiredService<IEventCalendar>();
                EventSummary[] items = [.. await calendar.UpcomingAsync(limit ?? EventCalendar.DefaultLimit, http.RequestAborted)];
                return Results.Json(items, EventsJsonContext.Default.EventSummaryArray);
            });

            // 报名：表单最省事（插件里不开反射序列化，所以响应用源生成的 JSON，表单也自己读）
            _ = api.MapPost("/events/{slug}/register", static async (HttpContext http, string slug) =>
            {
                if (!http.Request.HasFormContentType)
                {
                    return Results.BadRequest();
                }

                var normalizedSlug = slug.Trim();
                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                var name = form["name"].ToString().Trim();
                var email = form["email"].ToString().Trim();
                if (normalizedSlug.Length is 0 or > 200 || name.Length is 0 or > 100 || !IsValidEmail(email))
                {
                    return Results.BadRequest();
                }

                var contents = http.RequestServices.GetRequiredService<IContentStore>();
                if (await contents.FindAsync(EventType, normalizedSlug, http.RequestAborted) is not { IsPublished: true, IsProtected: false })
                {
                    return Results.NotFound();
                }

                var calendar = http.RequestServices.GetRequiredService<IEventCalendar>();
                return Results.Json(
                    new RegistrationResult(normalizedSlug, await calendar.RegisterAsync(normalizedSlug, name, email, http.RequestAborted)),
                    EventsJsonContext.Default.RegistrationResult);
            }).DisableAntiforgery();
        });

        // 5. 模板标签：{% upcoming_events limit: 3 %}
        shell.Liquid.Tag("upcoming_events", UpcomingEvents.RenderAsync);

        // 6. 样式：登记在插件目录下，只在活动单页排队（下面两个区块也用这张表，但它们按「区块出现就排队」走——
        //    同一个文件只有一个句柄，所以两边撞在一页上也只出一个 <link>）
        shell.Assets.Style(StyleHandle, "wwwroot/events.css");
        shell.Hooks.On(AssetHooks.Enqueue, static (e, _) =>
        {
            if (e.Request.IsSingularOf(EventType))
            {
                e.Queue.Enqueue(StyleHandle);
            }

            return ValueTask.CompletedTask;
        }, id: "enqueue");

        // 7. 后台列表：开始时间列（可排序）、名额列、「未开始」筛选——不写任何 Razor
        shell.Admin.Lists.For(EventType, list => list
            .Column(StartsAtField, "开始时间", sortable: true)
            .Column("capacity", "名额", align: AdminAlign.End)
            .Filter("upcoming", "未开始", (ContentQuery query, TimeProvider clock) => query.WhereField(StartsAtField, FieldOp.GreaterOrEqual, clock.GetUtcNow()))
            .DefaultSort(StartsAtField, descending: true));

        // 8. 后台设置页：声明字段就有页面与 REST，不写任何 Razor（值存通用设置存储的 netpress.samples.events 一行）
        shell.Admin.Settings.Add(SettingsKey, page => page
            .Title("活动")
            .Description("新建活动时的默认值。")
            .Order(40)
            .Fields(f => f
                .Integer("defaultCapacity", "默认名额", min: 0)
                .Integer("reminderDays", "提前几天提醒", min: 0, max: 30)
                .Text("organizer", "默认主办方", maxLength: 100)));

        // 9. 区块：「配置 + 展示」型区块的完整写法——属性 schema 自动生成编辑控件，渲染是一个 C# 渲染器，
        //    输出按 attrs 缓存、随被引用的活动失效；不写任何 JS
        shell.Blocks.Add(EventCard, b => b
            .Title("活动卡片")
            .Description("挑一条活动，显示标题、时间与地点。")
            .Category(BlockCategories.Widgets)
            .Icon("calendar")
            .Attribute(BlockAttributeDefinition.Ref("event", "content:" + EventType, "活动"))
            .Attribute(BlockAttributeDefinition.Boolean("showMap", "显示地图"))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { Align = ["wide", "full"], Anchor = true })
            .Cache(new BlockCache { Vary = ["attrs"], Tags = ["content:{attrs.event}"] })
            .Assets("events.css")
            .RenderWith<EventCardBlock>());

        // 10. JS 应用页：后台只出外壳、标题与一个挂载点，日历本体是插件 wwwroot 下的 ES 模块
        //（共享依赖 react 由后台的 import map 提供，所以模块里不打包副本，也不需要构建步骤）
        shell.Admin.Pages.Module(CalendarUrl, "日历", "admin/calendar.js", style: "admin/calendar.css", capability: Capabilities.Content(EventType, Capabilities.Edit));
        shell.Admin.Menu.AddChild(AdminMenuIds.ContentType(EventType), "event:calendar", "日历", CalendarUrl, order: 40, capability: Capabilities.Content(EventType, Capabilities.Edit));

        // 11. 带 JS 编辑模块的区块：这是「插件自己画编辑界面」那条路的示例（上面第 9 段的活动卡片是零 JS 的那条）。
        //     编辑模块是插件 wwwroot 下的 ES 模块，用 @netpress/editor-sdk 画画布编辑态、检查器面板与工具栏按钮；
        //     共享依赖由后台的 import map 提供，所以插件里不打包、也不需要构建步骤。
        //     缓存：输出只看属性，内容侧随「任何一条活动变了」失效（type:event 是内容存储保存时清的标签）。
        //     列表是按当前时间算的，所以还靠对象缓存的默认 TTL 收口：最多差一个 TTL，示例里够用。
        shell.Blocks.Add(Upcoming, b => b
            .Title("近期活动")
            .Description("列出接下来要开始的活动。")
            .Category(BlockCategories.Widgets)
            .Icon("calendar")
            .Attribute(BlockAttributeDefinition.Text("heading", "标题", "近期活动", maxLength: 60))
            .Attribute(BlockAttributeDefinition.WholeNumber("count", "显示条数", UpcomingBlock.DefaultCount, min: 1, max: UpcomingBlock.MaxCount))
            .Attribute(BlockAttributeDefinition.Boolean("showVenue", "显示地点", defaultValue: true))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { Align = ["wide", "full"] })
            .Cache(new BlockCache { Vary = ["attrs"], Tags = [CacheTags.Type(EventType)] })
            .Assets("events.css")
            .Editor("admin/upcoming-block.js", "admin/upcoming-block.css")
            .RenderWith<UpcomingBlock>());
    }

    /// <inheritdoc />
    public override async Task OnActivatedAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // 启用后把活动的内容能力授给编辑。授予是幂等的，所以这里不看 IsFirstActivation
        var capabilities = context.Services.GetRequiredService<ICapabilityRegistry>().ForContentType(EventType);
        if (capabilities.Count > 0)
        {
            _ = await context.Services.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Editor, capabilities, context.CancellationToken);
        }

        // 首次启用（这个站点从没启用过本插件）与再次启用（停用后又启用）区分开：首次才适合写默认数据
        var logger = context.Services.GetRequiredService<ILogger<EventsPlugin>>();
        if (context.IsFirstActivation)
        {
            Log.FirstActivated(logger);
        }
        else
        {
            Log.Activated(logger);
        }
    }

    /// <inheritdoc />
    public override Task OnUpgradedAsync(PluginLifecycleContext context, SemanticVersion from, SemanticVersion to)
    {
        ArgumentNullException.ThrowIfNull(context);
        var logger = context.Services.GetRequiredService<ILogger<EventsPlugin>>();
        Log.Upgraded(logger, from, to);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task OnUninstallingAsync(PluginLifecycleContext context, bool deleteData)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!deleteData)
        {
            return;
        }

        // 核心会删掉文档存储、设置与激活状态；插件自建的表（和它自己的迁移历史表）要插件自己删。
        // 卸载时本插件已经不在 Shell 里，自己注册的 EventsDbContext 解析不到，所以从回调给的作用域里现配一套选项
        await using var db = new EventsDbContext(context.Services.CreatePluginDbContextOptions<EventsDbContext>(context.Plugin));
        foreach (var table in new[] { db.TablePrefix + EventsDbContext.RegistrationsTable, PluginDbContext.MigrationsHistoryTableOf(EventsContracts.PluginId) })
        {
            // 表名不是用户输入：由插件 ID 常量算出来，拼进 DDL 是安全的（DROP TABLE 也不能用参数）
#pragma warning disable EF1003 // 把拼接的字符串直接插进 SQL
            _ = await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS " + table, context.CancellationToken);
#pragma warning restore EF1003
        }
    }

    private static bool IsValidEmail(string email) => email.Length is > 0 and <= 254
        && !email.Contains('\r', StringComparison.Ordinal) && !email.Contains('\n', StringComparison.Ordinal)
        && System.Net.Mail.MailAddress.TryCreate(email, out var parsed)
        && string.Equals(parsed.Address, email, StringComparison.Ordinal);

    /// <summary>日志用 LoggerMessage 源生成。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "活动插件首次启用")]
        public static partial void FirstActivated(ILogger logger);

        [LoggerMessage(Level = LogLevel.Information, Message = "活动插件已启用")]
        public static partial void Activated(ILogger logger);

        [LoggerMessage(Level = LogLevel.Information, Message = "活动插件从 {From} 升级到 {To}")]
        public static partial void Upgraded(ILogger logger, SemanticVersion from, SemanticVersion to);
    }
}
