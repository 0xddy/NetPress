using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NetPress.Data;

namespace NetPress.Plugins.SeoTools;

/// <summary>站点内链的来源版本与反向连接，只保存已发布内容的索引。</summary>
internal sealed class SeoLinkDbContext(DbContextOptions<SeoLinkDbContext> options) : PluginDbContext(options)
{
    public DbSet<SeoLinkSource> Sources => Set<SeoLinkSource>();
    public DbSet<SeoLinkEdge> Edges => Set<SeoLinkEdge>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        var sources = modelBuilder.Entity<SeoLinkSource>();
        sources.ToTable("link_sources");
        sources.HasKey(static row => row.Id);
        sources.Property(static row => row.Id).ValueGeneratedNever();
        var edges = modelBuilder.Entity<SeoLinkEdge>();
        edges.ToTable("link_edges");
        edges.HasKey(static row => new { row.SourceId, row.AddressKey });
        edges.Property(static row => row.AddressKey).HasMaxLength(64);
        edges.HasIndex(static row => row.AddressKey).HasDatabaseName("ix_netpress_seo_tools_link_address");
        edges.HasIndex(static row => row.TargetId).HasDatabaseName("ix_netpress_seo_tools_link_target");
        ApplyConventions(modelBuilder);
    }
}

internal sealed class SeoLinkSource
{
    public long Id { get; set; }
    public int Version { get; set; }
    public int Outgoing { get; set; }
    public string Addresses { get; set; } = "";
}

internal sealed class SeoLinkEdge
{
    public long SourceId { get; set; }
    public string AddressKey { get; set; } = "";
    public string Address { get; set; } = "";
    public long? TargetId { get; set; }
    public int Count { get; set; }
}

/// <summary>安装适用于各数据库提供者的内链索引。</summary>
[DbContext(typeof(SeoLinkDbContext))]
[Migration("20261119200000_SeoTextLinks")]
internal sealed class SeoTextLinksMigration : Migration
{
    internal const string Sources = "netpress_seo_tools_link_sources";
    internal const string Edges = "netpress_seo_tools_link_edges";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(Sources, table => new
        {
            id = table.Column<long>(nullable: false),
            version = table.Column<int>(nullable: false),
            outgoing = table.Column<int>(nullable: false),
            addresses = table.Column<string>(nullable: false),
        }, constraints: table => table.PrimaryKey("pk_netpress_seo_tools_link_sources", row => row.id));
        migrationBuilder.CreateTable(Edges, table => new
        {
            source_id = table.Column<long>(nullable: false),
            address_key = table.Column<string>(maxLength: 64, nullable: false),
            address = table.Column<string>(nullable: false),
            target_id = table.Column<long>(nullable: true),
            count = table.Column<int>(nullable: false),
        }, constraints: table => table.PrimaryKey("pk_netpress_seo_tools_link_edges", row => new { row.source_id, row.address_key }));
        migrationBuilder.CreateIndex("ix_netpress_seo_tools_link_address", Edges, "address_key");
        migrationBuilder.CreateIndex("ix_netpress_seo_tools_link_target", Edges, "target_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(Edges);
        migrationBuilder.DropTable(Sources);
    }
}
