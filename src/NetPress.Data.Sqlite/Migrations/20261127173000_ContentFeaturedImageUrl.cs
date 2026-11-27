using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ContentFeaturedImageUrl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "featured_image_alt",
                table: "contents",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "featured_image_url",
                table: "contents",
                type: "TEXT",
                maxLength: 4096,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 先移除引用这两列的公开输出 UPDATE 触发器，再使用 SQLite 3.35+ 原生 DROP COLUMN 回滚（避免前置无快照数据迁移触发 DropColumnOperation 限制）。
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "np_public_d1b2a59fbea7e20077af9f91b27e95e8_update";
                ALTER TABLE "contents" DROP COLUMN "featured_image_alt";
                ALTER TABLE "contents" DROP COLUMN "featured_image_url";
                """);
        }
    }
}
