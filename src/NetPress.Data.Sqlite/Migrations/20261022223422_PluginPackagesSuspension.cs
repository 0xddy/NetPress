using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class PluginPackagesSuspension : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "auto_update",
                table: "plugin_states",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "previous_version",
                table: "plugin_states",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "suspended_at",
                table: "plugin_states",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "suspended_reason",
                table: "plugin_states",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "plugin_packages",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    plugin_id = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    signer = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    fingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    installed_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    length = table.Column<long>(type: "INTEGER", nullable: false),
                    content = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_packages", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_packages_plugin_id_version",
                table: "plugin_packages",
                columns: new[] { "plugin_id", "version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plugin_packages");

            migrationBuilder.DropColumn(
                name: "auto_update",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "previous_version",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "suspended_at",
                table: "plugin_states");

            migrationBuilder.DropColumn(
                name: "suspended_reason",
                table: "plugin_states");
        }
    }
}
