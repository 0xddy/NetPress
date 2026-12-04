using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace NetPress.Data.MySql.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 官方驱动不会把模型默认排序规则写入 CREATE TABLE；统一站点库默认值，插件表也继承它。
            migrationBuilder.Sql("SET SESSION default_storage_engine = InnoDB; ALTER DATABASE CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin;");

            migrationBuilder.CreateTable(
                name: "__netpress_time_zone_intervals",
                columns: table => new
                {
                    zone_key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    start = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    end = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    offset_seconds = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk___netpress_time_zone_intervals", x => new { x.zone_key, x.start });
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "audit_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: true),
                    user_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false),
                    action = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    object_type = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    object_id = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    object_title = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    summary = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    details = table.Column<string>(type: "json", nullable: true),
                    ip = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_log", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "contents",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    uid = table.Column<Guid>(type: "char(36)", nullable: false),
                    import_key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    title = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    excerpt = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    body = table.Column<string>(type: "json", nullable: false),
                    fields = table.Column<string>(type: "json", nullable: false),
                    custom_fields = table.Column<string>(type: "json", nullable: false, defaultValueSql: "('{}')"),
                    featured_media_id = table.Column<long>(type: "bigint", nullable: true),
                    author_id = table.Column<long>(type: "bigint", nullable: true),
                    parent_id = table.Column<long>(type: "bigint", nullable: true),
                    sort_order = table.Column<int>(type: "int", nullable: false),
                    password = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    sticky = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    comments_open = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: true),
                    template = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    locale = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    published_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contents", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "jobs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    plugin_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    type = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "json", nullable: false),
                    unique_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    active_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    schedule_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    run_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    attempts = table.Column<int>(type: "int", nullable: false),
                    max_attempts = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    lease_until = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    lease_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    last_error = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    completed_at = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "menus",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    locations = table.Column<string>(type: "json", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menus", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "oauth_applications",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    application_type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    client_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    client_secret = table.Column<string>(type: "longtext", nullable: true),
                    client_type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    concurrency_token = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    consent_type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    display_name = table.Column<string>(type: "longtext", nullable: true),
                    display_names = table.Column<string>(type: "longtext", nullable: true),
                    json_web_key_set = table.Column<string>(type: "longtext", nullable: true),
                    permissions = table.Column<string>(type: "longtext", nullable: true),
                    post_logout_redirect_uris = table.Column<string>(type: "longtext", nullable: true),
                    properties = table.Column<string>(type: "longtext", nullable: true),
                    redirect_uris = table.Column<string>(type: "longtext", nullable: true),
                    requirements = table.Column<string>(type: "longtext", nullable: true),
                    settings = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_oauth_applications", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "oauth_scopes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    concurrency_token = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    description = table.Column<string>(type: "longtext", nullable: true),
                    descriptions = table.Column<string>(type: "longtext", nullable: true),
                    display_name = table.Column<string>(type: "longtext", nullable: true),
                    display_names = table.Column<string>(type: "longtext", nullable: true),
                    name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    properties = table.Column<string>(type: "longtext", nullable: true),
                    resources = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_oauth_scopes", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "plugin_documents",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    plugin_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    collection = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    json = table.Column<string>(type: "json", nullable: false),
                    index1 = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    index2 = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    index3 = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_documents", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "plugin_packages",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    plugin_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    source = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    signer = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    fingerprint = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    installed_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    length = table.Column<long>(type: "bigint", nullable: false),
                    content = table.Column<byte[]>(type: "longblob", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_packages", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "plugin_states",
                columns: table => new
                {
                    id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    first_activated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    activated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    is_active = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    previous_version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    suspended_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    suspended_reason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    auto_update = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plugin_states", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "roles",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    label = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    normalized_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    concurrency_stamp = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_roles", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "settings",
                columns: table => new
                {
                    key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    value = table.Column<string>(type: "json", nullable: false),
                    owner = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settings", x => x.key);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "shell_descriptors",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    plugins = table.Column<string>(type: "json", nullable: false),
                    theme = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shell_descriptors", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "terms",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    uid = table.Column<Guid>(type: "char(36)", nullable: false),
                    taxonomy = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    parent_id = table.Column<long>(type: "bigint", nullable: true),
                    fields = table.Column<string>(type: "json", nullable: false),
                    count = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terms", x => x.id);
                    table.ForeignKey(
                        name: "fk_terms_terms_parent_id",
                        column: x => x.parent_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "theme_package_generations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    theme_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    removed = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    active_theme_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true, computedColumnSql: "CASE WHEN `removed` = 0 THEN `theme_id` ELSE NULL END", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_theme_package_generations", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "theme_regions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    theme_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    region = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    body = table.Column<string>(type: "json", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_theme_regions", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "theme_templates",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    theme_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    path = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false),
                    content = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_theme_templates", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    normalized_user_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    email = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    normalized_email = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    email_confirmed = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    password_hash = table.Column<string>(type: "longtext", nullable: true),
                    security_stamp = table.Column<string>(type: "longtext", nullable: true),
                    concurrency_stamp = table.Column<string>(type: "longtext", nullable: true),
                    phone_number = table.Column<string>(type: "longtext", nullable: true),
                    phone_number_confirmed = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    two_factor_enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    lockout_end = table.Column<DateTimeOffset>(type: "datetime", nullable: true),
                    lockout_enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    access_failed_count = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "comments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    is_editor_note = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                    parent_id = table.Column<long>(type: "bigint", nullable: true),
                    user_id = table.Column<long>(type: "bigint", nullable: true),
                    author_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    author_email = table.Column<string>(type: "varchar(320)", maxLength: 320, nullable: true),
                    author_url = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    body = table.Column<string>(type: "longtext", maxLength: 20000, nullable: false),
                    status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    author_ip = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    ip_hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    author_user_agent = table.Column<string>(type: "varchar(254)", maxLength: 254, nullable: true),
                    status_before = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true),
                    fields = table.Column<string>(type: "json", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_comments", x => x.id);
                    table.ForeignKey(
                        name: "fk_comments_comments_parent_id",
                        column: x => x.parent_id,
                        principalTable: "comments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_comments_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "content_field_index",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    field = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    value_text = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    value_number = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    value_time = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    value_ref = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_content_field_index", x => x.id);
                    table.ForeignKey(
                        name: "fk_content_field_index_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "content_revisions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    author_id = table.Column<long>(type: "bigint", nullable: true),
                    title = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    excerpt = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    body = table.Column<string>(type: "json", nullable: false),
                    fields = table.Column<string>(type: "json", nullable: false),
                    custom_fields = table.Column<string>(type: "json", nullable: false, defaultValueSql: "('{}')"),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_content_revisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_content_revisions_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "content_slug_history",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    changed_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_content_slug_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_content_slug_history_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "media_files",
                columns: table => new
                {
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    file_name = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    storage = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    path = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    mime_type = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    width = table.Column<int>(type: "int", nullable: true),
                    height = table.Column<int>(type: "int", nullable: true),
                    sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    focal_x = table.Column<double>(type: "double", nullable: true),
                    focal_y = table.Column<double>(type: "double", nullable: true),
                    alt = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    caption = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    variants = table.Column<string>(type: "json", nullable: false),
                    attached_to = table.Column<long>(type: "bigint", nullable: true),
                    original_path = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_media_files", x => x.content_id);
                    table.ForeignKey(
                        name: "fk_media_files_contents_attached_to",
                        column: x => x.attached_to,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_media_files_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "menu_items",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    menu_id = table.Column<long>(type: "bigint", nullable: false),
                    parent_id = table.Column<long>(type: "bigint", nullable: true),
                    sort_order = table.Column<int>(type: "int", nullable: false),
                    kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    target_id = table.Column<long>(type: "bigint", nullable: true),
                    url = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    label = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    attr_title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false, defaultValue: ""),
                    open_in_new_tab = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                    css_classes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false, defaultValue: ""),
                    xfn = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false, defaultValue: ""),
                    description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    fields = table.Column<string>(type: "json", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menu_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_menu_items_menu_items_parent_id",
                        column: x => x.parent_id,
                        principalTable: "menu_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_menu_items_menus_menu_id",
                        column: x => x.menu_id,
                        principalTable: "menus",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "oauth_authorizations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    application_id = table.Column<long>(type: "bigint", nullable: true),
                    concurrency_token = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    creation_date = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    properties = table.Column<string>(type: "longtext", nullable: true),
                    scopes = table.Column<string>(type: "longtext", nullable: true),
                    status = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    subject = table.Column<string>(type: "varchar(400)", maxLength: 400, nullable: true),
                    type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_oauth_authorizations", x => x.id);
                    table.ForeignKey(
                        name: "fk_oauth_authorizations_oauth_applications_application_id",
                        column: x => x.application_id,
                        principalTable: "oauth_applications",
                        principalColumn: "id");
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "role_claims",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    role_id = table.Column<long>(type: "bigint", nullable: false),
                    claim_type = table.Column<string>(type: "varchar(255)", nullable: true),
                    claim_value = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_role_claims_roles_role_id",
                        column: x => x.role_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "content_terms",
                columns: table => new
                {
                    content_id = table.Column<long>(type: "bigint", nullable: false),
                    term_id = table.Column<long>(type: "bigint", nullable: false),
                    sort_order = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_content_terms", x => new { x.content_id, x.term_id });
                    table.ForeignKey(
                        name: "fk_content_terms_contents_content_id",
                        column: x => x.content_id,
                        principalTable: "contents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_content_terms_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "access_tokens",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    prefix = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    scopes = table.Column<string>(type: "json", nullable: true),
                    expires_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    last_used_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_access_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_access_tokens_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "user_claims",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    claim_type = table.Column<string>(type: "longtext", nullable: true),
                    claim_value = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_user_claims_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "user_logins",
                columns: table => new
                {
                    login_provider = table.Column<string>(type: "varchar(255)", nullable: false),
                    provider_key = table.Column<string>(type: "varchar(255)", nullable: false),
                    provider_display_name = table.Column<string>(type: "longtext", nullable: true),
                    user_id = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_logins", x => new { x.login_provider, x.provider_key });
                    table.ForeignKey(
                        name: "fk_user_logins_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "user_profiles",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    display_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    bio = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    website = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    avatar_media_id = table.Column<long>(type: "bigint", nullable: true),
                    fields = table.Column<string>(type: "json", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_profiles", x => x.user_id);
                    table.ForeignKey(
                        name: "fk_user_profiles_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "user_roles",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    role_id = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_roles", x => new { x.user_id, x.role_id });
                    table.ForeignKey(
                        name: "fk_user_roles_roles_role_id",
                        column: x => x.role_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_roles_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "user_tokens",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    login_provider = table.Column<string>(type: "varchar(255)", nullable: false),
                    name = table.Column<string>(type: "varchar(255)", nullable: false),
                    value = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_tokens", x => new { x.user_id, x.login_provider, x.name });
                    table.ForeignKey(
                        name: "fk_user_tokens_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "sites",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    uid = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    logo_id = table.Column<long>(type: "bigint", nullable: true),
                    icon_id = table.Column<long>(type: "bigint", nullable: true),
                    primary_url = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    locale = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    time_zone = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites", x => x.id);
                    table.ForeignKey(
                        name: "fk_sites_media_files_icon_id",
                        column: x => x.icon_id,
                        principalTable: "media_files",
                        principalColumn: "content_id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_sites_media_files_logo_id",
                        column: x => x.logo_id,
                        principalTable: "media_files",
                        principalColumn: "content_id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "oauth_tokens",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    application_id = table.Column<long>(type: "bigint", nullable: true),
                    authorization_id = table.Column<long>(type: "bigint", nullable: true),
                    concurrency_token = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    creation_date = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    expiration_date = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    payload = table.Column<string>(type: "longtext", nullable: true),
                    properties = table.Column<string>(type: "longtext", nullable: true),
                    redemption_date = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    reference_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    status = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    subject = table.Column<string>(type: "varchar(400)", maxLength: 400, nullable: true),
                    type = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_oauth_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_oauth_tokens_oauth_applications_application_id",
                        column: x => x.application_id,
                        principalTable: "oauth_applications",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_oauth_tokens_oauth_authorizations_authorization_id",
                        column: x => x.authorization_id,
                        principalTable: "oauth_authorizations",
                        principalColumn: "id");
                })
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateIndex(
                name: "ix_access_tokens_prefix",
                table: "access_tokens",
                column: "prefix",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_access_tokens_user_id",
                table: "access_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_at",
                table: "audit_log",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_object_type_object_id",
                table: "audit_log",
                columns: new[] { "object_type", "object_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_user_id",
                table: "audit_log",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_comments_content_id_status_created_at",
                table: "comments",
                columns: new[] { "content_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_comments_parent_id",
                table: "comments",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_comments_user_id",
                table: "comments",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_content_id",
                table: "content_field_index",
                column: "content_id");

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_number_content_id",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_number", "content_id" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_ref",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_ref" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_text",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_text" });

            migrationBuilder.CreateIndex(
                name: "ix_content_field_index_type_field_value_time",
                table: "content_field_index",
                columns: new[] { "type", "field", "value_time" });

            migrationBuilder.CreateIndex(
                name: "ix_content_revisions_content_id_created_at",
                table: "content_revisions",
                columns: new[] { "content_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_content_revisions_content_id_kind_author_id",
                table: "content_revisions",
                columns: new[] { "content_id", "kind", "author_id" });

            migrationBuilder.CreateIndex(
                name: "ix_content_slug_history_content_id",
                table: "content_slug_history",
                column: "content_id");

            migrationBuilder.CreateIndex(
                name: "ix_content_slug_history_type_slug",
                table: "content_slug_history",
                columns: new[] { "type", "slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_content_terms_term_id_content_id",
                table: "content_terms",
                columns: new[] { "term_id", "content_id" });

            migrationBuilder.CreateIndex(
                name: "ix_contents_author_id",
                table: "contents",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "ix_contents_featured_media_id",
                table: "contents",
                column: "featured_media_id");

            migrationBuilder.CreateIndex(
                name: "ix_contents_import_key",
                table: "contents",
                column: "import_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_contents_parent_id",
                table: "contents",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_contents_type_slug",
                table: "contents",
                columns: new[] { "type", "slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_contents_type_status_published_at",
                table: "contents",
                columns: new[] { "type", "status", "published_at" });

            migrationBuilder.CreateIndex(
                name: "ix_contents_uid",
                table: "contents",
                column: "uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_active_key",
                table: "jobs",
                column: "active_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_schedule_key",
                table: "jobs",
                column: "schedule_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_status_run_at",
                table: "jobs",
                columns: new[] { "status", "run_at" });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_type_created_at",
                table: "jobs",
                columns: new[] { "type", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_unique_key",
                table: "jobs",
                column: "unique_key");

            migrationBuilder.CreateIndex(
                name: "ix_media_files_attached_to",
                table: "media_files",
                column: "attached_to");

            migrationBuilder.CreateIndex(
                name: "ix_media_files_mime_type",
                table: "media_files",
                column: "mime_type");

            migrationBuilder.CreateIndex(
                name: "ix_media_files_sha256",
                table: "media_files",
                column: "sha256");

            migrationBuilder.CreateIndex(
                name: "ix_menu_items_menu_id_parent_id_sort_order",
                table: "menu_items",
                columns: new[] { "menu_id", "parent_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_menu_items_parent_id",
                table: "menu_items",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_menus_slug",
                table: "menus",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_oauth_applications_client_id",
                table: "oauth_applications",
                column: "client_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_oauth_authorizations_application_id_status_subject_type",
                table: "oauth_authorizations",
                columns: new[] { "application_id", "status", "subject", "type" });

            migrationBuilder.CreateIndex(
                name: "ix_oauth_scopes_name",
                table: "oauth_scopes",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_oauth_tokens_application_id_status_subject_type",
                table: "oauth_tokens",
                columns: new[] { "application_id", "status", "subject", "type" });

            migrationBuilder.CreateIndex(
                name: "ix_oauth_tokens_authorization_id",
                table: "oauth_tokens",
                column: "authorization_id");

            migrationBuilder.CreateIndex(
                name: "ix_oauth_tokens_reference_id",
                table: "oauth_tokens",
                column: "reference_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_index1",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "index1" });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_index2",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "index2" });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_index3",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "index3" });

            migrationBuilder.CreateIndex(
                name: "ix_plugin_documents_plugin_id_collection_key",
                table: "plugin_documents",
                columns: new[] { "plugin_id", "collection", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_plugin_packages_plugin_id_version",
                table: "plugin_packages",
                columns: new[] { "plugin_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_role_claims_role_id_claim_type",
                table: "role_claims",
                columns: new[] { "role_id", "claim_type" });

            migrationBuilder.CreateIndex(
                name: "role_name_index",
                table: "roles",
                column: "normalized_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settings_owner",
                table: "settings",
                column: "owner");

            migrationBuilder.CreateIndex(
                name: "ix_sites_icon_id",
                table: "sites",
                column: "icon_id");

            migrationBuilder.CreateIndex(
                name: "ix_sites_logo_id",
                table: "sites",
                column: "logo_id");

            migrationBuilder.CreateIndex(
                name: "ix_sites_uid",
                table: "sites",
                column: "uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_terms_parent_id",
                table: "terms",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_terms_taxonomy_parent_id",
                table: "terms",
                columns: new[] { "taxonomy", "parent_id" });

            migrationBuilder.CreateIndex(
                name: "ix_terms_taxonomy_slug",
                table: "terms",
                columns: new[] { "taxonomy", "slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_terms_uid",
                table: "terms",
                column: "uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_theme_package_generations_active_theme_id",
                table: "theme_package_generations",
                column: "active_theme_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_theme_regions_theme_id_region",
                table: "theme_regions",
                columns: new[] { "theme_id", "region" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_theme_templates_theme_id_path",
                table: "theme_templates",
                columns: new[] { "theme_id", "path" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_claims_user_id",
                table: "user_claims",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_logins_user_id",
                table: "user_logins",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_profiles_slug",
                table: "user_profiles",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_roles_role_id",
                table: "user_roles",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "email_index",
                table: "users",
                column: "normalized_email");

            migrationBuilder.CreateIndex(
                name: "user_name_index",
                table: "users",
                column: "normalized_user_name",
                unique: true);
            // 缓存版本与实体写入由应用层同事务提交；无需安装数据库触发器。
            migrationBuilder.Sql("""
                CREATE TABLE __netpress_cache_revision (
                    id TINYINT NOT NULL PRIMARY KEY,
                    revision BIGINT NOT NULL
                ) ENGINE=InnoDB;
                INSERT INTO __netpress_cache_revision (id, revision) VALUES (1, 1);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "__netpress_time_zone_intervals");

            migrationBuilder.DropTable(
                name: "access_tokens");

            migrationBuilder.DropTable(
                name: "audit_log");

            migrationBuilder.DropTable(
                name: "comments");

            migrationBuilder.DropTable(
                name: "content_field_index");

            migrationBuilder.DropTable(
                name: "content_revisions");

            migrationBuilder.DropTable(
                name: "content_slug_history");

            migrationBuilder.DropTable(
                name: "content_terms");

            migrationBuilder.DropTable(
                name: "jobs");

            migrationBuilder.DropTable(
                name: "menu_items");

            migrationBuilder.DropTable(
                name: "oauth_scopes");

            migrationBuilder.DropTable(
                name: "oauth_tokens");

            migrationBuilder.DropTable(
                name: "plugin_documents");

            migrationBuilder.DropTable(
                name: "plugin_packages");

            migrationBuilder.DropTable(
                name: "plugin_states");

            migrationBuilder.DropTable(
                name: "role_claims");

            migrationBuilder.DropTable(
                name: "settings");

            migrationBuilder.DropTable(
                name: "shell_descriptors");

            migrationBuilder.DropTable(
                name: "sites");

            migrationBuilder.DropTable(
                name: "theme_package_generations");

            migrationBuilder.DropTable(
                name: "theme_regions");

            migrationBuilder.DropTable(
                name: "theme_templates");

            migrationBuilder.DropTable(
                name: "user_claims");

            migrationBuilder.DropTable(
                name: "user_logins");

            migrationBuilder.DropTable(
                name: "user_profiles");

            migrationBuilder.DropTable(
                name: "user_roles");

            migrationBuilder.DropTable(
                name: "user_tokens");

            migrationBuilder.DropTable(
                name: "terms");

            migrationBuilder.DropTable(
                name: "menus");

            migrationBuilder.DropTable(
                name: "oauth_authorizations");

            migrationBuilder.DropTable(
                name: "media_files");

            migrationBuilder.DropTable(
                name: "roles");

            migrationBuilder.DropTable(
                name: "users");

            migrationBuilder.DropTable(
                name: "oauth_applications");

            migrationBuilder.DropTable(
                name: "contents");

            migrationBuilder.Sql("DROP TABLE __netpress_cache_revision;");
        }
    }
}
