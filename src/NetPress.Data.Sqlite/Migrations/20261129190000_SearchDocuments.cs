using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetPress.Data.Sqlite.Migrations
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
                    content_id = table.Column<long>(type: "INTEGER", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    locale = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    slug = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    author_id = table.Column<long>(type: "INTEGER", nullable: true),
                    is_protected = table.Column<bool>(type: "INTEGER", nullable: false),
                    sticky = table.Column<bool>(type: "INTEGER", nullable: false),
                    published_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    updated_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    content_version = table.Column<int>(type: "INTEGER", nullable: false),
                    title_tokens = table.Column<string>(type: "TEXT", nullable: false),
                    terms_tokens = table.Column<string>(type: "TEXT", nullable: false),
                    excerpt_tokens = table.Column<string>(type: "TEXT", nullable: false),
                    body_tokens = table.Column<string>(type: "TEXT", nullable: false),
                    plain_text = table.Column<string>(type: "TEXT", nullable: false),
                    indexed_at = table.Column<DateTime>(type: "TEXT", nullable: false)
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
                CREATE VIRTUAL TABLE IF NOT EXISTS "search_fts" USING fts5(
                    title_tokens,
                    terms_tokens,
                    excerpt_tokens,
                    body_tokens,
                    content='search_documents',
                    content_rowid='content_id',
                    tokenize='unicode61 remove_diacritics 2'
                );

                CREATE TRIGGER IF NOT EXISTS "np_search_fts_ai" AFTER INSERT ON "search_documents" BEGIN
                    INSERT INTO "search_fts"(rowid, title_tokens, terms_tokens, excerpt_tokens, body_tokens)
                    VALUES (new.content_id, new.title_tokens, new.terms_tokens, new.excerpt_tokens, new.body_tokens);
                END;

                CREATE TRIGGER IF NOT EXISTS "np_search_fts_ad" AFTER DELETE ON "search_documents" BEGIN
                    INSERT INTO "search_fts"("search_fts", rowid, title_tokens, terms_tokens, excerpt_tokens, body_tokens)
                    VALUES ('delete', old.content_id, old.title_tokens, old.terms_tokens, old.excerpt_tokens, old.body_tokens);
                END;

                CREATE TRIGGER IF NOT EXISTS "np_search_fts_au" AFTER UPDATE ON "search_documents" BEGIN
                    INSERT INTO "search_fts"("search_fts", rowid, title_tokens, terms_tokens, excerpt_tokens, body_tokens)
                    VALUES ('delete', old.content_id, old.title_tokens, old.terms_tokens, old.excerpt_tokens, old.body_tokens);
                    INSERT INTO "search_fts"(rowid, title_tokens, terms_tokens, excerpt_tokens, body_tokens)
                    VALUES (new.content_id, new.title_tokens, new.terms_tokens, new.excerpt_tokens, new.body_tokens);
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "np_search_fts_au";
                DROP TRIGGER IF EXISTS "np_search_fts_ad";
                DROP TRIGGER IF EXISTS "np_search_fts_ai";
                DROP TABLE IF EXISTS "search_fts";
                """);

            migrationBuilder.DropTable(
                name: "search_documents");
        }
    }
}
