using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class PluginStatesDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plugin_documents",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    plugin_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    collection = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    json = table.Column<string>(type: "jsonb", nullable: false),
                    index1 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    index2 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    index3 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "plugin_states",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    first_activated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    activated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_states", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_index1",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "index1" });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_index2",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "index2" });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_index3",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "index3" });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_key",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plugin_documents");

            migrationBuilder.DropTable(
                name: "plugin_states");
        }
    }
}
