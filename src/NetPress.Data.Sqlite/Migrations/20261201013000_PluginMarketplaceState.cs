using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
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
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observation_from",
                table: "plugin_states",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observation_to",
                table: "plugin_states",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "observation_until",
                table: "plugin_states",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "suppressed_version",
                table: "plugin_states",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "plugin_package_generations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    plugin_id = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    removed = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_package_generations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_package_generations_plugin_id_version",
                table: "plugin_package_generations",
                columns: new[] { "plugin_id", "version" },
                unique: true,
                filter: "removed = FALSE");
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
