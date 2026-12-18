using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    /// <inheritdoc />
    public Task<IReadOnlyList<ContentDateCount>> QueryDateCountsAsync(ContentQuery query, ContentDateUnit unit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!Enum.IsDefined(unit))
            throw new ArgumentOutOfRangeException(nameof(unit));
        var timeZone = SiteTimeZone();
        return CachedQueryAsync(query, $"dates:{unit}:{timeZone}:{SiteTime.Version}:",
            (database, intent, user, visitor, terms, ct) => ExecuteDateCountsAsync(database, intent, user, visitor, terms, unit, timeZone, ct), PublicQueryJson.Default.DateCounts, cancellationToken);
    }

    private async Task<IReadOnlyList<ContentDateCount>> ExecuteDateCountsAsync(NetPressDbContext database, ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor,
        IReadOnlyList<IReadOnlyList<long>> termIds, ContentDateUnit unit, string timeZone, CancellationToken cancellationToken)
    {
        var divisor = unit switch { ContentDateUnit.Year => 10000, ContentDateUnit.Month => 100, _ => 1 };
        var allowRawExcerptSearch = !query.SearchBody && !string.IsNullOrWhiteSpace(query.Search) && await CanSearchRawExcerptAsync(query, user, visitor, cancellationToken);
        var rows = BuildRows(database, query, user, termIds, applyStatuses: true, ParseBodySearch(query), visitor, allowRawExcerptSearch);
        var dates = await database.Dialect.LocalDatesAsync(database, rows, timeZone, cancellationToken);
        var values = await DatabaseDialect.DateBuckets(dates, divisor)
            .GroupBy(static date => date).Select(static group => new { Key = group.Key, Count = group.Count() })
            .OrderByDescending(static bucket => bucket.Key).ToListAsync(cancellationToken);
        return [.. values.Select(value => new ContentDateCount(unit switch
        {
            ContentDateUnit.Year => new DateOnly(value.Key, 1, 1),
            ContentDateUnit.Month => new DateOnly(value.Key / 100, value.Key % 100, 1),
            _ => new DateOnly(value.Key / 10000, value.Key / 100 % 100, value.Key % 100),
        }, value.Count))];
    }
}
