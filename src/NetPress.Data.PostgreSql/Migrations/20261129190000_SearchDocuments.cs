using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.PostgreSql.Migrations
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
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    locale = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    slug = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    author_id = table.Column<long>(type: "bigint", nullable: true),
                    is_protected = table.Column<bool>(type: "boolean", nullable: false),
                    sticky = table.Column<bool>(type: "boolean", nullable: false),
                    published_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    content_version = table.Column<int>(type: "integer", nullable: false),
                    title_tokens = table.Column<string>(type: "text", nullable: false),
                    terms_tokens = table.Column<string>(type: "text", nullable: false),
                    excerpt_tokens = table.Column<string>(type: "text", nullable: false),
                    body_tokens = table.Column<string>(type: "text", nullable: false),
                    plain_text = table.Column<string>(type: "text", nullable: false),
                    indexed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                ALTER TABLE search_documents
                ADD COLUMN search_vector tsvector GENERATED ALWAYS AS (
                    setweight(to_tsvector('simple', coalesce(title_tokens, '')), 'A') ||
                    setweight(to_tsvector('simple', coalesce(terms_tokens, '')), 'B') ||
                    setweight(to_tsvector('simple', coalesce(excerpt_tokens, '')), 'B') ||
                    setweight(to_tsvector('simple', coalesce(body_tokens, '')), 'C')
                ) STORED;

                CREATE INDEX ix_search_documents_vector ON search_documents USING GIN (search_vector);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_search_documents_vector;");
            migrationBuilder.DropTable(
                name: "search_documents");
        }
    }
}
