using System.Linq.Expressions;
using NetPress.Data;
using NetPress.Routing;
using NetPress.Settings;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    private async Task<ContentQuery> ResolveWeekAsync(ContentQuery query, CancellationToken cancellationToken)
    {
        if (query.Week is null || query.WeekStart is not null)
            return query;
        var settings = _general is null ? new GeneralSettings() : await _general.GetAsync(cancellationToken);
        return query with { WeekStart = settings.WeekStart };
    }

    private static Expression<Func<IContentRow, bool>> WeekPredicate(int year, int week, DayOfWeek weekStart, string zone)
    {
        var days = DateArchive.WeekDays(year, week, weekStart);
        var row = Expression.Parameter(typeof(IContentRow), "row");
        Expression body = Expression.Constant(false);
        for (var index = 0; index < days.Count; index++)
        {
            var start = days[index];
            var end = start;
            while (index + 1 < days.Count && days[index + 1].DayNumber == end.DayNumber + 1)
                end = days[++index];
            var from = start == DateOnly.MinValue ? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc) : SiteTime.StartUtc(start, zone);
            DateTime? until = end == DateOnly.MaxValue ? null : SiteTime.StartUtc(end.AddDays(1), zone);
            Expression<Func<IContentRow, bool>> range = value =>
                value.PublishedAt >= from && (!until.HasValue || value.PublishedAt < until.Value) ||
                value.PublishedAt == null && value.CreatedAt >= from && (!until.HasValue || value.CreatedAt < until.Value);
            body = Expression.OrElse(body, Expression.Invoke(range, row));
        }
        return Expression.Lambda<Func<IContentRow, bool>>(body, row);
    }
}
