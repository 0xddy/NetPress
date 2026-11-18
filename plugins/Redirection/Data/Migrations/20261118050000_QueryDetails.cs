using Microsoft.EntityFrameworkCore.Migrations;

namespace NetPress.Plugins.Redirection.Data.Migrations;

/// <summary>为跨数据库筛选补齐规则索引字段，并保留日志的来源、域名与 IP 精度。</summary>
public sealed partial class QueryDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.AddColumn<string>("match_type", "netpress_redirection_rules", maxLength: 32, nullable: false, defaultValue: "url");
        migrationBuilder.AddColumn<string>("action_type", "netpress_redirection_rules", maxLength: 32, nullable: false, defaultValue: "url");
        migrationBuilder.AddColumn<string>("domain", "netpress_redirection_logs", maxLength: 512, nullable: false, defaultValue: "");
        migrationBuilder.AddColumn<string>("redirect_by", "netpress_redirection_logs", maxLength: 200, nullable: false, defaultValue: "");
        migrationBuilder.AddColumn<bool>("ip_anonymized", "netpress_redirection_logs", nullable: true);
        var (match, action) = ActiveProvider switch
        {
            "Microsoft.EntityFrameworkCore.Sqlite" => ("json_extract(definition, '$.match')", "json_extract(definition, '$.action')"),
            "Npgsql.EntityFrameworkCore.PostgreSQL" => ("definition ->> 'match'", "definition ->> 'action'"),
            "MySql.EntityFrameworkCore" => ("JSON_UNQUOTE(JSON_EXTRACT(definition, '$.match'))", "JSON_UNQUOTE(JSON_EXTRACT(definition, '$.action'))"),
            _ => throw new NotSupportedException("Unsupported Redirection database provider."),
        };
        migrationBuilder.Sql($"UPDATE netpress_redirection_rules SET match_type = COALESCE({match}, 'url'), action_type = COALESCE({action}, 'url')");
        migrationBuilder.Sql("UPDATE netpress_redirection_logs SET redirect_by = 'redirection' WHERE rule_id IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.DropColumn("match_type", "netpress_redirection_rules");
        migrationBuilder.DropColumn("action_type", "netpress_redirection_rules");
        migrationBuilder.DropColumn("domain", "netpress_redirection_logs");
        migrationBuilder.DropColumn("redirect_by", "netpress_redirection_logs");
        migrationBuilder.DropColumn("ip_anonymized", "netpress_redirection_logs");
    }
}
