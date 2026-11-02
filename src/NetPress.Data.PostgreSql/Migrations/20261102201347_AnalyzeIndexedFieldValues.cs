using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class AnalyzeIndexedFieldValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 布尔和数值字段共用一列，分别统计会高估单个字段命中的内容数量。
            migrationBuilder.Sql("""
                CREATE STATISTICS np_field_number_distribution (mcv)
                    ON type, field, value_number FROM content_field_index;
                ALTER STATISTICS np_field_number_distribution SET STATISTICS 1000;
                ANALYZE content_field_index;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP STATISTICS np_field_number_distribution;");
        }
    }
}
