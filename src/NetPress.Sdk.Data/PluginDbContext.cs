using Microsoft.EntityFrameworkCore;

namespace NetPress.Data;

/// <summary>
/// 插件自建表用的 <see cref="DbContext"/> 基类。表名自动加插件前缀，迁移历史表独立，
/// 并关闭 EF 的静态内部服务容器缓存以便插件程序集能被回收（阶段 5 实现）。
/// </summary>
public abstract class PluginDbContext : DbContext
{
    /// <summary>创建上下文。</summary>
    /// <param name="options">由内核通过 <c>services.AddPluginDbContext&lt;T&gt;()</c> 配置的选项。</param>
    protected PluginDbContext(DbContextOptions options)
        : base(options)
    {
    }
}
