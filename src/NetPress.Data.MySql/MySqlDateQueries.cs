using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Contents;
using NetPress.Data.Entities;
using NetPress.Diagnostics;
using NodaTime;

namespace NetPress.Data.MySql;

/// <summary>按站点实际使用的时区存入应用 TZDB 的区间，查询仍由数据库一次分桶。</summary>
internal sealed class MySqlDateQueries
{
    private const int MaxCachedZones = 256;
    private readonly ConcurrentDictionary<string, bool> _prepared = new(StringComparer.Ordinal);

    internal async Task<IQueryable<int>> LocalDatesAsync(NetPressDbContext database, IQueryable<IContentRow> rows, string timeZone, CancellationToken cancellationToken)
    {
        var zone = SiteTime.ZoneId(timeZone);
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(SiteTime.Version + ":" + zone)));
        var connection = database.Database.GetConnectionString()!;
        var preparedKey = connection + ":" + key;
        if (!_prepared.ContainsKey(preparedKey))
        {
            if (!await database.Set<TimeZoneIntervalRecord>().AnyAsync(value => value.ZoneKey == key, cancellationToken))
            {
                await using var lease = await new MySqlAdvisoryLock(connection).AcquireAsync("netpress:zone:" + key, cancellationToken);
                if (!await database.Set<TimeZoneIntervalRecord>().AnyAsync(value => value.ZoneKey == key, cancellationToken))
                    await InsertIntervalsAsync(database, zone, key, cancellationToken);
            }

            if (database.Database.CurrentTransaction is null && _prepared.Count < MaxCachedZones)
                _prepared.TryAdd(preparedKey, true);
        }
        return from row in rows
               from interval in database.Set<TimeZoneIntervalRecord>()
               where interval.ZoneKey == key && (row.PublishedAt ?? row.CreatedAt) >= interval.Start &&
                   (interval.End == null || (row.PublishedAt ?? row.CreatedAt) < interval.End)
               select ContentDateFunctions.LocalDateAtOffset(row.PublishedAt ?? row.CreatedAt, interval.OffsetSeconds);
    }

    private static async Task InsertIntervalsAsync(NetPressDbContext database, string zone, string key, CancellationToken cancellationToken)
    {
        var minimum = Instant.FromDateTimeUtc(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc));
        var maximum = Instant.FromDateTimeUtc(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc));
        var intervals = DateTimeZoneProviders.Tzdb[zone].GetZoneIntervals(new Interval(minimum, maximum));
        await using var transaction = database.Database.CurrentTransaction is null ? await database.Database.BeginTransactionAsync(cancellationToken) : null;
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = database.Database.CurrentTransaction!.GetDbTransaction();
        // 分批参数化写入；不调用 SaveChanges，避免提交调用者尚未保存的实体。
        foreach (var batch in intervals.Chunk(256))
        {
            command.Parameters.Clear();
            var sql = new StringBuilder("INSERT IGNORE INTO __netpress_time_zone_intervals (zone_key, `start`, `end`, offset_seconds) VALUES ");
            foreach (var (index, interval) in batch.Index())
            {
                if (index != 0)
                    sql.Append(',');
                sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"(@z{index}, @s{index}, @e{index}, @o{index})");
                Add("@z" + index, key);
                Add("@s" + index, interval.HasStart && interval.Start > minimum ? interval.Start.ToDateTimeUtc() : minimum.ToDateTimeUtc());
                Add("@e" + index, interval.HasEnd && interval.End < maximum ? interval.End.ToDateTimeUtc() : DBNull.Value);
                Add("@o" + index, interval.WallOffset.Seconds);
            }
            command.CommandText = sql.ToString();
            await command.ExecuteObservedNonQueryAsync(cancellationToken);
        }
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);

        void Add(string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
