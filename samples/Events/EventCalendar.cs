using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Samples.Events.Contracts;

namespace NetPress.Samples.Events;

/// <summary>
/// <see cref="IEventCalendar"/> 的实现：一次查询，接口、<c>{% upcoming_events %}</c> 与依赖本插件的其他插件共用。
/// 在 <see cref="EventsPlugin.ConfigureServices"/> 里按作用域注册。
/// </summary>
/// <remarks>
/// 依赖从 <see cref="IServiceProvider"/> 现取而不是构造注入：这样只装了内核、没装内容子系统的宿主
/// （比如只测插件加载的夹具）也能解析本服务，拿到的是空列表而不是容器校验失败。
/// </remarks>
/// <param name="services">当前作用域的服务。</param>
internal sealed class EventCalendar(IServiceProvider services) : IEventCalendar
{
    /// <summary>默认取多少条。</summary>
    public const int DefaultLimit = 10;

    /// <summary>最多取多少条。</summary>
    public const int MaxLimit = 20;

    /// <inheritdoc />
    public async Task<IReadOnlyList<EventSummary>> UpcomingAsync(int take, CancellationToken cancellationToken = default)
    {
        if (services.GetService<IContentStore>() is not { } store)
        {
            return [];
        }

        // 时间一律从 TimeProvider 取；starts_at 是可查询字段，过滤与排序都交给查询
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var query = ContentQuery.For(EventsPlugin.EventType)
            .WithStatus(ContentStatus.Published)
            .WhereField(EventsPlugin.StartsAtField, FieldOp.GreaterOrEqual, now)
            .OrderByFieldValue(EventsPlugin.StartsAtField)
            .Paged(1, Math.Clamp(take, 1, MaxLimit));

        var page = await store.QueryAsync(query, cancellationToken);
        var router = services.GetRequiredService<IPermalinkRouter>();
        return [.. page.Items.Select(c => new EventSummary(c.Id, c.Title, router.PermalinkFor(c) ?? "#", UpcomingEvents.Time(c.Fields, EventsPlugin.StartsAtField) ?? c.UpdatedAt))];
    }
}
