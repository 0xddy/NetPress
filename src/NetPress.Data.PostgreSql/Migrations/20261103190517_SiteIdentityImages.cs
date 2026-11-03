using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class SiteIdentityImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "icon_id",
                table: "sites",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "logo_id",
                table: "sites",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sites_icon_id",
                table: "sites",
                column: "icon_id");

            migrationBuilder.CreateIndex(
                name: "ix_sites_logo_id",
                table: "sites",
                column: "logo_id");

            migrationBuilder.AddForeignKey(
                name: "fk_sites_media_files_icon_id",
                table: "sites",
                column: "icon_id",
                principalTable: "media_files",
                principalColumn: "content_id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_sites_media_files_logo_id",
                table: "sites",
                column: "logo_id",
                principalTable: "media_files",
                principalColumn: "content_id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sites_media_files_icon_id",
                table: "sites");

            migrationBuilder.DropForeignKey(
                name: "fk_sites_media_files_logo_id",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "ix_sites_icon_id",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "ix_sites_logo_id",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "icon_id",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "logo_id",
                table: "sites");
        }
    }
}
