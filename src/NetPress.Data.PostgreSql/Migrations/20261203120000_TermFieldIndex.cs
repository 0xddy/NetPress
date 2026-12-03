using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class TermFieldIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "term_field_index",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    term_id = table.Column<long>(type: "bigint", nullable: false),
                    taxonomy = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    field = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    value_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    value_number = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: true),
                    value_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    value_ref = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_term_field_index", x => x.id);
                    table.ForeignKey(
                        name: "fk_term_field_index_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_term_field_index_taxonomy_field_value_number_term_id",
                table: "term_field_index",
                columns: new[] { "taxonomy", "field", "value_number", "term_id" });

            migrationBuilder.CreateIndex(
                name: "ix_term_field_index_taxonomy_field_value_ref",
                table: "term_field_index",
                columns: new[] { "taxonomy", "field", "value_ref" });

            migrationBuilder.CreateIndex(
                name: "ix_term_field_index_taxonomy_field_value_text",
                table: "term_field_index",
                columns: new[] { "taxonomy", "field", "value_text" });

            migrationBuilder.CreateIndex(
                name: "ix_term_field_index_taxonomy_field_value_time",
                table: "term_field_index",
                columns: new[] { "taxonomy", "field", "value_time" });

            migrationBuilder.CreateIndex(
                name: "ix_term_field_index_term_id_taxonomy_field",
                table: "term_field_index",
                columns: new[] { "term_id", "taxonomy", "field" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "term_field_index");
        }
    }
}
