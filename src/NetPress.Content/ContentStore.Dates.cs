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
            (intent, user, visitor, terms, ct) => ExecuteDateCountsAsync(intent, user, visitor, terms, unit, timeZone, ct), PublicQueryJson.Default.DateCounts, cancellationToken);
    }

    private async Task<IReadOnlyList<ContentDateCount>> ExecuteDateCountsAsync(ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor,
        IReadOnlyList<IReadOnlyList<long>> termIds, ContentDateUnit unit, string timeZone, CancellationToken cancellationToken)
    {
        var divisor = unit switch { ContentDateUnit.Year => 10000, ContentDateUnit.Month => 100, _ => 1 };
        var rows = BuildRows(query, user, termIds, applyStatuses: true, visitor);
        var dates = await _db.Dialect.LocalDatesAsync(_db, rows, timeZone, cancellationToken);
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
