using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace NetPress.Data;

/// <summary>
/// 在 EF 模型上声明公开输出修订排除规则的扩展方法：供核心与插件上下文按表或列声明不参与公开输出缓存失效的日志表或高频运维列，
/// 由三套数据库迁移器从最终关系模型统一读取。
/// </summary>
public static class PublicOutputRevisionModelBuilderExtensions
{
    /// <summary>标记实体表或属性列退出公开输出修订追踪的 EF 模型注解名。</summary>
    public const string ExcludeAnnotation = "NetPress:ExcludeFromPublicOutputRevision";

    /// <summary>标记该实体映射的数据表不参与公开输出修订追踪（写入此表不会推进公开输出版本号）。</summary>
    /// <param name="entityTypeBuilder">实体类型构建器。</param>
    /// <returns>同一个构建器。</returns>
    public static EntityTypeBuilder ExcludeFromPublicOutputRevision(this EntityTypeBuilder entityTypeBuilder)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        entityTypeBuilder.HasAnnotation(ExcludeAnnotation, true);
        return entityTypeBuilder;
    }

    /// <summary>标记该实体映射的数据表不参与公开输出修订追踪（写入此表不会推进公开输出版本号）。</summary>
    /// <typeparam name="TEntity">实体类型。</typeparam>
    /// <param name="entityTypeBuilder">实体类型构建器。</param>
    /// <returns>同一个构建器。</returns>
    public static EntityTypeBuilder<TEntity> ExcludeFromPublicOutputRevision<TEntity>(this EntityTypeBuilder<TEntity> entityTypeBuilder)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        entityTypeBuilder.HasAnnotation(ExcludeAnnotation, true);
        return entityTypeBuilder;
    }

    /// <summary>标记该属性映射的数据列为非公开运维列（仅修改此类列不会推进公开输出版本号）。</summary>
    /// <param name="propertyBuilder">属性构建器。</param>
    /// <returns>同一个构建器。</returns>
    public static PropertyBuilder ExcludeFromPublicOutputRevision(this PropertyBuilder propertyBuilder)
    {
        ArgumentNullException.ThrowIfNull(propertyBuilder);
        propertyBuilder.HasAnnotation(ExcludeAnnotation, true);
        return propertyBuilder;
    }

    /// <summary>标记该属性映射的数据列为非公开运维列（仅修改此类列不会推进公开输出版本号）。</summary>
    /// <typeparam name="TProperty">属性类型。</typeparam>
    /// <param name="propertyBuilder">属性构建器。</param>
    /// <returns>同一个构建器。</returns>
    public static PropertyBuilder<TProperty> ExcludeFromPublicOutputRevision<TProperty>(this PropertyBuilder<TProperty> propertyBuilder)
    {
        ArgumentNullException.ThrowIfNull(propertyBuilder);
        propertyBuilder.HasAnnotation(ExcludeAnnotation, true);
        return propertyBuilder;
    }
}
