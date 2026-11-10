using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace NetPress.Data.Sqlite.Migrations;

/// <summary>关闭旧版页面中从未生效的讨论标志。</summary>
[DbContext(typeof(NetPressDbContext))]
[Migration("20261111090000_CloseLegacyPageDiscussion")]
public sealed class CloseLegacyPageDiscussion : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            UPDATE contents
            SET comments_open = 0, version = version + 1
            WHERE type = 'page' AND comments_open = 1;
            """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // 旧值没有来源信息，回滚时也保留当前页面的讨论状态。
    }
}
