using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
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
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "css_classes",
                table: "menu_items",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "menu_items",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "open_in_new_tab",
                table: "menu_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "xfn",
                table: "menu_items",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "author_user_agent",
                table: "comments",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_before",
                table: "comments",
                type: "character varying(20)",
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
