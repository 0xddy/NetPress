using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class EditorNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_editor_note",
                table: "comments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_editor_note",
                table: "comments");
        }
    }
}
