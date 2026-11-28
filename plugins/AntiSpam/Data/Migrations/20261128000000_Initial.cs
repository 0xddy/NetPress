using Microsoft.EntityFrameworkCore.Migrations;
using NetPress.Data;

namespace NetPress.Plugins.AntiSpam.Data.Migrations;

/// <summary>SQLite、PostgreSQL、MySQL 共用的反垃圾插件初始迁移。</summary>
public sealed partial class Initial : Migration
{
    private const string Prefix = AntiSpamIds.TablePrefix;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.CreateTable(
            name: Prefix + "events",
            columns: table => new
            {
                id = table.Column<long>(nullable: false),
                operation_key = table.Column<string>(maxLength: 80, nullable: false),
                comment_id = table.Column<long>(nullable: true),
                comment_version = table.Column<int>(nullable: true),
                content_id = table.Column<long>(nullable: false),
                occurred_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: false),
                source = table.Column<string>(maxLength: 16, nullable: false),
                engine = table.Column<string>(maxLength: 16, nullable: false),
                suggested_verdict = table.Column<string>(maxLength: 16, nullable: false),
                final_status = table.Column<string>(maxLength: 20, nullable: false),
                score = table.Column<int>(nullable: false),
                dimensions_hit = table.Column<int>(nullable: false),
                signals_json = table.Column<string>(type: migrationBuilder.Json(), nullable: false),
                body_hash = table.Column<string>(maxLength: 64, nullable: false),
                ip_hash = table.Column<string>(maxLength: 64, nullable: false),
                author_key_hash = table.Column<string>(maxLength: 64, nullable: false),
                ip_display = table.Column<string>(maxLength: 64, nullable: false),
                email_domain = table.Column<string>(maxLength: 128, nullable: false),
                url_domain = table.Column<string>(maxLength: 128, nullable: false),
                author_name = table.Column<string>(maxLength: 200, nullable: false),
                body_excerpt = table.Column<string>(maxLength: 260, nullable: false),
                request_snapshot_json = table.Column<string>(type: migrationBuilder.Json(), nullable: false),
                akismet_guid = table.Column<string>(maxLength: 64, nullable: false),
                feedback_status = table.Column<string>(maxLength: 20, nullable: false),
                feedback_version = table.Column<int>(nullable: true),
            },
            constraints: table => table.PrimaryKey("pk_netpress_antispam_events", x => x.id));
        migrationBuilder.AddIdentity(Prefix + "events", "id");
        migrationBuilder.CreateIndex("ux_netpress_antispam_events_op", Prefix + "events", "operation_key", unique: true);
        migrationBuilder.CreateIndex("ix_netpress_antispam_events_comment", Prefix + "events", "comment_id");
        migrationBuilder.CreateIndex("ix_netpress_antispam_events_occurred", Prefix + "events", "occurred_at");
        migrationBuilder.CreateIndex("ix_netpress_antispam_events_body_time", Prefix + "events", ["body_hash", "occurred_at"]);
        migrationBuilder.CreateIndex("ix_netpress_antispam_events_ip_time", Prefix + "events", ["ip_hash", "occurred_at"]);

        migrationBuilder.CreateTable(
            name: Prefix + "reputation",
            columns: table => new
            {
                id = table.Column<long>(nullable: false),
                version = table.Column<long>(nullable: false),
                kind = table.Column<string>(maxLength: 24, nullable: false),
                key_hash = table.Column<string>(maxLength: 64, nullable: false),
                display_key = table.Column<string>(maxLength: 128, nullable: false),
                spam_weight = table.Column<double>(nullable: false),
                ham_weight = table.Column<double>(nullable: false),
                spam_events = table.Column<int>(nullable: false),
                ham_events = table.Column<int>(nullable: false),
                decayed_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: false),
                updated_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: false),
            },
            constraints: table => table.PrimaryKey("pk_netpress_antispam_reputation", x => x.id));
        migrationBuilder.AddIdentity(Prefix + "reputation", "id");
        migrationBuilder.CreateIndex("ux_netpress_antispam_reputation_key", Prefix + "reputation", ["kind", "key_hash"], unique: true);
        migrationBuilder.CreateIndex("ix_netpress_antispam_reputation_updated", Prefix + "reputation", "updated_at");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.DropTable(Prefix + "events");
        migrationBuilder.DropTable(Prefix + "reputation");
    }
}
