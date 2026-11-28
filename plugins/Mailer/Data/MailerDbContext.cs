using Microsoft.EntityFrameworkCore;
using NetPress.Data;

namespace NetPress.Plugins.Mailer.Data;

/// <summary>邮件发送日志记录行。</summary>
public sealed class MailerLogRow
{
    public long Id { get; set; }
    public long? JobId { get; set; }
    public DateTime OccurredAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string Status { get; set; } = MailerIds.LogStatuses.Queued;
    public string Kind { get; set; } = "";
    public string Provider { get; set; } = "";
    public string ConnectionName { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "";
    public string ToSummary { get; set; } = "";
    public string RecipientsJson { get; set; } = "{}";
    public string ReplyToAddress { get; set; } = "";
    public string Subject { get; set; } = "";
    public string? TextBody { get; set; }
    public string? HtmlBody { get; set; }
    public int Attempts { get; set; }
    public bool FallbackUsed { get; set; }
    public string ProviderMessageId { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
}

/// <summary>
/// 邮件插件独立数据上下文；日志实体显式排除公开输出版本跟踪，避免写邮件日志触发前台整站缓存失效。
/// </summary>
public sealed class MailerDbContext(DbContextOptions<MailerDbContext> options) : PluginDbContext(options)
{
    public DbSet<MailerLogRow> Logs => Set<MailerLogRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        var logs = modelBuilder.Entity<MailerLogRow>();
        logs.ToTable("logs");
        logs.ExcludeFromPublicOutputRevision();
        logs.HasKey(static x => x.Id);
        logs.Property(static x => x.Status).HasMaxLength(20).IsRequired();
        logs.Property(static x => x.Kind).HasMaxLength(64).IsRequired();
        logs.Property(static x => x.Provider).HasMaxLength(32).IsRequired();
        logs.Property(static x => x.ConnectionName).HasMaxLength(128).IsRequired();
        logs.Property(static x => x.FromAddress).HasMaxLength(254).IsRequired();
        logs.Property(static x => x.FromName).HasMaxLength(128).IsRequired();
        logs.Property(static x => x.ToSummary).HasMaxLength(512).IsRequired();
        logs.Property(static x => x.RecipientsJson).HasColumnType(PluginColumnTypes.JsonColumnType(this)).IsRequired();
        logs.Property(static x => x.ReplyToAddress).HasMaxLength(254).IsRequired();
        logs.Property(static x => x.Subject).HasMaxLength(512).IsRequired();
        logs.Property(static x => x.ProviderMessageId).HasMaxLength(256).IsRequired();
        logs.Property(static x => x.ErrorMessage).HasMaxLength(1000).IsRequired();
        logs.HasIndex(static x => x.JobId).IsUnique().HasDatabaseName("ix_netpress_mailer_logs_job");
        logs.HasIndex(static x => x.OccurredAt).HasDatabaseName("ix_netpress_mailer_logs_occurred");
        logs.HasIndex(static x => new { x.Status, x.OccurredAt }).HasDatabaseName("ix_netpress_mailer_logs_status_time");
    }
}
