using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Data;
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

        // 时间一律从 TimeProvider 取；starts_at 是可查询字段，过滤与排序都交给查询，再过滤受密码保护的活动。
        var limit = Math.Clamp(take, 1, MaxLimit);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var baseQuery = ContentQuery.For(EventsPlugin.EventType)
            .WithStatus(ContentStatus.Published)
            .WhereField(EventsPlugin.StartsAtField, FieldOp.GreaterOrEqual, now)
            .OrderByFieldValue(EventsPlugin.StartsAtField) with
        {
            VisitorVisibility = true,
        };
        var items = new List<Content>(limit);
        for (var pageNumber = 1; items.Count < limit; pageNumber++)
        {
            var page = await store.QueryAsync(baseQuery.Paged(pageNumber, limit), cancellationToken);
            foreach (var item in page.Items)
            {
                if (!item.IsProtected)
                {
                    items.Add(item);
                    if (items.Count == limit)
                        break;
                }
            }
            if (!page.HasNext || page.Items.Count == 0)
                break;
        }
        return items;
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
        var trimmedName = name.Trim();
        var address = email.Trim().ToLowerInvariant();
        if (slug.Length is 0 or > 200)
            throw new ArgumentException("活动标识长度不能超过 200。", nameof(eventSlug));
        if (trimmedName.Length is 0 or > 200)
            throw new ArgumentException("姓名长度不能超过 200。", nameof(name));
        if (address.Length is 0 or > 200)
            throw new ArgumentException("邮箱长度不能超过 200。", nameof(email));

        // (活动, 邮箱) 上有唯一索引：重复报名不新增，只更新姓名
        var pluginDatabase = services.GetRequiredService<IPluginDatabase>();
        var existing = await db.Registrations.FirstOrDefaultAsync(r => r.EventSlug == slug && r.Email == address, cancellationToken);
        if (existing is null)
        {
            var added = new EventRegistration
            {
                EventSlug = slug,
                Name = trimmedName,
                Email = address,
                RegisteredAt = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime,
            };
            db.Registrations.Add(added);
            try
            {
                _ = await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (pluginDatabase.IsUniqueViolation(ex))
            {
                db.Entry(added).State = EntityState.Detached;
                var raced = await db.Registrations.FirstOrDefaultAsync(r => r.EventSlug == slug && r.Email == address, cancellationToken);
                if (raced is null)
                    throw;
                raced.Name = trimmedName;
                _ = await db.SaveChangesAsync(cancellationToken);
            }
        }
        else
        {
            existing.Name = trimmedName;
            _ = await db.SaveChangesAsync(cancellationToken);
        }

        return await db.Registrations.CountAsync(r => r.EventSlug == slug, cancellationToken);
    }
}
