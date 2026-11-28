using Microsoft.EntityFrameworkCore.Migrations;
using NetPress.Data;

namespace NetPress.Plugins.Mailer.Data.Migrations;

/// <summary>SQLite、PostgreSQL、MySQL 共用的邮件发送插件初始迁移。</summary>
public sealed partial class Initial : Migration
{
    private const string Prefix = MailerIds.TablePrefix;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.CreateTable(
            name: Prefix + "logs",
            columns: table => new
            {
                id = table.Column<long>(nullable: false),
                job_id = table.Column<long>(nullable: true),
                occurred_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: false),
                sent_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: true),
                status = table.Column<string>(maxLength: 20, nullable: false),
                kind = table.Column<string>(maxLength: 64, nullable: false),
                provider = table.Column<string>(maxLength: 32, nullable: false),
                connection_name = table.Column<string>(maxLength: 128, nullable: false),
                from_address = table.Column<string>(maxLength: 254, nullable: false),
                from_name = table.Column<string>(maxLength: 128, nullable: false),
                to_summary = table.Column<string>(maxLength: 512, nullable: false),
                recipients_json = table.Column<string>(type: migrationBuilder.Json(), nullable: false),
                reply_to_address = table.Column<string>(maxLength: 254, nullable: false),
                subject = table.Column<string>(maxLength: 512, nullable: false),
                text_body = table.Column<string>(nullable: true),
                html_body = table.Column<string>(nullable: true),
                attempts = table.Column<int>(nullable: false),
                fallback_used = table.Column<bool>(nullable: false),
                provider_message_id = table.Column<string>(maxLength: 256, nullable: false),
                error_message = table.Column<string>(maxLength: 1000, nullable: false),
            },
            constraints: table => table.PrimaryKey("pk_netpress_mailer_logs", x => x.id));
        migrationBuilder.AddIdentity(Prefix + "logs", "id");
        migrationBuilder.CreateIndex("ix_netpress_mailer_logs_job", Prefix + "logs", "job_id", unique: true);
        migrationBuilder.CreateIndex("ix_netpress_mailer_logs_occurred", Prefix + "logs", "occurred_at");
        migrationBuilder.CreateIndex("ix_netpress_mailer_logs_status_time", Prefix + "logs", ["status", "occurred_at"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.DropTable(Prefix + "logs");
    }
}
