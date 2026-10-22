using Microsoft.EntityFrameworkCore;
using NetPress.Data;

namespace NetPress.Samples.Events.Data;

/// <summary>一条活动报名。</summary>
public sealed class EventRegistration
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>活动的 slug（内容的固定链接段）。</summary>
    public string EventSlug { get; set; } = "";

    /// <summary>报名人姓名。</summary>
    public string Name { get; set; } = "";

    /// <summary>报名人邮箱；同一活动同一邮箱只记一条（唯一索引）。</summary>
    public string Email { get; set; } = "";

    /// <summary>报名时间（UTC）。</summary>
    public DateTime RegisteredAt { get; set; }

    /// <summary>附加信息，JSON 列（问卷答案之类，不参与查询）。</summary>
    public string? Extra { get; set; }
}

/// <summary>
/// Events 示例插件自己的表（15「数据与迁移」第 4 级）：继承 <see cref="PluginDbContext"/>，
/// 表名由基类加插件前缀（<c>registrations</c> → <c>netpress_samples_events_registrations</c>），
/// 迁移历史表也独立（<c>__efmigrations_netpress_samples_events</c>）。
/// </summary>
/// <remarks>
/// 迁移只有一套（<c>Data/Migrations</c>），列类型按当时的提供者选：JSON 与时间戳用
/// <see cref="PluginColumnTypes"/> 的中立方法，其他列不写 <c>type:</c>，于是 SQLite 与 PostgreSQL 共用。
/// 由 <see cref="EventsPlugin.ConfigureServices"/> 里的 <c>services.AddPluginDbContext&lt;EventsDbContext&gt;(context)</c>
/// 登记，Shell 构建的迁移步会在分布式锁里执行 <c>Database.MigrateAsync</c>。
/// </remarks>
/// <param name="options">由 <c>AddPluginDbContext</c> 配置的选项。</param>
public sealed class EventsDbContext(DbContextOptions<EventsDbContext> options) : PluginDbContext(options)
{
    /// <summary>不带前缀的表名；最终表名是 <see cref="PluginDbContext.TablePrefix"/> 加它。</summary>
    public const string RegistrationsTable = "registrations";

    /// <summary>报名。</summary>
    public DbSet<EventRegistration> Registrations => Set<EventRegistration>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        var registrations = modelBuilder.Entity<EventRegistration>();
        registrations.ToTable(RegistrationsTable);
        registrations.HasKey(static r => r.Id);
        registrations.Property(static r => r.EventSlug).HasMaxLength(200).IsRequired();
        registrations.Property(static r => r.Name).HasMaxLength(200).IsRequired();
        registrations.Property(static r => r.Email).HasMaxLength(200).IsRequired();

        // JSON 列：PostgreSQL 上是 jsonb，其他提供者上是 TEXT；列名由基类转成 snake_case（event_slug、registered_at……）
        registrations.Property(static r => r.Extra).HasColumnType(PluginColumnTypes.JsonColumnType(this));

        // 同一活动同一邮箱只能有一条：重复报名是幂等的
        registrations.HasIndex(static r => new { r.EventSlug, r.Email }).IsUnique().HasDatabaseName("ix_netpress_samples_events_registrations_slug_email");

        // 自己配置过实体，所以在末尾再套一次约定：表名前缀与 snake_case（重复调无副作用）
        ApplyConventions(modelBuilder);
    }
}
