using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NetPress.Data.Sqlite;

/// <summary>每个连接只注册一次内容函数；命令阶段同时覆盖已打开的外部连接。</summary>
internal sealed class SqliteContentFunctions : DbCommandInterceptor
{
    internal static readonly SqliteContentFunctions Instance = new();
    private readonly ConditionalWeakTable<SqliteConnection, object> _registered = new();

    public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
    {
        if (result.Connection is SqliteConnection connection)
        {
            EnsureRegistered(connection);
        }
        return result;
    }

    internal void EnsureRegistered(SqliteConnection connection)
    {
        _registered.GetValue(connection, static value =>
        {
            value.CreateFunction<string, string, int>("np_local_date", static (utc, zone) =>
                ContentDateFunctions.LocalDate(DateTime.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal), zone), isDeterministic: true);
            value.CreateFunction<string?, string?>("np_search_fold", ContentSearchFunctions.Fold, isDeterministic: true);
            return new object();
        });
    }
}
