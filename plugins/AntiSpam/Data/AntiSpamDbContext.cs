using Microsoft.EntityFrameworkCore;
using NetPress.Data;

namespace NetPress.Plugins.AntiSpam.Data;

/// <summary>反垃圾判定与拦截事件记录行（同时支撑统计、日志、跨文章查重索引与 Akismet 反馈快照）。</summary>
public sealed class AntiSpamEventRow
{
    public long Id { get; set; }
    public string OperationKey { get; set; } = "";
    public long? CommentId { get; set; }
    public int? CommentVersion { get; set; }
    public long ContentId { get; set; }
    public DateTime OccurredAt { get; set; }
    public string Source { get; set; } = AntiSpamIds.Sources.Live;
    public string Engine { get; set; } = AntiSpamIds.Engines.Local;
    public string SuggestedVerdict { get; set; } = AntiSpamIds.Verdicts.Ham;
    public string FinalStatus { get; set; } = "";
    public int Score { get; set; }
    public int DimensionsHit { get; set; }
    public string SignalsJson { get; set; } = "[]";
    public string BodyHash { get; set; } = "";
    public string IpHash { get; set; } = "";
    public string AuthorKeyHash { get; set; } = "";
    public string IpDisplay { get; set; } = "";
    public string EmailDomain { get; set; } = "";
    public string UrlDomain { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string BodyExcerpt { get; set; } = "";
    public string RequestSnapshotJson { get; set; } = "{}";
    public string AkismetGuid { get; set; } = "";
    public string FeedbackStatus { get; set; } = AntiSpamIds.FeedbackStatuses.None;
    public int? FeedbackVersion { get; set; }
}

/// <summary>人工确认来源信誉行（按指数半衰期在应用层统一衰减，兼容 SQLite/MySQL/PostgreSQL）。</summary>
public sealed class AntiSpamReputationRow
{
    public long Id { get; set; }
    public long Version { get; set; } = 1;
    public string Kind { get; set; } = AntiSpamIds.ReputationKinds.Ip;
    public string KeyHash { get; set; } = "";
    public string DisplayKey { get; set; } = "";
    public double SpamWeight { get; set; }
    public double HamWeight { get; set; }
    public int SpamEvents { get; set; }
    public int HamEvents { get; set; }
    public DateTime DecayedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// 反垃圾插件独立数据上下文；所有实体显式排除公开输出版本跟踪，确保写日志与信誉绝不触发整站缓存失效。
/// </summary>
public sealed class AntiSpamDbContext(DbContextOptions<AntiSpamDbContext> options) : PluginDbContext(options)
{
    public DbSet<AntiSpamEventRow> Events => Set<AntiSpamEventRow>();
    public DbSet<AntiSpamReputationRow> Reputations => Set<AntiSpamReputationRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        var events = modelBuilder.Entity<AntiSpamEventRow>();
        events.ToTable("events");
        events.ExcludeFromPublicOutputRevision();
        events.HasKey(static x => x.Id);
        events.Property(static x => x.OperationKey).HasMaxLength(80).IsRequired();
        events.Property(static x => x.Source).HasMaxLength(16).IsRequired();
        events.Property(static x => x.Engine).HasMaxLength(16).IsRequired();
        events.Property(static x => x.SuggestedVerdict).HasMaxLength(16).IsRequired();
        events.Property(static x => x.FinalStatus).HasMaxLength(20).IsRequired();
        events.Property(static x => x.SignalsJson).HasColumnType(PluginColumnTypes.JsonColumnType(this)).IsRequired();
        events.Property(static x => x.BodyHash).HasMaxLength(64).IsRequired();
        events.Property(static x => x.IpHash).HasMaxLength(64).IsRequired();
        events.Property(static x => x.AuthorKeyHash).HasMaxLength(64).IsRequired();
        events.Property(static x => x.IpDisplay).HasMaxLength(64).IsRequired();
        events.Property(static x => x.EmailDomain).HasMaxLength(128).IsRequired();
        events.Property(static x => x.UrlDomain).HasMaxLength(128).IsRequired();
        events.Property(static x => x.AuthorName).HasMaxLength(200).IsRequired();
        events.Property(static x => x.BodyExcerpt).HasMaxLength(260).IsRequired();
        events.Property(static x => x.RequestSnapshotJson).HasColumnType(PluginColumnTypes.JsonColumnType(this)).IsRequired();
        events.Property(static x => x.AkismetGuid).HasMaxLength(64).IsRequired();
        events.Property(static x => x.FeedbackStatus).HasMaxLength(20).IsRequired();
        events.HasIndex(static x => x.OperationKey).IsUnique().HasDatabaseName("ux_netpress_antispam_events_op");
        events.HasIndex(static x => x.CommentId).HasDatabaseName("ix_netpress_antispam_events_comment");
        events.HasIndex(static x => x.OccurredAt).HasDatabaseName("ix_netpress_antispam_events_occurred");
        events.HasIndex(static x => new { x.BodyHash, x.OccurredAt }).HasDatabaseName("ix_netpress_antispam_events_body_time");
        events.HasIndex(static x => new { x.IpHash, x.OccurredAt }).HasDatabaseName("ix_netpress_antispam_events_ip_time");

        var rep = modelBuilder.Entity<AntiSpamReputationRow>();
        rep.ToTable("reputation");
        rep.ExcludeFromPublicOutputRevision();
        rep.HasKey(static x => x.Id);
        rep.Property(static x => x.Version).IsConcurrencyToken();
        rep.Property(static x => x.Kind).HasMaxLength(24).IsRequired();
        rep.Property(static x => x.KeyHash).HasMaxLength(64).IsRequired();
        rep.Property(static x => x.DisplayKey).HasMaxLength(128).IsRequired();
        rep.HasIndex(static x => new { x.Kind, x.KeyHash }).IsUnique().HasDatabaseName("ux_netpress_antispam_reputation_key");
        rep.HasIndex(static x => x.UpdatedAt).HasDatabaseName("ix_netpress_antispam_reputation_updated");
    }
}
