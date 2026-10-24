using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Samples.Events.Contracts;
using NetPress.Samples.Events.Data;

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

    /// <summary>
    /// 查「即将开始」的活动：已发布、开始时间不早于当前时间，按开始时间正序。
    /// 本接口、<c>{% upcoming_events %}</c> 与「近期活动」区块共用这一份查询（区块还要用 venue 字段，所以给的是内容本身）。
    /// </summary>
    /// <param name="services">当前作用域的服务。</param>
    /// <param name="take">取多少条；收敛到 1 到 <see cref="MaxLimit"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>活动；没装内容子系统时为空列表。</returns>
    internal static async Task<IReadOnlyList<Content>> QueryUpcomingAsync(IServiceProvider services, int take, CancellationToken cancellationToken)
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

        return (await store.QueryAsync(query, cancellationToken)).Items;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EventSummary>> UpcomingAsync(int take, CancellationToken cancellationToken = default)
    {
        var items = await QueryUpcomingAsync(services, take, cancellationToken);
        if (items.Count == 0)
        {
            return [];
        }

        var router = services.GetRequiredService<IPermalinkRouter>();
        return [.. items.Select(c => new EventSummary(c.Id, c.Title, router.PermalinkFor(c) ?? "#", UpcomingEvents.Time(c.Fields, EventsPlugin.StartsAtField) ?? c.UpdatedAt))];
    }

    /// <inheritdoc />
    public async Task<int> RegisterAsync(string eventSlug, string name, string email, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventSlug);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        // 报名存在插件自己的表里（EventsDbContext），不走内容存储
        var db = services.GetRequiredService<EventsDbContext>();
        var slug = eventSlug.Trim();
        var address = email.Trim().ToLowerInvariant();

        // (活动, 邮箱) 上有唯一索引：重复报名不新增，只更新姓名
        var existing = await db.Registrations.FirstOrDefaultAsync(r => r.EventSlug == slug && r.Email == address, cancellationToken);
        if (existing is null)
        {
            db.Registrations.Add(new EventRegistration
            {
                EventSlug = slug,
                Name = name.Trim(),
                Email = address,
                RegisteredAt = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime,
            });
        }
        else
        {
            existing.Name = name.Trim();
        }

        _ = await db.SaveChangesAsync(cancellationToken);
        return await db.Registrations.CountAsync(r => r.EventSlug == slug, cancellationToken);
    }
}
