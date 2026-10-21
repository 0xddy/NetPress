using Microsoft.EntityFrameworkCore;

namespace NetPress.Data;

/// <summary>核心 <see cref="DbContext"/>。实体与迁移从阶段 2 起逐步加入；所有表预留 <c>site_id</c>。</summary>
public sealed class NetPressDbContext(DbContextOptions<NetPressDbContext> options) : DbContext(options)
{
    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
    }
}
