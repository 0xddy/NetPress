using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class Fields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "content_field_index",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    content_id = table.Column<long>(type: "INTEGER", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    field = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    value_text = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    value_number = table.Column<double>(type: "REAL", precision: 28, scale: 8, nullable: true),
                    value_time = table.Column<DateTime>(type: "TEXT", nullable: true),
                    value_ref = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_content_field_index", x => x.id);
                    table.ForeignKey(
                        name: "fk_content_field_index_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_content_id",
                table: "content_field_index",
                column: "content_id");

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_number",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_number" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_ref",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_ref" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_text",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_text" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_time",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_time" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "content_field_index");
        }
    }
}
