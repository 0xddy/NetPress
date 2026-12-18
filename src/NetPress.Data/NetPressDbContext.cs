using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using NetPress.Data.Entities;
using OpenIddict.EntityFrameworkCore.Models;

namespace NetPress.Data;

/// <summary>
/// 核心 <see cref="DbContext"/>：站点设置、设置、站点描述、内容、字段索引、术语与关联、修订、旧 slug、Identity 的用户与角色、用户资料、
/// 评论、菜单、媒体文件、任务；插件文档、审计等表随后加入。
/// 约定：表名与列名 snake_case、时间只存 UTC、JSON 列按提供者选 <c>jsonb</c> 或 <c>TEXT</c>、
/// 保存时自动填时间戳并递增乐观并发版本号。单站点：没有站点维度的列。
/// </summary>
public sealed class NetPressDbContext(DbContextOptions<NetPressDbContext> options, TimeProvider timeProvider) : IdentityDbContext<UserRecord, RoleRecord, long>(options)
{
    private bool _primaryCommand;

    /// <summary>当前作用域曾用于写入，或当前正在参与事务，读取须使用原主库上下文。</summary>
    public bool RequiresPrimaryRead =>
        _primaryCommand || Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null;

    internal void MarkPrimaryCommand() => _primaryCommand = true;

    /// <summary>由提供者绑定的 SQL 兼容层。</summary>
    public DatabaseDialect Dialect { get; } = DatabaseDialect.FromOptions(options);

    private List<Func<CancellationToken, Task>>? _afterBatch;

    /// <summary>当前作用域是否正位于 <see cref="SaveBatchAsync{T}"/> 管理的批处理事务内。</summary>
    public bool IsInSaveBatch => _afterBatch is not null;

    /// <summary>同一作用域内提交一组保存，并在最外层事务提交后刷新运行时和发出通知；嵌套调用复用外层事务。</summary>
    public async Task<T> SaveBatchAsync<T>(Func<CancellationToken, Task<(bool Commit, T Result)>> save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (Database.CurrentTransaction is not null)
        {
            var beforeCount = _afterBatch?.Count ?? 0;
            var nested = await save(cancellationToken);
            if (!nested.Commit && _afterBatch is not null && _afterBatch.Count > beforeCount)
            {
                _afterBatch.RemoveRange(beforeCount, _afterBatch.Count - beforeCount);
            }
            return nested.Result;
        }

        var afterCommit = new List<Func<CancellationToken, Task>>();
        T result;
        await using (var transaction = await Database.BeginTransactionAsync(cancellationToken))
        {
            _afterBatch = afterCommit;
            try
            {
                var outcome = await save(cancellationToken);
                if (!outcome.Commit)
                {
                    ChangeTracker.Clear();
                    return outcome.Result;
                }
                await transaction.CommitAsync(cancellationToken);
                result = outcome.Result;
            }
            catch
            {
                ChangeTracker.Clear();
                throw;
            }
            finally
            {
                _afterBatch = null;
            }
        }

        foreach (var action in afterCommit)
            await action(CancellationToken.None);
        return result;
    }

