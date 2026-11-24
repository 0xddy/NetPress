using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace NetPress.Data;

/// <summary>
/// 插件自建表用的 <see cref="DbContext"/> 基类（15「数据与迁移」第 4 级）：表名自动加插件前缀（<c>acme_events_</c>），
/// 迁移历史表独立（<c>__efmigrations_acme_events</c>），EF 的内部服务容器不走静态缓存以便插件程序集能被回收。
/// 用 <c>services.AddPluginDbContext&lt;T&gt;(context)</c> 登记，迁移在 Shell 构建时自动执行。
/// </summary>
public abstract partial class PluginDbContext : DbContext
{
    /// <summary>创建上下文。</summary>
    /// <param name="options">由 <c>AddPluginDbContext</c> 配置的选项。</param>
    protected PluginDbContext(DbContextOptions options)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(options);
        PluginId = options.FindExtension<PluginDbContextOptionsExtension>()?.PluginId ?? "";
        TablePrefix = PluginId.Length == 0 ? "" : TablePrefixOf(PluginId);
    }

    /// <summary>所属插件 ID；直接 <c>new</c> 出来（设计时）为空。</summary>
    public string PluginId { get; }

    /// <summary>表名前缀。</summary>
    public string TablePrefix { get; }

    /// <summary>插件 ID 对应的表名前缀：<c>acme.events</c> → <c>acme_events_</c>。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>前缀。</returns>
    public static string TablePrefixOf(string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        return pluginId.Replace('.', '_').Replace('-', '_') + "_";
    }

    /// <summary>迁移历史表名：<c>__efmigrations_acme_events</c>。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>表名。</returns>
    public static string MigrationsHistoryTableOf(string pluginId) => "__efmigrations_" + TablePrefixOf(pluginId).TrimEnd('_');

    /// <summary>列名、主键 / 外键 / 索引名是否自动转成 snake_case（和核心表一致）；显式起过名的不动。默认开。</summary>
    protected virtual bool UseSnakeCaseNames => true;

    /// <summary>注册模型定型约定：自动为实体表名加插件前缀并套 snake_case，即使子类未在 <c>OnModelCreating</c> 末尾手动调用 <see cref="ApplyConventions"/>。</summary>
    /// <param name="configurationBuilder">约定配置构建器。</param>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new PluginNamingConvention(this));
    }

    /// <summary>给每个实体的表名加前缀并套命名约定；子类重写时先调用 <c>base.OnModelCreating</c>，配置完自己的实体后可再调一次 <see cref="ApplyConventions"/>（重复调无副作用）。</summary>
    /// <param name="modelBuilder">模型构建器。</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        ApplyConventions(modelBuilder);
    }

    /// <summary>给模型里还没加前缀的表加上插件前缀，再把没显式起名的列、键、索引转成 snake_case（可幂等调用）。</summary>
    /// <param name="modelBuilder">模型构建器。</param>
    protected void ApplyConventions(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ApplyNamingConventions(modelBuilder.Model);
    }

    private void ApplyNamingConventions(IMutableModel model)
    {
        foreach (var entity in model.GetEntityTypes())
        {
            // 与主表同表拆分的 Owned 实体不单独改名，避免多个同类型拥有属性发生列名冲突；显式映射到独立表的 Owned 实体仍套用约定
            if (entity.IsOwned() && entity.FindAnnotation("Relational:TableName") is null)
            {
                continue;
            }

            var table = entity.GetTableName();
            if (TablePrefix.Length > 0 && table is not null && !table.StartsWith(TablePrefix, StringComparison.Ordinal))
            {
                entity.SetTableName(TablePrefix + table);
            }

            if (!UseSnakeCaseNames)
            {
                continue;
            }

            foreach (var property in entity.GetProperties())
            {
                if (property.FindAnnotation("Relational:ColumnName") is null)
                {
                    property.SetColumnName(ToSnakeCase(property.Name));
                }
            }

            foreach (var key in entity.GetKeys())
            {
                if (key.FindAnnotation("Relational:Name") is null && key.GetName() is { } name)
                {
                    key.SetName(ToSnakeCase(name));
                }
            }

            foreach (var foreignKey in entity.GetForeignKeys())
            {
                if (foreignKey.FindAnnotation("Relational:Name") is null && foreignKey.GetConstraintName() is { } name)
                {
                    foreignKey.SetConstraintName(ToSnakeCase(name));
                }
            }

            foreach (var index in entity.GetIndexes())
            {
                if (index.FindAnnotation("Relational:Name") is null && index.GetDatabaseName() is { } name)
                {
                    index.SetDatabaseName(ToSnakeCase(name));
                }
            }
        }
    }

    private sealed class PluginNamingConvention(PluginDbContext owner) : IModelFinalizingConvention
    {
        public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
        {
            owner.ApplyNamingConventions((IMutableModel)modelBuilder.Metadata);
        }
    }

    /// <summary><c>EventSlug</c> → <c>event_slug</c>，<c>PK_registrations</c> → <c>pk_registrations</c>。</summary>
    /// <param name="name">PascalCase 名。</param>
    /// <returns>snake_case 名。</returns>
    public static string ToSnakeCase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return SnakeCaseBoundary().Replace(name, "$1_$2").ToLowerInvariant();
    }

    [GeneratedRegex("([a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex SnakeCaseBoundary();
}
