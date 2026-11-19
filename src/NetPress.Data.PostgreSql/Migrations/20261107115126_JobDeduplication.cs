using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class JobDeduplication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "active_key",
                table: "jobs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "schedule_key",
                table: "jobs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            // 旧版可能已有同键重复行：保留全部任务与公开键，只由最早的代表行持有唯一占位。
            migrationBuilder.Sql("""
                UPDATE jobs SET active_key = unique_key
                WHERE id IN (
                    SELECT MIN(id) FROM jobs
                    WHERE unique_key IS NOT NULL AND unique_key <> ''
                        AND status IN ('pending', 'running', 'failed')
                    GROUP BY unique_key
                );
                UPDATE jobs SET schedule_key = unique_key
                WHERE id IN (
                    SELECT MIN(id) FROM jobs
                    WHERE unique_key LIKE 'recurring:%'
                    GROUP BY unique_key
                );
                """);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_active_key",
                table: "jobs",
                column: "active_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_schedule_key",
                table: "jobs",
                column: "schedule_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_jobs_active_key",
                table: "jobs");

            migrationBuilder.DropIndex(
                name: "ix_jobs_schedule_key",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "active_key",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "schedule_key",
                table: "jobs");
        }
    }
}
