using Microsoft.EntityFrameworkCore;
using NetPress.Data;

namespace NetPress.Plugins.Redirection.Data;

/// <summary>插件独立表；规则编辑版本与命中计数分开更新。</summary>
public sealed class RuleRow
{
    public long Id { get; set; }
    public long Version { get; set; } = 1;
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Targets { get; set; } = "";
    public int Code { get; set; }
    public string SourceKey { get; set; } = "";
    public bool IsRegex { get; set; }
    public string MatchType { get; set; } = "url";
    public string ActionType { get; set; } = "url";
    public long GroupId { get; set; }
    public long? ManagedContentId { get; set; }
    public string ManagedSuffix { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Position { get; set; }
    public string Definition { get; set; } = "{}";
    public long Hits { get; set; }
    public DateTime? LastAccess { get; set; }
}

public sealed class GroupRow
{
    public long Id { get; set; }
    public long Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public int Module { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public int Position { get; set; }
}

public sealed class LogRow
{
    public long Id { get; set; }
    public string Kind { get; set; } = "redirect";
    public DateTime CreatedAt { get; set; }
    public long? RuleId { get; set; }
    public string Url { get; set; } = "";
    public string UrlKey { get; set; } = "";
    public string Target { get; set; } = "";
    public int Code { get; set; }
    public string Method { get; set; } = "GET";
    public string Agent { get; set; } = "";
    public string Referrer { get; set; } = "";
    public string Ip { get; set; } = "";
    public bool? IpAnonymized { get; set; }
    public string Domain { get; set; } = "";
    public string RedirectBy { get; set; } = "";
    public string Headers { get; set; } = "{}";
}

public sealed class ConfigurationRow
{
    public int Id { get; set; } = 1;
    public long Version { get; set; } = 1;
    public string Value { get; set; } = "{}";
    public string RssToken { get; set; } = "";
}

public sealed class ContentUrlRow
{
    public long ContentId { get; set; }
    public string Type { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>只依赖数据 SDK，迁移由宿主锁保护并按当前数据库提供者执行。</summary>
public sealed class RedirectionDbContext(DbContextOptions<RedirectionDbContext> options) : PluginDbContext(options)
{
    public DbSet<RuleRow> Rules => Set<RuleRow>();
    public DbSet<GroupRow> Groups => Set<GroupRow>();
    public DbSet<LogRow> Logs => Set<LogRow>();
    public DbSet<ConfigurationRow> Configuration => Set<ConfigurationRow>();
    public DbSet<ContentUrlRow> ContentUrls => Set<ContentUrlRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        var groups = modelBuilder.Entity<GroupRow>();
        groups.ToTable("groups");
        groups.HasKey(static x => x.Id);
        groups.Property(static x => x.Version).IsConcurrencyToken();
        groups.Property(static x => x.Name).HasMaxLength(200).IsRequired();

        var rules = modelBuilder.Entity<RuleRow>();
        rules.ToTable("rules");
        rules.HasKey(static x => x.Id);
        rules.Property(static x => x.Version).IsConcurrencyToken();
        rules.Property(static x => x.Url).HasMaxLength(4096).IsRequired();
        rules.Property(static x => x.Title).HasMaxLength(500).IsRequired();
        rules.Property(static x => x.Targets).HasMaxLength(8193).IsRequired();
        rules.Property(static x => x.SourceKey).HasMaxLength(64).IsRequired();
        rules.Property(static x => x.MatchType).HasMaxLength(32).IsRequired();
        rules.Property(static x => x.ActionType).HasMaxLength(32).IsRequired();
        rules.Property(static x => x.ManagedSuffix).HasMaxLength(500).IsRequired();
        rules.Property(static x => x.Definition).HasColumnType(PluginColumnTypes.JsonColumnType(this)).IsRequired();
        rules.Property(static x => x.Hits).ExcludeFromPublicOutputRevision();
        rules.Property(static x => x.LastAccess).ExcludeFromPublicOutputRevision();
        rules.HasOne<GroupRow>().WithMany().HasForeignKey(static x => x.GroupId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_netpress_redirection_rules_groups");
        rules.HasIndex(static x => new { x.GroupId, x.Position }).HasDatabaseName("ix_netpress_redirection_rules_group_position");
        rules.HasIndex(static x => x.SourceKey).HasDatabaseName("ix_netpress_redirection_rules_source");
        rules.HasIndex(static x => x.ManagedContentId).HasDatabaseName("ix_netpress_redirection_rules_content");

        var logs = modelBuilder.Entity<LogRow>();
        logs.ToTable("logs");
        logs.ExcludeFromPublicOutputRevision();
        logs.HasKey(static x => x.Id);
        logs.Property(static x => x.Kind).HasMaxLength(16).IsRequired();
        logs.Property(static x => x.Url).HasMaxLength(4096).IsRequired();
        logs.Property(static x => x.UrlKey).HasMaxLength(64).IsRequired();
        logs.Property(static x => x.Target).HasMaxLength(4096).IsRequired();
        logs.Property(static x => x.Method).HasMaxLength(16).IsRequired();
        logs.Property(static x => x.Agent).HasMaxLength(1000).IsRequired();
        logs.Property(static x => x.Referrer).HasMaxLength(4096).IsRequired();
        logs.Property(static x => x.Ip).HasMaxLength(64).IsRequired();
        logs.Property(static x => x.Domain).HasMaxLength(512).IsRequired();
        logs.Property(static x => x.RedirectBy).HasMaxLength(200).IsRequired();
        logs.Property(static x => x.Headers).HasColumnType(PluginColumnTypes.JsonColumnType(this)).IsRequired();
        logs.HasIndex(static x => new { x.Kind, x.CreatedAt }).HasDatabaseName("ix_netpress_redirection_logs_kind_date");
        logs.HasIndex(static x => x.RuleId).HasDatabaseName("ix_netpress_redirection_logs_rule");
        logs.HasIndex(static x => new { x.Kind, x.UrlKey }).HasDatabaseName("ix_netpress_redirection_logs_kind_url");

        var config = modelBuilder.Entity<ConfigurationRow>();
        config.ToTable("configuration");
        config.HasKey(static x => x.Id);
        config.Property(static x => x.Id).ValueGeneratedNever();
        config.Property(static x => x.Version).IsConcurrencyToken();
        config.Property(static x => x.Value).HasColumnType(PluginColumnTypes.JsonColumnType(this)).IsRequired();
        config.Property(static x => x.RssToken).HasMaxLength(64).IsRequired().ExcludeFromPublicOutputRevision();

        var urls = modelBuilder.Entity<ContentUrlRow>();
        urls.ToTable("content_urls");
        urls.ExcludeFromPublicOutputRevision();
        urls.HasKey(static x => x.ContentId);
        urls.Property(static x => x.ContentId).ValueGeneratedNever();
        urls.Property(static x => x.Url).HasMaxLength(4096).IsRequired();
        urls.Property(static x => x.Type).HasMaxLength(80).IsRequired();
        ApplyConventions(modelBuilder);
    }
}
