using Microsoft.EntityFrameworkCore;
using NetPress.Data.Entities;

namespace NetPress.Data;

/// <summary>
/// 核心 <see cref="DbContext"/>：站点设置、设置、站点描述、内容、字段索引；修订、术语等表随阶段 3 后几周加入。
/// 约定：表名与列名 snake_case、时间只存 UTC、JSON 列按提供者选 <c>jsonb</c> 或 <c>TEXT</c>、
/// 保存时自动填时间戳并递增乐观并发版本号。单站点：没有站点维度的列。
/// </summary>
public sealed class NetPressDbContext(DbContextOptions<NetPressDbContext> options, TimeProvider timeProvider) : DbContext(options)
{
    /// <summary>站点设置，只有一行。</summary>
    public DbSet<SiteRecord> Sites => Set<SiteRecord>();

    /// <summary>设置，每组一行。</summary>
    public DbSet<SettingRecord> Settings => Set<SettingRecord>();

    /// <summary>站点描述，只有一行。</summary>
    public DbSet<ShellDescriptorRecord> ShellDescriptors => Set<ShellDescriptorRecord>();

    /// <summary>内容。</summary>
    public DbSet<ContentRecord> Contents => Set<ContentRecord>();

    /// <summary>可查询字段的索引行。</summary>
    public DbSet<ContentFieldIndexRecord> ContentFieldIndex => Set<ContentFieldIndexRecord>();

    /// <inheritdoc />
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <inheritdoc />
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        var json = ModelConventions.JsonColumnType(Database.ProviderName);

        modelBuilder.Entity<SiteRecord>(site =>
        {
            site.ToTable("sites");
            site.HasKey(static s => s.Id);
            site.Property(static s => s.Id).ValueGeneratedOnAdd();
            site.Property(static s => s.Uid).IsRequired();
            site.HasIndex(static s => s.Uid).IsUnique();
            site.Property(static s => s.Name).HasMaxLength(200).IsRequired();
            site.Property(static s => s.Description).HasMaxLength(1000);
            site.Property(static s => s.PrimaryUrl).HasMaxLength(500).IsRequired();
            site.Property(static s => s.Locale).HasMaxLength(20).IsRequired();
            site.Property(static s => s.TimeZone).HasMaxLength(100).IsRequired();
            site.Property(static s => s.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<SettingRecord>(setting =>
        {
            setting.ToTable("settings");
            setting.HasKey(static s => s.Key);
            setting.Property(static s => s.Key).HasMaxLength(200);
            setting.Property(static s => s.Value).HasColumnType(json).IsRequired();
            setting.Property(static s => s.Owner).HasMaxLength(100);
            setting.Property(static s => s.Version).IsConcurrencyToken();
            setting.HasIndex(static s => s.Owner);
        });

        modelBuilder.Entity<ShellDescriptorRecord>(descriptor =>
        {
            descriptor.ToTable("shell_descriptors");
            descriptor.HasKey(static d => d.Id);
            descriptor.Property(static d => d.Id).ValueGeneratedNever();
            descriptor.Property(static d => d.Plugins).HasColumnType(json).IsRequired();
            descriptor.Property(static d => d.Theme).HasMaxLength(100);
            descriptor.Property(static d => d.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<ContentRecord>(content =>
        {
            content.ToTable("contents");
            content.HasKey(static c => c.Id);
            content.Property(static c => c.Id).ValueGeneratedOnAdd();
            content.Property(static c => c.Uid).IsRequired();
            content.HasIndex(static c => c.Uid).IsUnique();
            content.Property(static c => c.Type).HasMaxLength(50).IsRequired();
            content.Property(static c => c.Status).HasMaxLength(20).IsRequired();
            content.Property(static c => c.Slug).HasMaxLength(200).IsRequired();
            content.Property(static c => c.Title).HasMaxLength(500).IsRequired();
            content.Property(static c => c.Excerpt).HasMaxLength(2000);
            content.Property(static c => c.Body).HasColumnType(json).IsRequired();
            content.Property(static c => c.Fields).HasColumnType(json).IsRequired();
            content.Property(static c => c.Template).HasMaxLength(100);
            content.Property(static c => c.Locale).HasMaxLength(20).IsRequired();
            content.Property(static c => c.Version).IsConcurrencyToken();
            content.HasIndex(static c => new { c.Type, c.Slug }).IsUnique();
            content.HasIndex(static c => new { c.Type, c.Status, c.PublishedAt });
            content.HasIndex(static c => c.ParentId);
            content.HasIndex(static c => c.AuthorId);
        });

        modelBuilder.Entity<ContentFieldIndexRecord>(index =>
        {
            index.ToTable("content_field_index");
            index.HasKey(static i => i.Id);
            index.Property(static i => i.Id).ValueGeneratedOnAdd();
            index.Property(static i => i.Type).HasMaxLength(50).IsRequired();
            index.Property(static i => i.Field).HasMaxLength(60).IsRequired();
            index.Property(static i => i.ValueText).HasMaxLength(500);
            index.Property(static i => i.ValueNumber).HasPrecision(28, 8);
            if (Database.ProviderName == ModelConventions.SqliteProvider)
            {
                // SQLite 没有 decimal 列：EF 存成 TEXT 后不能比较、排序；索引列改存 REAL（double），比较与排序走原生数值
                index.Property(static i => i.ValueNumber).HasConversion<double?>();
            }

            index.HasOne<ContentRecord>().WithMany().HasForeignKey(static i => i.ContentId).OnDelete(DeleteBehavior.Cascade);
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueText });
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueNumber });
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueTime });
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueRef });
            index.HasIndex(static i => i.ContentId);
        });

        modelBuilder.UseSnakeCaseNames();
        modelBuilder.UseUtcDateTimes();
    }

    /// <summary>新增的实体填创建时间，修改的实体更新时间并递增版本号。</summary>
    private void StampChanges()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (entry.Entity is ITimestamped timestamped)
            {
                if (entry.State == EntityState.Added)
                {
                    timestamped.CreatedAt = now;
                }

                timestamped.UpdatedAt = now;
            }

            if (entry.State == EntityState.Modified && entry.Entity is IVersioned versioned)
            {
                // 乐观并发：UPDATE 带着读到的旧版本号作条件，同时写入新版本号
                var property = entry.Property(nameof(IVersioned.Version));
                property.OriginalValue = versioned.Version;
                versioned.Version++;
            }
        }
    }
}
