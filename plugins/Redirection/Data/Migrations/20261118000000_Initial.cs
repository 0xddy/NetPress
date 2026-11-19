using Microsoft.EntityFrameworkCore.Migrations;
using NetPress.Data;

namespace NetPress.Plugins.Redirection.Data.Migrations;

/// <summary>SQLite、PostgreSQL、MySQL 共用的初始迁移；默认分组使用数据库生成的标识。</summary>
public sealed partial class Initial : Migration
{
    private const string Prefix = "netpress_redirection_";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.CreateTable(Prefix + "groups", table => new
        {
            id = table.Column<long>(nullable: false),
            version = table.Column<long>(nullable: false),
            name = table.Column<string>(maxLength: 200, nullable: false),
            module = table.Column<int>(nullable: false),
            enabled = table.Column<bool>(nullable: false),
            position = table.Column<int>(nullable: false),
        }, constraints: table => table.PrimaryKey("pk_netpress_redirection_groups", x => x.id));
        migrationBuilder.AddIdentity(Prefix + "groups", "id");
        migrationBuilder.CreateTable(Prefix + "rules", table => new
        {
            id = table.Column<long>(nullable: false),
            version = table.Column<long>(nullable: false),
            url = table.Column<string>(maxLength: 4096, nullable: false),
            title = table.Column<string>(maxLength: 500, nullable: false),
            targets = table.Column<string>(maxLength: 8193, nullable: false),
            code = table.Column<int>(nullable: false),
            source_key = table.Column<string>(maxLength: 64, nullable: false),
            is_regex = table.Column<bool>(nullable: false),
            group_id = table.Column<long>(nullable: false),
            managed_content_id = table.Column<long>(nullable: true),
            managed_suffix = table.Column<string>(maxLength: 500, nullable: false),
            enabled = table.Column<bool>(nullable: false),
            position = table.Column<int>(nullable: false),
            definition = table.Column<string>(type: migrationBuilder.Json(), nullable: false),
            hits = table.Column<long>(nullable: false),
            last_access = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_netpress_redirection_rules", x => x.id);
            table.ForeignKey("fk_netpress_redirection_rules_groups", x => x.group_id, Prefix + "groups", "id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.AddIdentity(Prefix + "rules", "id");
        migrationBuilder.CreateIndex("ix_netpress_redirection_rules_group_position", Prefix + "rules", ["group_id", "position"]);
        migrationBuilder.CreateIndex("ix_netpress_redirection_rules_source", Prefix + "rules", "source_key");
        migrationBuilder.CreateIndex("ix_netpress_redirection_rules_content", Prefix + "rules", "managed_content_id");
        migrationBuilder.CreateTable(Prefix + "logs", table => new
        {
            id = table.Column<long>(nullable: false),
            kind = table.Column<string>(maxLength: 16, nullable: false),
            created_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: false),
            rule_id = table.Column<long>(nullable: true),
            url = table.Column<string>(maxLength: 4096, nullable: false),
            url_key = table.Column<string>(maxLength: 64, nullable: false),
            target = table.Column<string>(maxLength: 4096, nullable: false),
            code = table.Column<int>(nullable: false),
            method = table.Column<string>(maxLength: 16, nullable: false),
            agent = table.Column<string>(maxLength: 1000, nullable: false),
            referrer = table.Column<string>(maxLength: 4096, nullable: false),
            ip = table.Column<string>(maxLength: 64, nullable: false),
            headers = table.Column<string>(type: migrationBuilder.Json(), nullable: false),
        }, constraints: table => table.PrimaryKey("pk_netpress_redirection_logs", x => x.id));
        migrationBuilder.AddIdentity(Prefix + "logs", "id");
        migrationBuilder.CreateIndex("ix_netpress_redirection_logs_kind_date", Prefix + "logs", ["kind", "created_at"]);
        migrationBuilder.CreateIndex("ix_netpress_redirection_logs_rule", Prefix + "logs", "rule_id");
        migrationBuilder.CreateIndex("ix_netpress_redirection_logs_kind_url", Prefix + "logs", ["kind", "url_key"]);
        migrationBuilder.CreateTable(Prefix + "configuration", table => new
        {
            id = table.Column<int>(nullable: false),
            version = table.Column<long>(nullable: false),
            value = table.Column<string>(type: migrationBuilder.Json(), nullable: false),
            rss_token = table.Column<string>(maxLength: 64, nullable: false),
        }, constraints: table => table.PrimaryKey("pk_netpress_redirection_configuration", x => x.id));
        migrationBuilder.CreateTable(Prefix + "content_urls", table => new
        {
            content_id = table.Column<long>(nullable: false),
            type = table.Column<string>(maxLength: 80, nullable: false),
            url = table.Column<string>(maxLength: 4096, nullable: false),
            updated_at = table.Column<DateTime>(type: migrationBuilder.Timestamp(), nullable: false),
        }, constraints: table => table.PrimaryKey("pk_netpress_redirection_content_urls", x => x.content_id));

        migrationBuilder.Sql("INSERT INTO netpress_redirection_groups (version, name, module, enabled, position) VALUES (1, 'Redirections', 1, TRUE, 0), (1, 'Modified Posts', 1, TRUE, 1)");
        migrationBuilder.InsertData(Prefix + "configuration", ["id", "version", "value", "rss_token"], [1, 1L, "{}", ""]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        foreach (var table in new[] { "rules", "groups", "logs", "configuration", "content_urls" })
            migrationBuilder.DropTable(Prefix + table);
    }
}
