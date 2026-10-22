using Microsoft.EntityFrameworkCore;
using NetPress.Data.Entities;

namespace NetPress.Data;

/// <summary>
/// 核心 <see cref="DbContext"/>：站点设置、设置、站点描述；内容相关的表从阶段 2 第 3 周起加入。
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
