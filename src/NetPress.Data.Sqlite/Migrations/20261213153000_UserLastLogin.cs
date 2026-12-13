using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class UserLastLogin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "last_login_at",
                table: "user_profiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_login_ip",
                table: "user_profiles",
                type: "TEXT",
                maxLength: 45,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_profiles_last_login_at",
                table: "user_profiles",
                column: "last_login_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 先移除索引，再使用 SQLite 3.35+ 原生 DROP COLUMN 回滚（避免前置无快照数据迁移触发 DropColumnOperation 限制）。
            migrationBuilder.DropIndex(
                name: "ix_user_profiles_last_login_at",
                table: "user_profiles");

            migrationBuilder.Sql("""
                ALTER TABLE "user_profiles" DROP COLUMN "last_login_at";
                ALTER TABLE "user_profiles" DROP COLUMN "last_login_ip";
                """);
        }
    }
}
