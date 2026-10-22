namespace NetPress.Samples.Events.Contracts;

/// <summary>
/// 「即将开始的活动」。由 Events 示例插件实现并以作用域服务注册；依赖它的插件从当前作用域解析本接口，
/// 不需要知道活动是怎么存的。
/// </summary>
/// <remarks>
/// 这是 Events 清单 <c>exports</c> 里唯一的契约程序集。依赖方只在编译期引用本程序集（<c>Private=false</c>，
/// 不复制到自己的输出），运行期由内核把本程序集名解析到 Events 的加载上下文里那一份——两边看到的是同一个
/// <see cref="Type"/>，所以从容器里取出来的实现能直接转成 <see cref="IEventCalendar"/>。
/// </remarks>
public interface IEventCalendar
{
    /// <summary>取即将开始的活动：已发布、开始时间不早于当前时间，按开始时间正序。</summary>
    /// <param name="take">取多少条；实现会收敛到自己的上限。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>活动；没有即将开始的活动时为空列表。</returns>
    Task<IReadOnlyList<EventSummary>> UpcomingAsync(int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// 报名：往插件自己的表里写一条（同一活动同一邮箱是幂等的，只更新姓名），返回该活动当前的报名数。
    /// </summary>
    /// <param name="eventSlug">活动的 slug。</param>
    /// <param name="name">报名人姓名。</param>
    /// <param name="email">报名人邮箱（大小写无关）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>该活动的报名数。</returns>
    Task<int> RegisterAsync(string eventSlug, string name, string email, CancellationToken cancellationToken = default);
}

/// <summary>日历给出的一条活动。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="Title">标题。</param>
/// <param name="Url">固定链接。</param>
/// <param name="StartsAt">开始时间。</param>
public sealed record EventSummary(long Id, string Title, string Url, DateTimeOffset StartsAt);

/// <summary>契约里的常量。</summary>
public static class EventsContracts
{
    /// <summary>导出本契约的插件 ID；依赖方在清单的 <c>dependencies</c> 里写它。</summary>
    public const string PluginId = "netpress.samples.events";
}
