using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class MediaAttachOriginal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "attached_to",
                table: "media_files",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "original_path",
                table: "media_files",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_media_files_attached_to",
                table: "media_files",
                column: "attached_to");

            migrationBuilder.AddForeignKey(
                name: "fk_media_files_contents_attached_to",
                table: "media_files",
                column: "attached_to",
                principalTable: "contents",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_media_files_contents_attached_to",
                table: "media_files");

            migrationBuilder.DropIndex(
                name: "ix_media_files_attached_to",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "attached_to",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "original_path",
                table: "media_files");
        }
    }
}
