using System.Data;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace NetPress.Data;

/// <summary>内容日期分组的跨提供者函数；数据库只返回本地日期键，不读取正文。</summary>
public static class ContentDateFunctions
{
    /// <summary>把 UTC 时刻转换为 YYYYMMDD 本地日期键；SQL 中由数据库提供者映射。</summary>
    /// <param name="utc">UTC 时刻。</param>
    /// <param name="timeZone">系统时区标识。</param>
    /// <returns>年乘一万、月乘一百加日。</returns>
    public static int LocalDate(DateTime utc, string timeZone)
    {
        var local = SiteTime.LocalClock(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), timeZone);
        return local.Year * 10000 + local.Month * 100 + local.Day;
    }

    internal static void Configure(ModelBuilder builder, string? provider)
    {
        var function = builder.HasDbFunction(typeof(ContentDateFunctions).GetMethod(nameof(LocalDate))!).HasName("np_local_date");
        if (provider != ModelConventions.PostgreSqlProvider)
            return;
        // PostgreSQL 直接使用原生时区函数，不安装数据库函数或增加持久化列。
        var text = new StringTypeMapping("text", DbType.String);
        var timestamp = new DateTimeTypeMapping("timestamp without time zone", DbType.DateTime);
        var integer = new IntTypeMapping("integer");
        function.HasTranslation(args =>
        {
            var zoned = new SqlFunctionExpression("timezone", [args[1], args[0]], true, [true, true], typeof(DateTime), timestamp);
            var upper = new SqlFunctionExpression("least", [zoned, new SqlConstantExpression(new DateTime(9999, 12, 31), timestamp)], true, [true, true], typeof(DateTime), timestamp);
            var bounded = new SqlFunctionExpression("greatest", [upper, new SqlConstantExpression(DateTime.MinValue, timestamp)], true, [true, true], typeof(DateTime), timestamp);
            var formatted = new SqlFunctionExpression("to_char", [bounded, new SqlConstantExpression("YYYYMMDD", text)], true, [true, false], typeof(string), text);
            return new SqlUnaryExpression(ExpressionType.Convert, formatted, typeof(int), integer);
        });
    }
}
