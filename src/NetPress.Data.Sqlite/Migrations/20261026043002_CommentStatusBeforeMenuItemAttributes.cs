using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class CommentStatusBeforeMenuItemAttributes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "attr_title",
                table: "menu_items",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "css_classes",
                table: "menu_items",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "menu_items",
                type: "TEXT",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "open_in_new_tab",
                table: "menu_items",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "xfn",
                table: "menu_items",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "author_user_agent",
                table: "comments",
                type: "TEXT",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_before",
                table: "comments",
                type: "TEXT",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "attr_title",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "css_classes",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "description",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "open_in_new_tab",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "xfn",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "author_user_agent",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "status_before",
                table: "comments");
        }
    }
}
