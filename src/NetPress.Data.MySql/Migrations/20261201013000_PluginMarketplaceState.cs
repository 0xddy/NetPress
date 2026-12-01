using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.MySql.Migrations
{
    /// <inheritdoc />
    public partial class PluginMarketplaceState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "observation_descriptor_version",
                table: "plugin_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observation_from",
                table: "plugin_states",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observation_to",
                table: "plugin_states",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "observation_until",
                table: "plugin_states",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "suppressed_version",
                table: "plugin_states",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "plugin_package_generations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plugin_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    removed = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    active_key = table.Column<string>(type: "varchar(165)", maxLength: 165, nullable: true, computedColumnSql: "CASE WHEN `removed` = 0 THEN CONCAT(`plugin_id`, '@', `version`) ELSE NULL END", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_package_generations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_package_generations_active_key",
                table: "plugin_package_generations",
                column: "active_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plugin_package_generations");

            migrationBuilder.DropColumn(
                name: "observation_descriptor_version",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "observation_from",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "observation_to",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "observation_until",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "suppressed_version",
                table: "plugin_states");
        }
    }
}
