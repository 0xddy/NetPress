using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace NetPress.Data;

/// <summary>核心模型的通用约定：snake_case 命名、UTC 时间、JSON 列类型按提供者选择。</summary>
internal static partial class ModelConventions
{
    /// <summary>Npgsql 提供者名。</summary>
    public const string PostgreSqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    /// <summary>SQLite 提供者名。</summary>
    public const string SqliteProvider = "Microsoft.EntityFrameworkCore.Sqlite";

    /// <summary>官方 MySQL 提供者名。</summary>
    public const string MySqlProvider = PluginColumnTypes.MySqlProvider;

    private static readonly ValueConverter<DateTime, DateTime> UtcConverter = new(
        static value => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime(),
        static value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static readonly ValueConverter<DateTime?, DateTime?> UtcNullableConverter = new(
        static value => value.HasValue ? (value.Value.Kind == DateTimeKind.Utc ? value.Value : value.Value.ToUniversalTime()) : null,
        static value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null);

    /// <summary>把所有列名、主键、外键、索引名转成 snake_case；表名由各实体显式指定。</summary>
    public static void UseSnakeCaseNames(this ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }

            foreach (var key in entity.GetKeys())
            {
                key.SetName(ToSnakeCase(key.GetName()!));
            }

            foreach (var foreignKey in entity.GetForeignKeys())
            {
                foreignKey.SetConstraintName(ToSnakeCase(foreignKey.GetConstraintName()!));
            }

            foreach (var index in entity.GetIndexes())
            {
                index.SetDatabaseName(ToSnakeCase(index.GetDatabaseName()!));
            }
        }
    }

    /// <summary>
    /// 时间一律 UTC：PostgreSQL 的 <c>timestamptz</c> 本来就要求 UTC；SQLite 存成文本，读回来的 <see cref="DateTime.Kind"/> 是 Unspecified，
    /// 这里统一标成 UTC，上层不用区分数据库。
    /// </summary>
    public static void UseUtcDateTimes(this ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                if (property.ClrType == typeof(DateTime))
                {
                    property.SetValueConverter(UtcConverter);
                }
                else if (property.ClrType == typeof(DateTime?))
                {
                    property.SetValueConverter(UtcNullableConverter);
                }
            }
        }
    }

    /// <summary>JSON 列的类型：PostgreSQL 用 <c>jsonb</c>，MySQL 用 <c>json</c>，SQLite 用 <c>TEXT</c>。</summary>
    /// <param name="providerName">EF 提供者名。</param>
    /// <returns>列类型。</returns>
    public static string JsonColumnType(string? providerName) => PluginColumnTypes.JsonFor(providerName);

    /// <summary><c>PrimaryUrl</c> → <c>primary_url</c>，<c>PK_sites</c> → <c>pk_sites</c>。</summary>
    /// <param name="name">PascalCase 名。</param>
    /// <returns>snake_case 名。</returns>
    public static string ToSnakeCase(string name) => SnakeCaseBoundary().Replace(name, "$1_$2").ToLowerInvariant();

    [GeneratedRegex("([a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex SnakeCaseBoundary();
}