    /// <summary>普通保存立即通知，批量保存等到整组提交。</summary>
    public Task AfterSaveAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_afterBatch is null)
            return action(cancellationToken);
        _afterBatch.Add(action);
        return Task.CompletedTask;
    }

    /// <summary>站点设置，只有一行。</summary>
    public DbSet<SiteRecord> Sites => Set<SiteRecord>();

    /// <summary>设置，每组一行。</summary>
    public DbSet<SettingRecord> Settings => Set<SettingRecord>();

    /// <summary>站点描述，只有一行。</summary>
    public DbSet<ShellDescriptorRecord> ShellDescriptors => Set<ShellDescriptorRecord>();

    /// <summary>内容。</summary>
    public DbSet<ContentRecord> Contents => Set<ContentRecord>();

    /// <summary>在当前写事务内锁定内容，串行处理同一篇文章上可能尚不存在的自动保存。</summary>
    /// <param name="id">内容 ID。</param>
    /// <param name="type">内容类型。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在指定类型的内容。</returns>
    public async Task<bool> LockContentForAutosaveAsync(long id, string type, CancellationToken cancellationToken)
    {
        if (Dialect.LockContentForUpdate(id, type) is { } sql)
        {
            // 锁父行，不改正文或版本；其他宿主的自动保存、正式更新和删除都与这把锁互斥。
            var rows = await Database.SqlQuery<long>(sql).ToListAsync(cancellationToken);
            return rows.Count != 0;
        }

        // SQLite 的 EF 写事务在 BEGIN IMMEDIATE 时已取得写锁。
        return await Contents.AsNoTracking().AnyAsync(c => c.Id == id && c.Type == type, cancellationToken);
    }

    /// <summary>可查询字段的索引行。</summary>
    public DbSet<ContentFieldIndexRecord> ContentFieldIndex => Set<ContentFieldIndexRecord>();

    /// <summary>全文检索派生索引行。</summary>
    public DbSet<SearchDocumentRecord> SearchDocuments => Set<SearchDocumentRecord>();

    /// <summary>术语。</summary>
    public DbSet<TermRecord> Terms => Set<TermRecord>();

    /// <summary>在当前写事务内锁定术语并返回其最新已提交版本号，避免 MySQL REPEATABLE READ 快照读到旧版本。</summary>
    /// <param name="id">术语 ID。</param>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>锁定行的最新版本号；不存在指定分类法的术语时为 <see langword="null"/>。</returns>
    public async Task<int?> LockTermForUpdateAsync(long id, string taxonomy, CancellationToken cancellationToken)
    {
        if (Dialect.LockTermForUpdate(id, taxonomy) is { } sql)
        {
            var rows = await Database.SqlQuery<int>(sql).ToListAsync(cancellationToken);
            return rows.Count == 0 ? null : rows[0];
        }

        // SQLite 的 EF 写事务在 BEGIN IMMEDIATE 时已取得写锁。
        return await Terms.AsNoTracking()
            .Where(t => t.Id == id && t.Taxonomy == taxonomy)
            .Select(static t => (int?)t.Version)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>术语可查询字段的索引行。</summary>
    public DbSet<TermFieldIndexRecord> TermFieldIndex => Set<TermFieldIndexRecord>();

    /// <summary>直接向 <c>term_field_index</c> 写入索引行，不经由 <see cref="ChangeTracker"/>，避免附带提交当前上下文上无关的待保存实体。</summary>
    /// <param name="rows">待写入的索引行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task InsertTermFieldIndexAsync(IReadOnlyList<TermFieldIndexRecord> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return;
        }

        var sqlite = Database.ProviderName == ModelConventions.SqliteProvider;
        foreach (var row in rows)
        {
            var valueTime = row.ValueTime is { } dt
                ? (dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime())
                : (DateTime?)null;
            if (sqlite)
            {
                var valueNumber = row.ValueNumber is { } number ? (double?)number : null;
                await Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO term_field_index (term_id, taxonomy, field, value_text, value_number, value_time, value_ref)
                    VALUES ({row.TermId}, {row.Taxonomy}, {row.Field}, {row.ValueText}, {valueNumber}, {valueTime}, {row.ValueRef})
                    """,
                    cancellationToken);
            }
            else
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO term_field_index (term_id, taxonomy, field, value_text, value_number, value_time, value_ref)
                    VALUES ({row.TermId}, {row.Taxonomy}, {row.Field}, {row.ValueText}, {row.ValueNumber}, {valueTime}, {row.ValueRef})
                    """,
                    cancellationToken);
            }
        }
    }

    /// <summary>内容与术语的关联。</summary>
    public DbSet<ContentTermRecord> ContentTerms => Set<ContentTermRecord>();

    /// <summary>修订与自动保存。</summary>
    public DbSet<ContentRevisionRecord> ContentRevisions => Set<ContentRevisionRecord>();

    /// <summary>旧 slug。</summary>
    public DbSet<ContentSlugHistoryRecord> ContentSlugHistory => Set<ContentSlugHistoryRecord>();

    /// <summary>用户资料。</summary>
    public DbSet<UserProfileRecord> UserProfiles => Set<UserProfileRecord>();

    /// <summary>评论。</summary>
    public DbSet<CommentRecord> Comments => Set<CommentRecord>();

    /// <summary>菜单。</summary>
    public DbSet<MenuRecord> Menus => Set<MenuRecord>();

    /// <summary>菜单项。</summary>
    public DbSet<MenuItemRecord> MenuItems => Set<MenuItemRecord>();

    /// <summary>媒体文件。</summary>
    public DbSet<MediaFileRecord> MediaFiles => Set<MediaFileRecord>();

    /// <summary>任务。</summary>
    public DbSet<JobRecord> Jobs => Set<JobRecord>();

    /// <summary>个人访问令牌。</summary>
    public DbSet<AccessTokenRecord> AccessTokens => Set<AccessTokenRecord>();

    /// <summary>模板覆盖。</summary>
    public DbSet<ThemeTemplateRecord> ThemeTemplates => Set<ThemeTemplateRecord>();

    /// <summary>区域内容。</summary>
    public DbSet<ThemeRegionRecord> ThemeRegions => Set<ThemeRegionRecord>();

    /// <summary>插件激活状态。</summary>
    public DbSet<PluginStateRecord> PluginStates => Set<PluginStateRecord>();

    /// <summary>插件文档存储。</summary>
    public DbSet<DocumentRecord> Documents => Set<DocumentRecord>();

    /// <summary>共享存储里的插件包。</summary>
    public DbSet<PluginPackageRecord> PluginPackages => Set<PluginPackageRecord>();

    /// <summary>多节点主题同步所需的共享安装记录。</summary>
    public DbSet<ThemePackageGenerationRecord> ThemePackageGenerations => Set<ThemePackageGenerationRecord>();

    /// <summary>多节点插件覆盖包同步与移除收敛所需的代次记录。</summary>
    public DbSet<PluginPackageGenerationRecord> PluginPackageGenerations => Set<PluginPackageGenerationRecord>();

    /// <summary>审计日志。</summary>
    public DbSet<AuditRecord> AuditLog => Set<AuditRecord>();

    /// <inheritdoc />
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var stamped = StampChanges();
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch
        {
            RevertVersionStamps(stamped);
            throw;
        }
    }

    /// <inheritdoc />
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var stamped = StampChanges();
        try
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        catch
        {
            RevertVersionStamps(stamped);
            throw;
        }
    }

    /// <summary>执行 <c>SaveChangesAsync(acceptAllChangesOnSuccess: false)</c> 并返回本次递增版本号的精准快照，供提交或保存点回滚时恢复。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本次保存加戳的版本号快照；若底层保存失败已自动回退。</returns>
    public async Task<VersionStampSnapshot> SaveChangesDeferredAsync(CancellationToken cancellationToken = default)
    {
        var stamped = StampChanges();
        try
        {
            await base.SaveChangesAsync(acceptAllChangesOnSuccess: false, cancellationToken);
            return stamped is null ? VersionStampSnapshot.Empty : new VersionStampSnapshot(stamped);
        }
        catch
        {
            RevertVersionStamps(stamped);
            throw;
        }
    }

    /// <summary>记录单次延迟提交对并发实体递增前的精确版本三元组（当前值、原值、修改标记），用于提交或保存点回滚时恢复。</summary>
    public sealed class VersionStampSnapshot
    {
        /// <summary>本次保存未递增任何并发实体时的空快照。</summary>
        public static VersionStampSnapshot Empty { get; } = new(null);

        private readonly List<StampedVersion>? _entries;

        internal VersionStampSnapshot(List<StampedVersion>? entries) => _entries = entries;

        /// <summary>将本次保存期间递增的并发实体恢复为保存前的精确版本号、原值与修改标记。</summary>
        public void Revert() => RevertVersionStamps(_entries);
    }

    internal readonly record struct StampedVersion(EntityEntry Entry, IVersioned Entity, int PreviousVersion, int PreviousOriginal, bool WasVersionModified);

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.OnModelCreating(builder);
        builder.UseOpenIddict<long>();
        builder.Entity<OpenIddictEntityFrameworkCoreApplication<long>>().ToTable("oauth_applications");
        builder.Entity<OpenIddictEntityFrameworkCoreAuthorization<long>>().ToTable("oauth_authorizations");
        builder.Entity<OpenIddictEntityFrameworkCoreScope<long>>().ToTable("oauth_scopes");
        builder.Entity<OpenIddictEntityFrameworkCoreToken<long>>().ToTable("oauth_tokens");
        var json = ModelConventions.JsonColumnType(Database.ProviderName);
        var mysql = Database.ProviderName == ModelConventions.MySqlProvider;
        if (mysql)
        {
            builder.UseCollation("utf8mb4_0900_bin");
            builder.Entity<TimeZoneIntervalRecord>(interval =>
            {
                interval.ToTable("__netpress_time_zone_intervals");
                interval.HasKey(static row => new { row.ZoneKey, row.Start });
                interval.Property(static row => row.ZoneKey).HasMaxLength(64);
            });
        }

        builder.Entity<SiteRecord>(site =>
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
            site.HasOne<MediaFileRecord>().WithMany().HasForeignKey(static s => s.LogoId).OnDelete(DeleteBehavior.SetNull);
            site.HasOne<MediaFileRecord>().WithMany().HasForeignKey(static s => s.IconId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<SettingRecord>(setting =>
        {
            setting.ToTable("settings");
            setting.HasKey(static s => s.Key);
            setting.Property(static s => s.Key).HasMaxLength(200);
            setting.Property(static s => s.Value).HasColumnType(json).IsRequired();
            setting.Property(static s => s.Owner).HasMaxLength(100);
            setting.Property(static s => s.Version).IsConcurrencyToken();
            setting.HasIndex(static s => s.Owner);
        });

        builder.Entity<PluginStateRecord>(state =>
        {
            state.ToTable("plugin_states");
            state.HasKey(static s => s.Id);
            state.Property(static s => s.Id).HasMaxLength(100);
            state.Property(static s => s.Version).HasMaxLength(64).IsRequired();
            state.Property(static s => s.PreviousVersion).HasMaxLength(64);
            state.Property(static s => s.SuspendedReason).HasMaxLength(500);
            state.Property(static s => s.ObservationFrom).HasMaxLength(64);
            state.Property(static s => s.ObservationTo).HasMaxLength(64);
            state.Property(static s => s.SuppressedVersion).HasMaxLength(64);
        });

        builder.Entity<PluginPackageRecord>(package =>
        {
            package.ToTable("plugin_packages");
            package.HasKey(static p => p.Id);
            package.Property(static p => p.PluginId).HasMaxLength(100).IsRequired();
            package.Property(static p => p.Version).HasMaxLength(64).IsRequired();
            package.Property(static p => p.Sha256).HasMaxLength(64).IsRequired();
            package.Property(static p => p.Source).HasMaxLength(100).IsRequired();
            package.Property(static p => p.Signer).HasMaxLength(500);
            package.Property(static p => p.Fingerprint).HasMaxLength(128);
            package.HasIndex(static p => new { p.PluginId, p.Version }).IsUnique();
        });

        builder.Entity<PluginPackageGenerationRecord>(generation =>
        {
            generation.ToTable("plugin_package_generations");
            generation.HasKey(static g => g.Id);
            generation.Property(static g => g.Id).ValueGeneratedNever();
            generation.Property(static g => g.PluginId).HasMaxLength(100).IsRequired();
            generation.Property(static g => g.Version).HasMaxLength(64).IsRequired();
            generation.Property(static g => g.Sha256).HasMaxLength(64).IsRequired();
            if (mysql)
            {
                generation.Property<string>("ActiveKey").HasMaxLength(165)
                    .HasComputedColumnSql("CASE WHEN `removed` = 0 THEN CONCAT(`plugin_id`, '@', `version`) ELSE NULL END", stored: true);
                generation.HasIndex("ActiveKey").IsUnique();
            }
            else
            {
                generation.HasIndex(static g => new { g.PluginId, g.Version }).IsUnique().HasFilter("removed = FALSE");
            }
        });

        builder.Entity<ThemePackageGenerationRecord>(generation =>
        {
            generation.ToTable("theme_package_generations");
            generation.HasKey(static g => g.Id);
            generation.Property(static g => g.Id).ValueGeneratedNever();
            generation.Property(static g => g.ThemeId).HasMaxLength(100).IsRequired();
            if (mysql)
            {
                generation.Property<string>("ActiveThemeId").HasMaxLength(100)
                    .HasComputedColumnSql("CASE WHEN `removed` = 0 THEN `theme_id` ELSE NULL END", stored: true);
                generation.HasIndex("ActiveThemeId").IsUnique();
            }
            else
            {
                generation.HasIndex(static g => g.ThemeId).IsUnique().HasFilter("removed = FALSE");
            }
        });

        builder.Entity<DocumentRecord>(document =>
        {
            document.ToTable("plugin_documents");
            document.HasKey(static d => d.Id);
            document.Property(static d => d.PluginId).HasMaxLength(100).IsRequired();
            document.Property(static d => d.Collection).HasMaxLength(100).IsRequired();
            document.Property(static d => d.Key).HasMaxLength(200).IsRequired();
            document.Property(static d => d.Json).HasColumnType(json).IsRequired();
            document.Property(static d => d.Index1).HasMaxLength(200);
            document.Property(static d => d.Index2).HasMaxLength(200);
            document.Property(static d => d.Index3).HasMaxLength(200);
            document.HasIndex(static d => new { d.PluginId, d.Collection, d.Key }).IsUnique();
            document.HasIndex(static d => new { d.PluginId, d.Collection, d.Index1 });
            document.HasIndex(static d => new { d.PluginId, d.Collection, d.Index2 });
            document.HasIndex(static d => new { d.PluginId, d.Collection, d.Index3 });
        });

        builder.Entity<ShellDescriptorRecord>(descriptor =>
        {
            descriptor.ToTable("shell_descriptors");
            descriptor.HasKey(static d => d.Id);
            descriptor.Property(static d => d.Id).ValueGeneratedNever();
            descriptor.Property(static d => d.Plugins).HasColumnType(json).IsRequired();
            descriptor.Property(static d => d.Theme).HasMaxLength(100);
            descriptor.Property(static d => d.Version).IsConcurrencyToken();
        });

        builder.Entity<ContentRecord>(content =>
        {
            content.ToTable("contents");
            content.Property(static c => c.ImportKey).HasMaxLength(64);
            content.HasIndex(static c => c.ImportKey).IsUnique();
            content.HasKey(static c => c.Id);
            content.Property(static c => c.Id).ValueGeneratedOnAdd();
            content.Property(static c => c.Uid).IsRequired();
            content.HasIndex(static c => c.Uid).IsUnique();
            content.Property(static c => c.Type).HasMaxLength(50).IsRequired();
            content.Property(static c => c.Status).HasMaxLength(20).IsRequired();
            content.Property(static c => c.Slug).HasMaxLength(200).IsRequired();
            content.Property(static c => c.Title).HasMaxLength(500).IsRequired();
            content.Property(static c => c.Excerpt).HasMaxLength(2000);
            content.Property(static c => c.Password).HasMaxLength(255);
            content.Property(static c => c.CommentsOpen).HasDefaultValue(true);
            content.Property(static c => c.Body).HasColumnType(json).IsRequired();
            content.Property(static c => c.Fields).HasColumnType(json).IsRequired();
            var customFields = content.Property(static c => c.CustomFields).HasColumnType(json).IsRequired();
            if (mysql)
                customFields.HasDefaultValueSql("('{}')");
            else
                customFields.HasDefaultValue("{}");
            content.Property(static c => c.Template).HasMaxLength(100);
            content.Property(static c => c.FeaturedImageUrl).HasMaxLength(NetPress.Contents.FeaturedImageLimits.MaxUrlLength);
            content.Property(static c => c.FeaturedImageAlt).HasMaxLength(NetPress.Contents.FeaturedImageLimits.MaxAltLength);
            content.Property(static c => c.Locale).HasMaxLength(20).IsRequired();
            content.Property(static c => c.Version).IsConcurrencyToken();
            content.HasIndex(static c => new { c.Type, c.Slug }).IsUnique();
            content.HasIndex(static c => new { c.Type, c.Status, c.PublishedAt });
            content.HasIndex(static c => c.ParentId);
            content.HasIndex(static c => c.AuthorId);
            content.HasIndex(static c => c.FeaturedMediaId);
        });

        builder.Entity<ContentFieldIndexRecord>(index =>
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
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueNumber, i.ContentId });
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueTime });
            index.HasIndex(static i => new { i.Type, i.Field, i.ValueRef });
            index.HasIndex(static i => i.ContentId);
        });

        builder.Entity<TermRecord>(term =>
        {
            term.ToTable("terms");
            term.HasKey(static t => t.Id);
            term.Property(static t => t.Id).ValueGeneratedOnAdd();
            term.Property(static t => t.Uid).IsRequired();
            term.HasIndex(static t => t.Uid).IsUnique();
            term.Property(static t => t.Taxonomy).HasMaxLength(50).IsRequired();
            term.Property(static t => t.Name).HasMaxLength(200).IsRequired();
            term.Property(static t => t.Slug).HasMaxLength(200).IsRequired();
            term.Property(static t => t.Description).HasMaxLength(2000);
            term.Property(static t => t.Fields).HasColumnType(json).IsRequired();
            term.Property(static t => t.Version).IsConcurrencyToken();
            term.HasOne<TermRecord>().WithMany().HasForeignKey(static t => t.ParentId).OnDelete(DeleteBehavior.Restrict);
            term.HasIndex(static t => new { t.Taxonomy, t.Slug }).IsUnique();
            term.HasIndex(static t => new { t.Taxonomy, t.ParentId });
        });

        builder.Entity<TermFieldIndexRecord>(index =>
        {
            index.ToTable("term_field_index");
            index.HasKey(static i => i.Id);
            index.Property(static i => i.Id).ValueGeneratedOnAdd();
            index.Property(static i => i.Taxonomy).HasMaxLength(50).IsRequired();
            index.Property(static i => i.Field).HasMaxLength(60).IsRequired();
            index.Property(static i => i.ValueText).HasMaxLength(500);
            index.Property(static i => i.ValueNumber).HasPrecision(28, 8);
            if (Database.ProviderName == ModelConventions.SqliteProvider)
            {
                // SQLite 没有 decimal 列：EF 存成 TEXT 后不能比较、排序；索引列改存 REAL（double），比较与排序走原生数值
                index.Property(static i => i.ValueNumber).HasConversion<double?>();
            }

            index.HasOne(static i => i.Term).WithMany().HasForeignKey(static i => i.TermId).OnDelete(DeleteBehavior.Cascade);
            index.HasIndex(static i => new { i.Taxonomy, i.Field, i.ValueText });
            index.HasIndex(static i => new { i.Taxonomy, i.Field, i.ValueNumber, i.TermId });
            index.HasIndex(static i => new { i.Taxonomy, i.Field, i.ValueTime });
            index.HasIndex(static i => new { i.Taxonomy, i.Field, i.ValueRef });
            index.HasIndex(static i => new { i.TermId, i.Taxonomy, i.Field });
        });

        builder.Entity<ContentTermRecord>(link =>
        {
            link.ToTable("content_terms");
            link.HasKey(static l => new { l.ContentId, l.TermId });
            link.HasOne<ContentRecord>().WithMany().HasForeignKey(static l => l.ContentId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne<TermRecord>().WithMany().HasForeignKey(static l => l.TermId).OnDelete(DeleteBehavior.Cascade);
            link.HasIndex(static l => new { l.TermId, l.ContentId });
        });

        builder.Entity<ContentRevisionRecord>(revision =>
        {
            revision.ToTable("content_revisions");
            revision.HasKey(static r => r.Id);
            revision.Property(static r => r.Id).ValueGeneratedOnAdd();
            revision.Property(static r => r.Kind).HasMaxLength(20).IsRequired();
            revision.Property(static r => r.Title).HasMaxLength(500).IsRequired();
            revision.Property(static r => r.Excerpt).HasMaxLength(2000);
            revision.Property(static r => r.Body).HasColumnType(json).IsRequired();
            revision.Property(static r => r.Fields).HasColumnType(json).IsRequired();
            var customFields = revision.Property(static r => r.CustomFields).HasColumnType(json).IsRequired();
            if (mysql)
                customFields.HasDefaultValueSql("('{}')");
            else
                customFields.HasDefaultValue("{}");
            revision.HasOne<ContentRecord>().WithMany().HasForeignKey(static r => r.ContentId).OnDelete(DeleteBehavior.Cascade);
            revision.HasIndex(static r => new { r.ContentId, r.CreatedAt });
            revision.HasIndex(static r => new { r.ContentId, r.Kind, r.AuthorId });
        });

        builder.Entity<ContentSlugHistoryRecord>(history =>
        {
            history.ToTable("content_slug_history");
            history.HasKey(static h => h.Id);
            history.Property(static h => h.Id).ValueGeneratedOnAdd();
            history.Property(static h => h.Type).HasMaxLength(50).IsRequired();
            history.Property(static h => h.Slug).HasMaxLength(200).IsRequired();
            history.HasOne<ContentRecord>().WithMany().HasForeignKey(static h => h.ContentId).OnDelete(DeleteBehavior.Cascade);
            history.HasIndex(static h => new { h.Type, h.Slug }).IsUnique();
            history.HasIndex(static h => h.ContentId);
        });

        // Identity 的表原样使用，只改表名；列名与索引名随下面的 snake_case 约定
        builder.Entity<UserRecord>(static user => user.ToTable("users"));
        builder.Entity<RoleRecord>(role =>
        {
            role.ToTable("roles");
            role.Property(static r => r.Label).HasMaxLength(100).IsRequired();
        });
        builder.Entity<IdentityUserClaim<long>>(static claim => claim.ToTable("user_claims"));
        builder.Entity<IdentityUserRole<long>>(static link => link.ToTable("user_roles"));
        builder.Entity<IdentityUserLogin<long>>(static login => login.ToTable("user_logins"));
        builder.Entity<IdentityRoleClaim<long>>(claim =>
        {
            claim.ToTable("role_claims");
            claim.HasIndex(static c => new { c.RoleId, c.ClaimType });
        });
        builder.Entity<IdentityUserToken<long>>(static token => token.ToTable("user_tokens"));

        builder.Entity<UserProfileRecord>(profile =>
        {
            profile.ToTable("user_profiles");
            profile.HasKey(static p => p.UserId);
            profile.Property(static p => p.DisplayName).HasMaxLength(200).IsRequired();
            profile.Property(static p => p.Slug).HasMaxLength(200).IsRequired();
            profile.Property(static p => p.Bio).HasMaxLength(2000);
            profile.Property(static p => p.Website).HasMaxLength(200);
            profile.Property(static p => p.LastLoginIp).HasMaxLength(45);
            profile.Property(static p => p.Fields).HasColumnType(json).IsRequired();
            profile.Property(static p => p.Version).IsConcurrencyToken();
            profile.HasOne<UserRecord>().WithOne().HasForeignKey<UserProfileRecord>(static p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            profile.HasIndex(static p => p.Slug).IsUnique();
            profile.HasIndex(static p => p.LastLoginAt);
        });

        builder.Entity<ThemeTemplateRecord>(template =>
        {
            template.ToTable("theme_templates");
            template.HasKey(static t => t.Id);
            template.Property(static t => t.ThemeId).HasMaxLength(100).IsRequired();
            template.Property(static t => t.Path).HasMaxLength(300).IsRequired();
            template.Property(static t => t.Content).IsRequired();
            template.Property(static t => t.Version).IsConcurrencyToken();
            template.HasIndex(static t => new { t.ThemeId, t.Path }).IsUnique();
        });

        builder.Entity<ThemeRegionRecord>(region =>
        {
            region.ToTable("theme_regions");
            region.HasKey(static r => r.Id);
            region.Property(static r => r.ThemeId).HasMaxLength(100).IsRequired();
            region.Property(static r => r.Region).HasMaxLength(100).IsRequired();
            region.Property(static r => r.Body).HasColumnType(json).IsRequired();
            region.Property(static r => r.Version).IsConcurrencyToken();
            region.HasIndex(static r => new { r.ThemeId, r.Region }).IsUnique();
        });

        builder.Entity<AccessTokenRecord>(token =>
        {
            token.ToTable("access_tokens");
            token.HasKey(static t => t.Id);
            token.Property(static t => t.Name).HasMaxLength(200).IsRequired();
            token.Property(static t => t.Prefix).HasMaxLength(16).IsRequired();
            token.Property(static t => t.Hash).HasMaxLength(64).IsRequired();
            token.Property(static t => t.Scopes).HasColumnType(json);
            token.HasOne<UserRecord>().WithMany().HasForeignKey(static t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            token.HasIndex(static t => t.Prefix).IsUnique();
            token.HasIndex(static t => t.UserId);
        });

        builder.Entity<CommentRecord>(comment =>
        {
            comment.ToTable("comments");
            comment.HasQueryFilter(static c => !c.IsEditorNote);
            comment.Property(static c => c.IsEditorNote).HasDefaultValue(false);
            comment.HasKey(static c => c.Id);
            comment.Property(static c => c.Id).ValueGeneratedOnAdd();
            comment.Property(static c => c.AuthorName).HasMaxLength(200).IsRequired();
            comment.Property(static c => c.AuthorEmail).HasMaxLength(320);
            comment.Property(static c => c.AuthorUrl).HasMaxLength(200);
            comment.Property(static c => c.Body).HasMaxLength(20000).IsRequired();
            comment.Property(static c => c.Status).HasMaxLength(20).IsRequired();
            comment.Property(static c => c.AuthorIp).HasMaxLength(100);
            comment.Property(static c => c.IpHash).HasMaxLength(64);
            comment.Property(static c => c.AuthorUserAgent).HasMaxLength(254);
            comment.Property(static c => c.StatusBefore).HasMaxLength(20);
            comment.Property(static c => c.Fields).HasColumnType(json).IsRequired();
            comment.Property(static c => c.Version).IsConcurrencyToken();
            comment.HasOne<ContentRecord>().WithMany().HasForeignKey(static c => c.ContentId).OnDelete(DeleteBehavior.Cascade);
            comment.HasOne<CommentRecord>().WithMany().HasForeignKey(static c => c.ParentId).OnDelete(DeleteBehavior.Cascade);
            comment.HasIndex(static c => new { c.ContentId, c.Status, c.CreatedAt });
            comment.HasIndex(static c => c.ParentId);
            comment.HasIndex(static c => c.UserId);
        });

        builder.Entity<MenuRecord>(menu =>
        {
            menu.ToTable("menus");
            menu.HasKey(static m => m.Id);
            menu.Property(static m => m.Id).ValueGeneratedOnAdd();
            menu.Property(static m => m.Name).HasMaxLength(200).IsRequired();
            menu.Property(static m => m.Slug).HasMaxLength(200).IsRequired();
            menu.Property(static m => m.Locations).HasColumnType(json).IsRequired();
            menu.Property(static m => m.Version).IsConcurrencyToken();
            menu.HasIndex(static m => m.Slug).IsUnique();
        });

        builder.Entity<MenuItemRecord>(item =>
        {
            item.ToTable("menu_items");
            item.HasKey(static i => i.Id);
            item.Property(static i => i.Id).ValueGeneratedOnAdd();
            item.Property(static i => i.Kind).HasMaxLength(20).IsRequired();
            item.Property(static i => i.Url).HasMaxLength(2000);
            item.Property(static i => i.Label).HasMaxLength(200).IsRequired();
            item.Property(static i => i.AttrTitle).HasMaxLength(200).IsRequired().HasDefaultValue("");
            item.Property(static i => i.OpenInNewTab).HasDefaultValue(false);
            item.Property(static i => i.CssClasses).HasMaxLength(500).IsRequired().HasDefaultValue("");
            item.Property(static i => i.Xfn).HasMaxLength(200).IsRequired().HasDefaultValue("");
            item.Property(static i => i.Description).HasMaxLength(1000).IsRequired().HasDefaultValue("");
            item.Property(static i => i.Fields).HasColumnType(json).IsRequired();
            item.HasOne<MenuRecord>().WithMany().HasForeignKey(static i => i.MenuId).OnDelete(DeleteBehavior.Cascade);
            item.HasOne<MenuItemRecord>().WithMany().HasForeignKey(static i => i.ParentId).OnDelete(DeleteBehavior.Cascade);
            item.HasIndex(static i => new { i.MenuId, i.ParentId, i.SortOrder });
        });

        builder.Entity<MediaFileRecord>(file =>
        {
            file.ToTable("media_files");
            file.HasKey(static f => f.ContentId);
            file.Property(static f => f.FileName).HasMaxLength(255).IsRequired();
            file.Property(static f => f.Storage).HasMaxLength(50).IsRequired();
            file.Property(static f => f.Path).HasMaxLength(500).IsRequired();
            file.Property(static f => f.MimeType).HasMaxLength(100).IsRequired();
            file.Property(static f => f.Sha256).HasMaxLength(64).IsRequired();
            file.Property(static f => f.Alt).HasMaxLength(500).IsRequired();
            file.Property(static f => f.Caption).HasMaxLength(2000);
            file.Property(static f => f.Variants).HasColumnType(json).IsRequired();
            file.Property(static f => f.OriginalPath).HasMaxLength(500);
            file.HasOne<ContentRecord>().WithOne().HasForeignKey<MediaFileRecord>(static f => f.ContentId).OnDelete(DeleteBehavior.Cascade);
            // 「上传至」：挂着的内容删了就解开（同 WordPress 删文章时把附件的 post_parent 清掉）
            file.HasOne<ContentRecord>().WithMany().HasForeignKey(static f => f.AttachedTo).OnDelete(DeleteBehavior.SetNull);
            file.HasIndex(static f => f.Sha256);
            file.HasIndex(static f => f.MimeType);
            file.HasIndex(static f => f.AttachedTo);
        });

        builder.Entity<JobRecord>(job =>
        {
            job.ToTable("jobs");
            job.HasKey(static j => j.Id);
            job.Property(static j => j.Id).ValueGeneratedOnAdd();
            job.Property(static j => j.PluginId).HasMaxLength(100).IsRequired();
            job.Property(static j => j.Type).HasMaxLength(100).IsRequired();
            job.Property(static j => j.Payload).HasColumnType(json).IsRequired();
            job.Property(static j => j.UniqueKey).HasMaxLength(200);
            job.Property(static j => j.ActiveKey).HasMaxLength(200);
            job.Property(static j => j.ScheduleKey).HasMaxLength(200);
            job.Property(static j => j.Status).HasMaxLength(20).IsRequired();
            job.Property(static j => j.LastError).HasMaxLength(4000);
            job.HasIndex(static j => new { j.Status, j.RunAt });
            job.HasIndex(static j => j.UniqueKey);
            job.HasIndex(static j => j.ActiveKey).IsUnique();
            job.HasIndex(static j => j.ScheduleKey).IsUnique();
            job.HasIndex(static j => new { j.Type, j.CreatedAt });
        });

        builder.Entity<AuditRecord>(audit =>
        {
            audit.ToTable("audit_log");
            audit.HasKey(static a => a.Id);
            audit.Property(static a => a.Id).ValueGeneratedOnAdd();
            audit.Property(static a => a.UserName).HasMaxLength(256).IsRequired();
            audit.Property(static a => a.Action).HasMaxLength(50).IsRequired();
            audit.Property(static a => a.ObjectType).HasMaxLength(100).IsRequired();
            audit.Property(static a => a.ObjectId).HasMaxLength(200);
            audit.Property(static a => a.ObjectTitle).HasMaxLength(500);
            audit.Property(static a => a.Summary).HasMaxLength(1000).IsRequired();
            audit.Property(static a => a.Details).HasColumnType(json);
            audit.Property(static a => a.Ip).HasMaxLength(64);
            audit.HasIndex(static a => a.At);
            audit.HasIndex(static a => a.UserId);
            audit.HasIndex(static a => new { a.ObjectType, a.ObjectId });
        });

        builder.Entity<SearchDocumentRecord>(search =>
        {
            search.ToTable("search_documents");
            search.HasKey(static s => s.ContentId);
            search.Property(static s => s.ContentId).ValueGeneratedNever();
            search.Property(static s => s.Type).HasMaxLength(64).IsRequired();
            search.Property(static s => s.Status).HasMaxLength(32).IsRequired();
            search.Property(static s => s.Locale).HasMaxLength(32).IsRequired();
            search.Property(static s => s.Slug).HasMaxLength(200).IsRequired();
            search.Property(static s => s.Title).HasMaxLength(500).IsRequired();
            search.Property(static s => s.TitleTokens).IsRequired();
            search.Property(static s => s.TermsTokens).IsRequired();
            search.Property(static s => s.ExcerptTokens).IsRequired();
            search.Property(static s => s.BodyTokens).IsRequired();
            search.Property(static s => s.PlainText).IsRequired();
            search.HasOne<ContentRecord>().WithOne().HasForeignKey<SearchDocumentRecord>(static s => s.ContentId).OnDelete(DeleteBehavior.Cascade);
            search.HasIndex(static s => new { s.Type, s.Status, s.PublishedAt });
            search.HasIndex(static s => s.AuthorId);
            search.HasIndex(static s => s.Locale);
        });

        builder.UseSnakeCaseNames();
        ContentDateFunctions.Configure(builder, Database.ProviderName);
        ContentSearchFunctions.Configure(builder, Database.ProviderName);
        builder.UseUtcDateTimes();
    }

    /// <summary>新增的实体填创建时间，修改的实体更新时间并递增版本号。</summary>
    private List<StampedVersion>? StampChanges()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        List<StampedVersion>? stamped = null;
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (entry.Entity is ITimestamped timestamped)
            {
                if (entry.State == EntityState.Added && timestamped.CreatedAt == default)
                {
                    // 调用方预先填了创建时间（导入的评论要保留原来的提交时间）就不盖
                    timestamped.CreatedAt = now;
                }

                timestamped.UpdatedAt = now;
            }

            if (entry.State == EntityState.Modified && entry.Entity is IVersioned versioned)
            {
                // 乐观并发：UPDATE 带着读到的旧版本号作条件，同时写入新版本号
                var previous = versioned.Version;
                var property = entry.Property(nameof(IVersioned.Version));
                var previousOriginal = property.OriginalValue is int original ? original : previous;
                var wasVersionModified = property.IsModified;
                property.OriginalValue = previous;
                versioned.Version = previous + 1;
                (stamped ??= []).Add(new StampedVersion(entry, versioned, previous, previousOriginal, wasVersionModified));
            }
        }

        return stamped;
    }

    private static void RevertVersionStamps(List<StampedVersion>? stamped)
    {
        if (stamped is null)
        {
            return;
        }

        foreach (var item in stamped)
        {
            if (item.Entry.State == EntityState.Modified)
            {
                item.Entity.Version = item.PreviousVersion;
                var property = item.Entry.Property(nameof(IVersioned.Version));
                property.OriginalValue = item.PreviousOriginal;
                property.IsModified = item.WasVersionModified;
            }
        }
    }
}
