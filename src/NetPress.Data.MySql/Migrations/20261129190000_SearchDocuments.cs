using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.MySql.Migrations
{
    /// <inheritdoc />
    public partial class SearchDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "search_documents",
                columns: table => new
                {
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    type = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    locale = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    title = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    author_id = table.Column<long>(type: "bigint", nullable: true),
                    is_protected = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    sticky = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    published_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    content_version = table.Column<int>(type: "int", nullable: false),
                    title_tokens = table.Column<string>(type: "longtext", nullable: false),
                    terms_tokens = table.Column<string>(type: "longtext", nullable: false),
                    excerpt_tokens = table.Column<string>(type: "longtext", nullable: false),
                    body_tokens = table.Column<string>(type: "longtext", nullable: false),
                    plain_text = table.Column<string>(type: "longtext", nullable: false),
                    indexed_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_search_documents", x => x.content_id);
                    table.ForeignKey(
                        name: "fk_search_documents_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_search_documents_author_id",
                table: "search_documents",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "ix_search_documents_locale",
                table: "search_documents",
                column: "locale");

            migrationBuilder.CreateIndex(
                name: "ix_search_documents_type_status_published_at",
                table: "search_documents",
                columns: new[] { "type", "status", "published_at" });

            migrationBuilder.Sql("""
                CREATE FULLTEXT INDEX ix_search_documents_ft_all ON search_documents (title_tokens, terms_tokens, excerpt_tokens, body_tokens);
                CREATE FULLTEXT INDEX ix_search_documents_ft_title ON search_documents (title_tokens);
                CREATE FULLTEXT INDEX ix_search_documents_ft_terms ON search_documents (terms_tokens);
                CREATE FULLTEXT INDEX ix_search_documents_ft_excerpt ON search_documents (excerpt_tokens);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "search_documents");
        }
    }
}
