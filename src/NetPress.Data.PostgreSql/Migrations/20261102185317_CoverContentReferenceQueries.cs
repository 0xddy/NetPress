using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class CoverContentReferenceQueries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_content_terms_term_id",
                table: "content_terms");

            migrationBuilder.DropIndex(
                name: "ix_content_field_index_type_field_value_number",
                table: "content_field_index");

            migrationBuilder.CreateIndex(
                name: "ix_content_terms_term_id_content_id",
                table: "content_terms",
                columns: new[] { "term_id", "content_id" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_number_content_id",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_number", "content_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_content_terms_term_id_content_id",
                table: "content_terms");

            migrationBuilder.DropIndex(
                name: "ix_content_field_index_type_field_value_number_content_id",
                table: "content_field_index");

            migrationBuilder.CreateIndex(
                name: "ix_content_terms_term_id",
                table: "content_terms",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_number",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_number" });
        }
    }
}
